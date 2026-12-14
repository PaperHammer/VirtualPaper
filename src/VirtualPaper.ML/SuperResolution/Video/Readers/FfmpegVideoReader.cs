using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using OpenCvSharp;
using VirtualPaper.ML.SuperResolution.Video.Interfaces;

namespace VirtualPaper.ML.SuperResolution.Video.Readers;

/// <summary>同一套 FFmpeg 工具读取媒体清单、解码帧和生成缩略图</summary>
public sealed class FfmpegVideoReader : IVideoReader {
    public async Task<VideoResolutionInfo> ReadInfoAsync(string path, string? previewPath = null, CancellationToken token = default,
        bool countPackets = false, bool countDecodedFrames = false) {
        if (!VideoEnhancementRules.IsSupportedInput(path)) throw new NotSupportedException("The video container is not supported for enhancement.");
        var info = VideoResolutionInfo.Parse(await FfmpegTools.ProbeAsync(path, countPackets, token, countDecodedFrames: countDecodedFrames).ConfigureAwait(false));
        // ASF 的帧率可能只是猜测，且流时长包含音频尾部；只采样最多 64 个视频包校准
        if (Path.GetExtension(path).ToLowerInvariant() is ".wmv" or ".asf")
            info = info.WithPacketTiming(await FfmpegTools.ProbeAsync(path, countPackets: false, token, sampleStream: info.PrimaryVideoIndex).ConfigureAwait(false));
        if (previewPath != null) {
            using var frames = OpenFrames(path, info); using var frame = new Mat();
            if (!frames.Read(frame, token)) throw new IOException("The video preview could not be saved.");
            // OpenCV 只负责内存编码，路径交给 .NET，避免本机代码页无法表示中文或表情字符
            byte[] preview = frame.ToBytes(Path.GetExtension(previewPath));
            await File.WriteAllBytesAsync(previewPath, preview, token).ConfigureAwait(false);
        }
        return info;
    }

