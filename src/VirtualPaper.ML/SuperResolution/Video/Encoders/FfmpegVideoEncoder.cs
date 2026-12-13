using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using OpenCvSharp;
using VirtualPaper.ML.SuperResolution.Video.Interfaces;
using static VirtualPaper.ML.SuperResolution.Video.VideoResolutionInfo;

namespace VirtualPaper.ML.SuperResolution.Video.Encoders;

public enum FfmpegEncoderBackend { Nvidia, MediaFoundation, Software }

/// <summary>同一帧流直接编码最终容器，并复制其余轨道；后端只决定编码参数</summary>
public sealed class FfmpegVideoEncoder(FfmpegEncoderBackend backend = FfmpegEncoderBackend.Nvidia) : IVideoEncoder {
    public bool Supports(VideoEncodingOptions options) => options.IsContainerSupported
        && (backend == FfmpegEncoderBackend.Software || options.AllowHardwareAcceleration)
        && (backend != FfmpegEncoderBackend.MediaFoundation || OperatingSystem.IsWindows());

    public async Task<bool> CanEncodeAsync(VideoEncodingOptions options, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        if (!Supports(options)) return false;
        FfmpegTools.EnsureAvailable();
        string output = Path.Combine(Path.GetTempPath(), "vp-encoder-" + Guid.NewGuid().ToString("N") + ".mp4");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try {
            // 硬件按实际尺寸预检；软件只验证编码器可运行，避免预检就执行一次 8K 编码
            var probe = options with { SourcePath = null, Source = null, OutputExtension = ".mp4" };
            if (backend == FfmpegEncoderBackend.Software) probe = probe with { Width = Math.Min(probe.Width, 64u), Height = Math.Min(probe.Height, 64u) };
            using var frame = new Mat((int)probe.Height, (int)probe.Width, MatType.CV_8UC3, Scalar.Black);
            await WriteAsync(output, probe, [frame], timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.ComponentModel.Win32Exception) { return false; }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    public async Task<bool> TryEncodeAsync(string output, VideoEncodingOptions options, IEnumerable<Mat> frames, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        // 先确认硬件可用，再读取 AI 帧，避免为不支持的后端重复推理
        if (!Supports(options) || backend != FfmpegEncoderBackend.Software && !await CanEncodeAsync(options, token).ConfigureAwait(false)) return false;
        await WriteAsync(output, options, frames, token).ConfigureAwait(false);
        return true;
    }

    private async Task WriteAsync(string output, VideoEncodingOptions options, IEnumerable<Mat> frames, CancellationToken token) {
        FfmpegTools.EnsureAvailable();
        var start = CreateStartInfo(output, options);
        byte[] pixels = GC.AllocateUninitializedArray<byte>(checked((int)((ulong)options.Width * options.Height * 3)));
        using var process = Process.Start(start) ?? throw new IOException("The video encoder could not be started.");
        var errors = FfmpegTools.ReadErrorsAsync(process.StandardError);
        // 区分编码进程断开管道与模型本身的 IOException，后者必须保留原始异常
        bool pipeFailed = false;
        try {
            foreach (var frame in frames) {
                token.ThrowIfCancellationRequested();
                if (frame.Width != options.Width || frame.Height != options.Height || frame.Type() != MatType.CV_8UC3) throw new InvalidDataException("The video encoder received an invalid frame.");
                int stride = frame.Width * 3;
                if (frame.IsContinuous()) Marshal.Copy(frame.Data, pixels, 0, pixels.Length);
                else for (int row = 0; row < frame.Height; row++) Marshal.Copy(frame.Ptr(row), pixels, row * stride, stride);
                try { await process.StandardInput.BaseStream.WriteAsync(pixels, token).ConfigureAwait(false); }
                catch (IOException) { pipeFailed = true; throw; }
            }
            process.StandardInput.Close();
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            string details = await errors.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidDataException("Video encoding failed. " + details);
        }
        catch (Exception ex) {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            string details = await errors.ConfigureAwait(false);
            if (pipeFailed && !token.IsCancellationRequested) throw new InvalidDataException("Video encoding failed. " + details, ex);
            throw;
        }
    }

    // 参数构造不启动进程；各后端共用相同的输入、轨道映射和输出容器规则
    private ProcessStartInfo CreateStartInfo(string output, VideoEncodingOptions options) {
        var start = new ProcessStartInfo(FfmpegTools.ExecutablePath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true };
        var args = start.ArgumentList;
        string container = VideoEnhancementRules.GetContainer(options.OutputExtension);
        // 输入 0 接收增强帧；保留源视频相对音频等轨道的起始偏移
        foreach (string value in new[] { "-hide_banner", "-loglevel", "error", "-xerror", "-n", "-f", "rawvideo", "-pixel_format", "bgr24",
            "-video_size", $"{options.Width}x{options.Height}", "-framerate", options.FrameRate.ToString("R", CultureInfo.InvariantCulture) }) args.Add(value);
        // 原始 BGR 管道不携带 AVFrame 颜色标签，仅设置输出参数仍可能被未知的输入标签覆盖
        // 保留原色度和传递函数；BGR 像素本身使用全范围，YUV 矩阵与范围在输出端设置
        args.Add("-color_range"); args.Add("pc");
        if (options.Source is { } inputColor) {
            foreach (string field in new[] { "color_primaries", "color_transfer" }) {
                string value = Text(inputColor.PrimaryVideo, field);
                if (value.Length == 0 || value == "unknown") continue;
                args.Add(field == "color_transfer" ? "-color_trc" : "-color_primaries"); args.Add(value);
            }
        }
        if (options.Source is { } timing && Math.Abs(timing.StartOffset) > 0.000001) { args.Add("-itsoffset"); args.Add(timing.StartOffset.ToString("R", CultureInfo.InvariantCulture)); }
        args.Add("-i"); args.Add("pipe:0");
        if (options.SourcePath != null && options.Source is { } source) {
            args.Add("-i"); args.Add(Path.GetFullPath(options.SourcePath));
            foreach (string value in new[] { "-map_metadata", "1", "-map_chapters", "1" }) args.Add(value);
            // 输出主视频来自输入 0，其余轨道按源顺序来自输入 1；元数据与默认标记跟随同一映射
            var order = new[] { source.PrimaryVideo }.Concat(source.CopiedStreams).ToArray();
            for (int i = 0; i < order.Length; i++) {
                int sourceIndex = (int)Number(order[i], "index");
                args.Add("-map"); args.Add(i == 0 ? "0:v:0" : $"1:{sourceIndex}");
                args.Add($"-map_metadata:s:{i}"); args.Add($"1:s:{sourceIndex}");
                // OBS 的 MP4 轨道名称读作 name，MOV 封装器通过 title 写回同一个名称字段
                var tags = Child(order[i], "tags");
                string trackName = Text(tags, "name");
                if ((container is "mp4" or "mov") && trackName.Length > 0 && Text(tags, "title").Length == 0) {
                    args.Add($"-metadata:s:{i}"); args.Add("title=" + trackName);
                }
                var flags = Child(order[i], "disposition").EnumerateObject().Where(flag => flag.Value.GetInt32() != 0).Select(flag => flag.Name).ToArray();
                args.Add($"-disposition:{i}"); args.Add(flags.Length == 0 ? "0" : string.Join('+', flags));
            }
            // 解码时已经按方向信息旋转像素，清除旋转标记，避免播放器再次旋转
            args.Add("-metadata:s:v:0"); args.Add("rotate=0");
        }
        // 只重编码增强后的主视频，其他轨道直接复制
        foreach (string value in new[] { "-c", "copy", "-c:v:0", CodecName(options.Codec), "-fps_mode:v:0", "passthrough", "-pix_fmt:v:0", backend == FfmpegEncoderBackend.MediaFoundation ? "nv12" : "yuv420p" }) args.Add(value);
        bool hevc = options.Codec == VideoCodec.Hevc;
        if (backend == FfmpegEncoderBackend.Software) {
            foreach (string value in new[] { "-preset:v:0", "veryfast", "-crf:v:0", "20", "-threads:v:0", Math.Clamp(Environment.ProcessorCount / 2, 1, 8).ToString(CultureInfo.InvariantCulture) }) args.Add(value);
            if (hevc) { args.Add("-x265-params:v:0"); args.Add($"pools={Math.Clamp(Environment.ProcessorCount / 2, 1, 4)}:frame-threads=1:rc-lookahead=4:bframes=2:log-level=error"); }
        }
        else if (backend == FfmpegEncoderBackend.MediaFoundation) {
            foreach (string value in new[] { "-hw_encoding:v:0", "1", "-rate_control:v:0", "quality", "-quality:v:0", "80" }) args.Add(value);
        }
        else {
            foreach (string value in new[] { "-preset:v:0", "p4", "-profile:v:0", hevc ? "main" : "high", "-rc:v:0", "vbr", "-cq:v:0", "20", "-b:v:0", "0" }) args.Add(value);
        }
        // ASF 不保留负 DTS，禁用 B 帧避免封装时整体平移音画时间轴
        if (container == "asf") { args.Add("-bf:v:0"); args.Add("0"); }
        if (hevc) { args.Add("-tag:v:0"); args.Add("hvc1"); }
        if (options.Source is { } media) {
            foreach (string field in new[] { "color_primaries", "color_transfer", "color_space", "color_range" }) {
                string key = field == "color_transfer" ? "color_trc" : field == "color_space" ? "colorspace" : field;
                string value = Text(media.PrimaryVideo, field);
                if (value.Length > 0 && value != "unknown") { args.Add($"-{key}:v:0"); args.Add(value); }
            }
            args.Add("-aspect:v:0"); args.Add((options.Width / (double)options.Height * media.PixelAspectRatio).ToString("R", CultureInfo.InvariantCulture));
        }
        args.Add("-f"); args.Add(container); args.Add(Path.GetFullPath(output));
        return start;
    }

    private string CodecName(VideoCodec codec) => backend switch {
        FfmpegEncoderBackend.Software => codec == VideoCodec.Hevc ? "libx265" : "libx264",
        FfmpegEncoderBackend.MediaFoundation => codec == VideoCodec.Hevc ? "hevc_mf" : "h264_mf",
        _ => codec == VideoCodec.Hevc ? "hevc_nvenc" : "h264_nvenc"
    };
}
