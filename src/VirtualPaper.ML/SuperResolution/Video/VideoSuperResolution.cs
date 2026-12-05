using OpenCvSharp;
using VirtualPaper.ML.FrameInterpolation.Interfaces;
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.ML.SuperResolution.Image;
using Windows.Media.MediaProperties;
using Windows.Storage;

namespace VirtualPaper.ML.SuperResolution.Video;

public sealed record VideoResolutionInfo(uint Width, uint Height, double FramesPerSecond, int FrameCount,
    TimeSpan Duration, bool HasAudio);

/// <summary>逐帧增强并编码视频，复制原音轨并保留容器，不缓存整段视频</summary>
public static class VideoSuperResolution {
    // 应用范围按 8K 编码块计算；4K 以上另用 HEVC 硬件编码，并在创建任务前检查能力
    // 奇数目标尺寸编码前复制边缘补齐；单边最多 8192 像素，按 16×16 补齐后不超过 147456 个编码块
    public const uint MaxOutputDimension = 8192;
    public const uint MaxOutputMacroblocks = 147_456;

    public static bool IsOutputSizeSupported(uint width, uint height) => TryGetOutputSize(width, height, out _, out _);

    /// <summary>计算实际编码尺寸，奇数边向上补齐一像素，按补齐后的大小校验上限</summary>
    public static bool TryGetOutputSize(uint width, uint height, out uint outputWidth, out uint outputHeight) {
        outputWidth = outputHeight = 0;
        if (width == 0 || height == 0 || width > MaxOutputDimension || height > MaxOutputDimension) return false;
        uint alignedWidth = width + (width & 1), alignedHeight = height + (height & 1);
        if (((alignedWidth + 15) / 16) * ((alignedHeight + 15) / 16) > MaxOutputMacroblocks) return false;
        outputWidth = alignedWidth; outputHeight = alignedHeight;
        return true;
    }

    /// <summary>在创建 AI 任务前检查本机编码器是否接受目标尺寸和帧率，不运行模型</summary>
    public static Task<bool> CanEncodeAsync(uint width, uint height, double frameRate, CancellationToken token = default, string? outputExtension = null) => Task.Run(async () => {
        token.ThrowIfCancellationRequested();
        if (!TryGetOutputSize(width, height, out width, out height) || !double.IsFinite(frameRate) || frameRate <= 0) return false;
        bool hevc = RequiresHevc(width, height);
        if (hevc && !FfmpegVideoEncoder.SupportsContainer(outputExtension ?? ".mp4")) return false;
        string probe = Path.Combine(Path.GetTempPath(), "vp-encoder-" + Guid.NewGuid().ToString("N") + ".mp4");
        try {
            if (!hevc) {
                using var writer = new VideoWriter(probe, VideoCaptureAPIs.MSMF, FourCC.FromString("H264"), frameRate, new Size(width, height));
                token.ThrowIfCancellationRequested(); if (writer.IsOpened()) return true;
            }
            if (await WindowsVideoEncoder.CanEncodeAsync(probe, width, height, frameRate, token, hevc).ConfigureAwait(false)) return true;
            return hevc && await FfmpegVideoEncoder.CanEncodeAsync(width, height, frameRate, token).ConfigureAwait(false);
        }
        finally { if (File.Exists(probe)) File.Delete(probe); }
    }, token);

    public static IReadOnlyList<string> SupportedInputExtensions { get; } = Array.AsReadOnly<string>(
        [".mp4", ".m4v", ".mov", ".mkv", ".avi", ".wmv", ".asf", ".3gp", ".3g2"]);