    public Task<byte[]> ReadThumbnailAsync(string path, int maxDimension = 192, CancellationToken token = default) => Task.Run(async () => {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDimension);
        var info = await ReadInfoAsync(path, token: token).ConfigureAwait(false);
        using var frames = OpenFrames(path, info); using var frame = new Mat(); using var resized = new Mat();
        if (!frames.Read(frame, token)) throw new InvalidDataException("The video has no readable frame.");
        double scale = Math.Min(1, maxDimension / (double)Math.Max(frame.Width, frame.Height));
        Cv2.Resize(frame, resized, new Size(Math.Max(1, (int)(frame.Width * scale)), Math.Max(1, (int)(frame.Height * scale))), 0, 0, InterpolationFlags.Area);
        return resized.ToBytes(".png");
    }, token);

    public IVideoFrameReader OpenFrames(string path, VideoResolutionInfo info, bool includeTimings = false) => new FrameReader(path, info, includeTimings);

    private sealed class FrameReader : IVideoFrameReader {
        private readonly Process _process;
        private readonly Task<string> _errors;
        private readonly Process? _timestamps;
        private readonly Task<string>? _timingErrors;
        private readonly byte[] _pixels;
        private readonly VideoResolutionInfo _info;
        private double? _firstTimestamp;
        private int _frames;
        public VideoFrameTiming Timing { get; private set; }
        internal FrameReader(string path, VideoResolutionInfo info, bool includeTimings) {
            _info = info; _pixels = GC.AllocateUninitializedArray<byte>(checked((int)((ulong)info.Width * info.Height * 3)));
            var start = new ProcessStartInfo(FfmpegTools.ExecutablePath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            string[] arguments = ["-nostdin", "-hide_banner", "-loglevel", "error", "-threads", "2", "-i", Path.GetFullPath(path), "-map", $"0:{info.PrimaryVideoIndex}",
                "-an", "-sn", "-dn", "-fps_mode", "passthrough", "-enc_time_base", "demux", "-pix_fmt", "bgr24", "-c:v", "rawvideo", "-threads:v", "1", "-f", "rawvideo", "pipe:1"];
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            _process = Process.Start(start) ?? throw new IOException("The video decoder could not be started.");
            _errors = FfmpegTools.ReadErrorsAsync(_process.StandardError);
            try {
                if (!includeTimings) return;
                // rawvideo 不携带 PTS；同步流式读取呈现顺序的时间，不缓存整段帧表
                // 仅增强读取需要此进程，缩略图和首帧校验仍只启动一个解码器
                var timingStart = new ProcessStartInfo(FfmpegTools.ProbePath) {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                };
                foreach (string argument in new[] { "-v", "error", "-threads", "2", "-select_streams", info.PrimaryVideoIndex.ToString(CultureInfo.InvariantCulture),
                    "-show_frames", "-show_entries", "frame=best_effort_timestamp_time,duration_time:frame_side_data=", "-of", "csv=p=0", Path.GetFullPath(path) })
                    timingStart.ArgumentList.Add(argument);
                _timestamps = Process.Start(timingStart) ?? throw new IOException("The video timing reader could not be started.");
                _timingErrors = FfmpegTools.ReadErrorsAsync(_timestamps.StandardError);
            }
            catch { Dispose(); throw; }
        }
        public bool Read(Mat destination, CancellationToken token = default) {
            // 管道一次读取可能只有半帧，填满固定缓冲后才交付调用方
            int length = 0;
            while (length < _pixels.Length) {
                int read = _process.StandardOutput.BaseStream.ReadAsync(_pixels.AsMemory(length), token).AsTask().GetAwaiter().GetResult();
                if (read == 0) {
                    _process.WaitForExitAsync(token).GetAwaiter().GetResult();
                    string error = _errors.GetAwaiter().GetResult();
                    // 仅零退出码且没有残余半帧或解码错误，才视为正常结束
                    if (_process.ExitCode != 0 || length != 0 || error.Length != 0) throw new InvalidDataException("The source video could not be decoded completely. " + error);
                    if (_timestamps != null) {
                        if (ReadTimingLine(token) != null) throw new InvalidDataException("The video frame and timestamp counts differ.");
                        _timestamps.WaitForExitAsync(token).GetAwaiter().GetResult();
                        string timingError = _timingErrors!.GetAwaiter().GetResult();
                        if (_timestamps.ExitCode != 0 || timingError.Length != 0) throw new InvalidDataException("The video timing could not be read completely. " + timingError);
                    }
                    return false;
                }
                length += read;
            }
            destination.Create((int)_info.Height, (int)_info.Width, MatType.CV_8UC3);
            Marshal.Copy(_pixels, 0, destination.Data, length);
            double duration = 1 / _info.FramesPerSecond;
            double position = _frames * duration;
            if (_timestamps != null) {
                string line = ReadTimingLine(token) ?? throw new InvalidDataException("The video frame is missing its timestamp.");
                int separator = line.IndexOf(',');
                if (separator < 0) throw new InvalidDataException("The video frame has an invalid timestamp.");
                // 某些 WMV 帧没有 PTS，仅补齐这一帧；其他帧继续使用实际时间，不能整段改用平均 FPS
                position = _frames == 0 ? 0 : Timing.Position + Timing.Duration;
                var timestampText = line.AsSpan(0, separator);
                if (double.TryParse(timestampText, NumberStyles.Float, CultureInfo.InvariantCulture, out double timestamp) && double.IsFinite(timestamp)) {
                    _firstTimestamp ??= timestamp - position;
                    position = timestamp - _firstTimestamp.Value;
                }
                else if (!timestampText.SequenceEqual("N/A")) throw new InvalidDataException("The video frame has an invalid timestamp.");
                if (double.TryParse(line.AsSpan(separator + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double reportedDuration)
                    && double.IsFinite(reportedDuration) && reportedDuration > 0) duration = reportedDuration;
                if (_frames > 0 && position <= Timing.Position) throw new InvalidDataException("The video frame timestamps are not increasing.");
            }
            Timing = new(position, duration);
            _frames++;
            return true;
        }
        private string? ReadTimingLine(CancellationToken token) {
            string? line;
            do { line = _timestamps!.StandardOutput.ReadLineAsync(token).AsTask().GetAwaiter().GetResult(); }
            while (line != null && string.IsNullOrWhiteSpace(line));
            return line;
        }
        public void Dispose() {
            // 缩略图只读取第一帧，取消也可能提前离开；都要结束进程并排空诊断管道
            try { StopProcess(_process, _errors); }
            finally { if (_timestamps != null) StopProcess(_timestamps, _timingErrors!); }
        }
        private static void StopProcess(Process process, Task<string> errors) {
            try {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                process.WaitForExit(); errors.GetAwaiter().GetResult();
            }
            finally { process.Dispose(); }
        }
    }
}
