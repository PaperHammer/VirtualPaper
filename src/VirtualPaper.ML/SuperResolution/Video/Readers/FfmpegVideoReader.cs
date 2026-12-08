using System.Diagnostics;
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
            if (!frames.Read(frame, token) || !frame.ImWrite(previewPath)) throw new IOException("The video preview could not be saved.");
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

    public IVideoFrameReader OpenFrames(string path, VideoResolutionInfo info) => new FrameReader(path, info);

    private sealed class FrameReader : IVideoFrameReader {
        private readonly Process _process;
        private readonly Task<string> _errors;
        private readonly byte[] _pixels;
        private readonly VideoResolutionInfo _info;
        internal FrameReader(string path, VideoResolutionInfo info) {
            _info = info; _pixels = GC.AllocateUninitializedArray<byte>(checked((int)((ulong)info.Width * info.Height * 3)));
            var start = new ProcessStartInfo(FfmpegTools.ExecutablePath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            string[] arguments = ["-nostdin", "-hide_banner", "-loglevel", "error", "-threads", "2", "-i", Path.GetFullPath(path), "-map", $"0:{info.PrimaryVideoIndex}",
                "-an", "-sn", "-dn", "-fps_mode", "passthrough", "-pix_fmt", "bgr24", "-c:v", "rawvideo", "-threads:v", "1", "-f", "rawvideo", "pipe:1"];
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            _process = Process.Start(start) ?? throw new IOException("The video decoder could not be started.");
            _errors = FfmpegTools.ReadErrorsAsync(_process.StandardError);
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
                    return false;
                }
                length += read;
            }
            destination.Create((int)_info.Height, (int)_info.Width, MatType.CV_8UC3);
            Marshal.Copy(_pixels, 0, destination.Data, length);
            return true;
        }
        public void Dispose() {
            // 缩略图只读取第一帧，取消也可能提前离开；都要结束进程并排空诊断管道
            try {
                try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                _process.WaitForExit(); _errors.GetAwaiter().GetResult();
            }
            finally { _process.Dispose(); }
        }
    }
}