    public static bool IsSupportedInput(string? path) => !string.IsNullOrWhiteSpace(path)
        && SupportedInputExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static async Task<VideoResolutionInfo> ReadInfoAsync(string path, string? previewPath = null,
        CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        if (!IsSupportedInput(path)) throw new NotSupportedException("The video container is not supported for enhancement.");
        var dimensions = await Task.Run(() => {
            token.ThrowIfCancellationRequested();
            using var capture = new VideoCapture(path);
            using var first = new Mat();
            if (!capture.IsOpened() || !capture.Read(first) || first.Empty())
                throw new InvalidDataException("The video could not be read.");
            if (previewPath != null && !first.ImWrite(previewPath)) throw new IOException("The video preview could not be saved.");
            double fps = capture.Fps, count = capture.FrameCount;
            if (!double.IsFinite(fps) || fps <= 0 || !double.IsFinite(count) || count < 1 || count > int.MaxValue)
                throw new InvalidDataException("The video has invalid frame information.");
            return (Width: (uint)first.Width, Height: (uint)first.Height, Fps: fps, Count: (int)count);
        }, token).ConfigureAwait(false);
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask(token).ConfigureAwait(false);
        // 读取实际媒体属性，不以扩展名推断是否存在音轨
        var profile = await MediaEncodingProfile.CreateFromFileAsync(file).AsTask(token).ConfigureAwait(false);
        if (profile.Video == null) throw new InvalidDataException("The file does not contain a readable video track.");
        var properties = await file.Properties.GetVideoPropertiesAsync().AsTask(token).ConfigureAwait(false);
        var duration = properties.Duration > TimeSpan.Zero ? properties.Duration
            : TimeSpan.FromSeconds(dimensions.Count / dimensions.Fps);
        return new(dimensions.Width, dimensions.Height, dimensions.Fps, dimensions.Count,
            duration, profile.Audio != null);
    }

