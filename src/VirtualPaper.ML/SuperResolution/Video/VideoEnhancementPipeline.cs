using OpenCvSharp;
using VirtualPaper.ML.FrameInterpolation.Interfaces;
using VirtualPaper.ML.SuperResolution.Image;
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.ML.SuperResolution.Video.Interfaces;
using VirtualPaper.ML.SuperResolution.Video.Readers;
using VirtualPaper.ML.SuperResolution.Video.Encoders;

namespace VirtualPaper.ML.SuperResolution.Video;

/// <summary>组合读取、AI 处理与编码后端，共用一套时间轴、取消和输出提交逻辑</summary>
public sealed class VideoEnhancementPipeline {
    public VideoEnhancementPipeline(bool allowHardwareAcceleration = true) : this(new FfmpegVideoReader(),
        new VideoEncoderSelector([new FfmpegVideoEncoder(), new FfmpegVideoEncoder(FfmpegEncoderBackend.MediaFoundation), new FfmpegVideoEncoder(FfmpegEncoderBackend.Software)]), allowHardwareAcceleration) { }

    public VideoEnhancementPipeline(IVideoReader reader, VideoEncoderSelector encoders, bool allowHardwareAcceleration = true) {
        _reader = reader; _encoders = encoders; _allowHardwareAcceleration = allowHardwareAcceleration;
    }

    public Task<VideoResolutionInfo> ReadInfoAsync(string path, string? previewPath = null, CancellationToken token = default) =>
        _reader.ReadInfoAsync(path, previewPath, token);

    public Task<byte[]> ReadThumbnailAsync(string path, int maxDimension = 192, CancellationToken token = default) =>
        _reader.ReadThumbnailAsync(path, maxDimension, token);