    /// <summary>按长边限制首帧大小，供列表预览使用，不保存临时视频或启动播放</summary>
    public static Task<byte[]> ReadThumbnailAsync(string path, int maxDimension = 192, CancellationToken token = default) => Task.Run(() => {
        token.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDimension);
        using var capture = new VideoCapture(path);
        using var frame = new Mat();
        if (!capture.IsOpened() || !capture.Read(frame) || frame.Empty())
            throw new InvalidDataException("The video thumbnail could not be read.");
        double factor = Math.Min(1, maxDimension / (double)Math.Max(frame.Width, frame.Height));
        using var resized = new Mat();
        Cv2.Resize(frame, resized, new Size(Math.Max(1, (int)(frame.Width * factor)), Math.Max(1, (int)(frame.Height * factor))),
            0, 0, InterpolationFlags.Area);
        token.ThrowIfCancellationRequested();
        return resized.ToBytes(".png");
    }, token);

    public static async Task RunAsync(ISuperResolution model, string inputPath, string outputPath,
        uint width, uint height, IProgress<double>? progress = null, CancellationToken token = default, double? outputFrameRate = null, IFrameInterpolator? interpolator = null) {
        token.ThrowIfCancellationRequested();
        if (outputFrameRate.HasValue && !Consts.FrameRates.Any(rate => rate == outputFrameRate.Value))
            throw new ArgumentOutOfRangeException(nameof(outputFrameRate), "Choose a supported output frame rate or keep the source frame rate.");
        if (!TryGetOutputSize(width, height, out uint encodedWidth, out uint encodedHeight))
            throw new ArgumentOutOfRangeException(nameof(width), "Aligned video output must have at most 8192 pixels per edge and 147456 blocks of 16x16 pixels.");
        if (Path.GetFullPath(inputPath).Equals(Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase) || File.Exists(outputPath))
            throw new IOException("Video output must be a new file.");
        _ = FfmpegMuxer.GetContainer(Path.GetExtension(outputPath));
        if (RequiresHevc(encodedWidth, encodedHeight) && !FfmpegVideoEncoder.SupportsContainer(Path.GetExtension(outputPath)))
            throw new NotSupportedException("This source container cannot preserve the 8K HEVC video. Use MP4, MOV or MKV input.");
        FfmpegMuxer.EnsureAvailable();
        string directory = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        Directory.CreateDirectory(directory);
        string work = Directory.CreateDirectory(Path.Combine(directory, ".video-" + Guid.NewGuid().ToString("N"))).FullName;
        try {
            var info = await ReadInfoAsync(inputPath, token: token).ConfigureAwait(false);
            double targetFps = outputFrameRate ?? info.FramesPerSecond;
            string silentPath = Path.Combine(work, "silent.mp4");
            await Task.Run(() => WriteFramesAsync(model, inputPath, silentPath, width, height, encodedWidth, encodedHeight,
                targetFps, info, work, progress, token, interpolator), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            string packaged = Path.Combine(work, "result" + Path.GetExtension(outputPath));
            // 仅封装增强后的视频与源文件第一条音轨，避免再次编码画面或音频
            await FfmpegMuxer.MuxAsync(silentPath, inputPath, packaged, token, targetFps).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(packaged, outputPath); // 最后才提交；并发创建的已有文件也不会被覆盖
            progress?.Report(100);
        }
        finally {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task WriteFramesAsync(ISuperResolution model, string input, string output, uint width, uint height,
        uint encodedWidth, uint encodedHeight, double outputFps,
        VideoResolutionInfo info, string directory, IProgress<double>? progress, CancellationToken token, IFrameInterpolator? interpolator) {
        var frames = ReadEnhancedFrames(model, input, width, height, outputFps, info, directory, progress, token, interpolator);
        if (RequiresHevc(encodedWidth, encodedHeight)) {
            if (await WindowsVideoEncoder.TryWriteAsync(output, encodedWidth, encodedHeight, outputFps, frames, token, hevc: true).ConfigureAwait(false)) return;
            // 系统 HEVC 不可用时，用随包工具调用已安装的 NVIDIA 驱动；清理原生协商留下的空文件
            if (File.Exists(output)) File.Delete(output);
            await FfmpegVideoEncoder.WriteAsync(output, encodedWidth, encodedHeight, outputFps, frames, token).ConfigureAwait(false);
            return;
        }
        using (var writer = new VideoWriter(output, VideoCaptureAPIs.MSMF, FourCC.FromString("H264"), outputFps, new Size(encodedWidth, encodedHeight))) {
            if (writer.IsOpened()) {
                foreach (var frame in frames) writer.Write(frame);
                return;
            }
        }
        // 同一组目标参数可能被 OpenCV/MSMF 拒绝，但仍可由 Windows 原生管线编码（如 4K/60fps）
        await WindowsVideoEncoder.WriteAsync(output, encodedWidth, encodedHeight, outputFps, frames, token).ConfigureAwait(false);
    }

    internal static bool RequiresHevc(uint width, uint height) => width > 4096 || height > 4096
        || ((ulong)(width + 15) / 16) * ((height + 15) / 16) > 36_864;

    // 仅持有相邻两帧与一帧增强结果；借出的 Mat 在下一次枚举前有效，由迭代器统一释放
    private static IEnumerable<Mat> ReadEnhancedFrames(ISuperResolution model, string input, uint width, uint height, double outputFps,
        VideoResolutionInfo info, string directory, IProgress<double>? progress, CancellationToken token, IFrameInterpolator? interpolator) {
        using var capture = new VideoCapture(input);
        if (!capture.IsOpened()) throw new InvalidDataException("The source video could not be opened.");
        string inputFrame = Path.Combine(directory, "frame.png"), outputFrame = Path.Combine(directory, "enhanced.png");
        Mat current = new(), next = new();
        using var padded = ((width | height) & 1) != 0 ? new Mat() : null;
        Mat? enhanced = null;
        int decoded = 0, currentIndex = 0, enhancedIndex = -1;
        try {
            if (!ReadFrame(current)) throw new InvalidDataException("The video does not contain a readable frame.");
            bool hasNext = ReadFrame(next);
            bool? sceneCut = null;
            for (long outputIndex = 0; ; outputIndex++) {
                token.ThrowIfCancellationRequested();
                double position = outputIndex * info.FramesPerSecond / outputFps;
                while (position >= currentIndex + 1 - 1e-9 && hasNext) {
                    (current, next) = (next, current);
                    currentIndex++;
                    hasNext = ReadFrame(next);
                    sceneCut = null;
                }
                if (!hasNext && position >= currentIndex + 1 - 1e-9) break;
                float time = (float)Math.Clamp(position - currentIndex, 0, 1);
                bool interpolate = interpolator != null && outputFps > info.FramesPerSecond && hasNext && time > 1e-6f;
                if (interpolate) {
                    sceneCut ??= IsSceneCut(current, next);
                    interpolate = !sceneCut.Value;
                }
                if (interpolate || enhanced == null || enhancedIndex != currentIndex) {
                    using var middle = interpolate ? interpolator!.Interpolate(current, next, time, token) : null;
                    if (!(middle ?? current).ImWrite(inputFrame)) throw new IOException("The video frame could not be saved.");
                    ImageSuperResolution.RunAndSave(model, inputFrame, outputFrame, info.Width, info.Height, width, height, token);
                    token.ThrowIfCancellationRequested();
                    enhanced?.Dispose();
                    enhanced = Cv2.ImRead(outputFrame);
                    if (enhanced.Empty() || enhanced.Width != width || enhanced.Height != height)
                        throw new InvalidDataException("The enhanced video frame is invalid.");
                    // 先按原目标增强，再复制边缘补齐编码尺寸；重复帧复用同一缓冲，不拉伸或填黑边
                    if (padded != null) PadFrameToEvenSize(enhanced, padded);
                    enhancedIndex = interpolate ? -1 : currentIndex;
                }
                yield return padded ?? enhanced;
                progress?.Report(Math.Min(95, (currentIndex + 1) * 95d / info.FrameCount));
            }
            token.ThrowIfCancellationRequested();
            if (!HasReadExpectedFrames(decoded, info))
                throw new InvalidDataException($"The video ended before its expected duration ({decoded} decoded frames, {info.FrameCount} reported).");
        }
        finally { current.Dispose(); next.Dispose(); enhanced?.Dispose(); }

        bool ReadFrame(Mat frame) {
            token.ThrowIfCancellationRequested();
            if (!capture.Read(frame) || frame.Empty()) return false;
            if ((uint)frame.Width != info.Width || (uint)frame.Height != info.Height)
                throw new InvalidDataException("The video frame dimensions changed during decoding.");
            decoded++;
            return true;
        }
    }

    internal static void PadFrameToEvenSize(Mat frame, Mat destination) =>
        Cv2.CopyMakeBorder(frame, destination, 0, frame.Height & 1, 0, frame.Width & 1, BorderTypes.Replicate);

    // 用缩小后的画面检测强烈的整体变化；不跨明显切镜头生成虚构过渡
    internal static bool IsSceneCut(Mat before, Mat after) {
        using var first = new Mat(); using var second = new Mat();
        Cv2.Resize(before, first, new Size(32, 32), 0, 0, InterpolationFlags.Area);
        Cv2.Resize(after, second, new Size(32, 32), 0, 0, InterpolationFlags.Area);
        return Cv2.Norm(first, second, NormTypes.L1) / (32 * 32 * 3) > 85;
    }

    internal static long GetOutputFrameCount(int sourceFrames, double sourceFps, double outputFps) =>
        checked((long)Math.Ceiling(sourceFrames * outputFps / sourceFps - 1e-9));

    internal static bool HasReadExpectedFrames(int count, VideoResolutionInfo info) {
        if (count <= 0) return false;
        if (count == info.FrameCount) return true;
        // WMV/ASF 等容器可能按时长估算帧数，尾部音频也可能多出少量时长
        // 帧数不符时核对实际解码时长，允许 100ms 或一帧误差，仍拒绝明显提前结束
        double tolerance = Math.Max(0.1, 1 / info.FramesPerSecond);
        return Math.Abs(count / info.FramesPerSecond - info.Duration.TotalSeconds) <= tolerance;
    }
}