    /// <summary>加载模型前统计实际解码帧数并校验首帧，不为视频对比生成额外图片</summary>
    public async Task<VideoResolutionInfo> ValidateSourceAsync(string path, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        var info = await _reader.ReadInfoAsync(path, token: token, countDecodedFrames: true).ConfigureAwait(false);
        await Task.Run(() => {
            using var frames = _reader.OpenFrames(path, info);
            using var first = new Mat();
            if (!frames.Read(first, token) || first.Empty()
                || (uint)first.Width != info.Width || (uint)first.Height != info.Height)
                throw new InvalidDataException("The video does not contain a readable first frame.");
        }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return info;
    }

    public Task<bool> CanEncodeAsync(uint targetWidth, uint targetHeight, double frameRate, string? outputExtension = null, CancellationToken token = default) =>
        _encoders.CanEncodeAsync(targetWidth, targetHeight, frameRate, token, outputExtension, _allowHardwareAcceleration);

    public async Task RunAsync(ISuperResolutionModel? model, string inputPath, string outputPath,
        uint targetWidth, uint targetHeight, IProgress<double>? progress = null,
        double? outputFrameRate = null, IFrameInterpolator? interpolator = null, VideoResolutionInfo? sourceInfo = null,
        CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        string extension = Path.GetExtension(outputPath);
        var (encodedWidth, encodedHeight) = VideoEnhancementRules.ValidateOutputSettings(targetWidth, targetHeight, extension, outputFrameRate);
        if (Path.GetFullPath(inputPath).Equals(Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase) || File.Exists(outputPath))
            throw new IOException("Video output must be a new file.");

        string outputDirectory = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        Directory.CreateDirectory(outputDirectory);
        // 临时成品与目标在同一目录树，校验完成后直接移动，不覆盖并发创建的文件
        string workingDirectory = Directory.CreateDirectory(Path.Combine(outputDirectory, ".video-" + Guid.NewGuid().ToString("N"))).FullName;
        try {
            // 调用方可复用本次任务刚校验的信息；不提供时仍在这里读取，不做跨任务缓存
            sourceInfo ??= await _reader.ReadInfoAsync(inputPath, token: token, countDecodedFrames: true).ConfigureAwait(false);
            if (model == null && (sourceInfo.Width != targetWidth || sourceInfo.Height != targetHeight))
                throw new ArgumentException("Processing without super resolution must keep the source dimensions.");
            double targetFps = outputFrameRate ?? sourceInfo.FramesPerSecond;
            var options = VideoEncodingOptions.ForOutput(encodedWidth, encodedHeight, targetFps, extension, _allowHardwareAcceleration) with { SourcePath = inputPath, Source = sourceInfo };
            var frameState = new FrameStreamState();
            var frames = ReadEnhancedFrames(model, inputPath, targetWidth, targetHeight, targetFps, sourceInfo, frameState, progress, token, interpolator);
            string temporaryOutput = Path.Combine(workingDirectory, "result" + extension);
            await Task.Run(() => _encoders.EncodeAsync(temporaryOutput, options, frames, token), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // 后端必须把帧流读到结束，仅写出文件不能视为处理完成
            if (!frameState.IsComplete) throw new InvalidDataException("The encoder did not consume the complete video.");
            var outputInfo = await _reader.ReadInfoAsync(temporaryOutput, token: token, countPackets: true).ConfigureAwait(false);
            sourceInfo.ValidateOutput(outputInfo, options, frameState.Count);
            token.ThrowIfCancellationRequested();
            File.Move(temporaryOutput, outputPath);
            progress?.Report(100);
        }
        finally {
            try { Directory.Delete(workingDirectory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // 按需保留相邻源帧与增强结果；借出的 Mat 在下一次枚举前有效，由迭代器统一释放
    private IEnumerable<Mat> ReadEnhancedFrames(ISuperResolutionModel? model, string input, uint width, uint height, double outputFps,
        VideoResolutionInfo info, FrameStreamState state, IProgress<double>? progress, CancellationToken token, IFrameInterpolator? interpolator) {
        // 不支持的后端可能重新枚举，每次读取都重置完成状态与输出帧计数
        state.Count = 0; state.IsComplete = false;
        using var capture = _reader.OpenFrames(input, info, includeTimings: true);
        Mat current = new(), next = new();
        using var padded = ((width | height) & 1) != 0 ? new Mat() : null;
        // 仅保留上一份模型输入；像素完全相同时复用结果，不按相似度跳过微小运动
        using var previousInput = model == null ? null : new Mat();
        Mat? enhanced = null;
        int decoded = 0, currentIndex = 0, enhancedIndex = -1;
        double timestampTolerance = info.TimestampTolerance;
        try {
            if (!ReadFrame(current)) throw new InvalidDataException("The video does not contain a readable frame.");
            var currentTiming = capture.Timing;
            bool hasNext = ReadFrame(next);
            var nextTiming = capture.Timing;
            bool? sceneCut = null;
            for (long outputIndex = 0; ; outputIndex++) {
                token.ThrowIfCancellationRequested();
                // 按实际 PTS 选择当前帧；变帧率不能按平均 FPS 推算帧下标
                double outputTime = outputIndex / outputFps;
                while (hasNext && outputTime >= nextTiming.Position - timestampTolerance) {
                    (current, next) = (next, current);
                    currentTiming = nextTiming;
                    currentIndex++;
                    hasNext = ReadFrame(next);
                    nextTiming = capture.Timing;
                    sceneCut = null;
                }
                double frameEnd = Math.Min(info.Duration.TotalSeconds, currentTiming.Position + currentTiming.Duration);
                if (!hasNext && outputTime >= frameEnd - timestampTolerance) break;
                double interval = nextTiming.Position - currentTiming.Position;
                float fraction = hasNext ? (float)Math.Clamp((outputTime - currentTiming.Position) / interval, 0, 1) : 0;
                bool interpolate = interpolator != null && hasNext && interval > 1 / outputFps + timestampTolerance
                    && outputTime > currentTiming.Position + timestampTolerance;
                if (interpolate) {
                    // 相邻源帧不变时只检测一次切镜头
                    sceneCut ??= VideoEnhancementRules.IsSceneCut(current, next);
                    interpolate = !sceneCut.Value;
                }
                if (interpolate || enhanced == null || enhancedIndex != currentIndex) {
                    using var middle = interpolate ? interpolator!.Interpolate(current, next, fraction, token) : null;
                    var inputFrame = middle ?? current;
                    if (enhanced == null || previousInput == null || previousInput.Empty()
                        || Cv2.Norm(inputFrame, previousInput, NormTypes.INF) != 0) {
                        enhanced?.Dispose();
                        enhanced = ImageSuperResolution.Run(model, inputFrame, width, height, token);
                        if (previousInput != null) inputFrame.CopyTo(previousInput);
                        // 先按原目标增强，再复制边缘补齐编码尺寸；复用帧不重复填充
                        if (padded != null) VideoEnhancementRules.PadFrameToEvenSize(enhanced, padded);
                    }
                    enhancedIndex = interpolate ? -1 : currentIndex;
                }
                state.Count++;
                yield return padded ?? enhanced;
                progress?.Report(Math.Min(95, (currentIndex + 1) * 95d / info.FrameCount));
            }
            token.ThrowIfCancellationRequested();
            if (!VideoEnhancementRules.HasReadExpectedFrames(decoded, info))
                throw new InvalidDataException($"The video ended before its expected duration ({decoded} decoded frames, {info.FrameCount} reported).");
            // 必须越过最后一次 yield 并校验源视频完整性，编码中途退出不会置为完成
            state.IsComplete = true;
        }
        finally { current.Dispose(); next.Dispose(); enhanced?.Dispose(); }

        bool ReadFrame(Mat frame) {
            token.ThrowIfCancellationRequested();
            if (!capture.Read(frame, token) || frame.Empty()) return false;
            if ((uint)frame.Width != info.Width || (uint)frame.Height != info.Height)
                throw new InvalidDataException("The video frame dimensions changed during decoding.");
            decoded++;
            return true;
        }
    }

    private sealed class FrameStreamState { internal long Count; internal bool IsComplete; }

    private readonly IVideoReader _reader;
    private readonly VideoEncoderSelector _encoders;
    private readonly bool _allowHardwareAcceleration;
}
