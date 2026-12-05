using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace VirtualPaper.ML.SuperResolution.Video;

/// <summary>仅复制已有视频与音轨，使用随应用分发的精简 FFmpeg 写入目标容器</summary>
internal static class FfmpegMuxer {
    internal static string ExecutablePath => Path.Combine(AppContext.BaseDirectory, "Tools", "FFmpeg", "ffmpeg.exe");

    internal static string GetContainer(string extension) => extension.ToLowerInvariant() switch {
        ".mp4" or ".m4v" => "mp4",
        ".mov" => "mov",
        ".mkv" => "matroska",
        ".avi" => "avi",
        ".wmv" or ".asf" => "asf",
        ".3gp" => "3gp",
        ".3g2" => "3g2",
        _ => throw new NotSupportedException("The video output container is not supported.")
    };

    internal static void EnsureAvailable() {
        if (!File.Exists(ExecutablePath)) throw new FileNotFoundException("The bundled video packaging tool is missing.", ExecutablePath);
    }

    internal static Task MuxAsync(string video, string audioSource, string output, CancellationToken token, double? frameRate = null) {
        EnsureAvailable();
        var start = new ProcessStartInfo(ExecutablePath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        string container = GetContainer(Path.GetExtension(output));
        string[] arguments = ["-nostdin", "-hide_banner", "-loglevel", "error", "-n",
            "-i", Path.GetFullPath(video), "-i", Path.GetFullPath(audioSource),
            "-map", "0:v:0", "-map", "1:a:0?", "-map_metadata", "1", "-c", "copy"];
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        if (container == "avi" && frameRate is > 0) {
            // AVI 否则会把 MP4 的时间基当作帧率，写出大量空帧和错误帧数
            start.ArgumentList.Add("-r"); start.ArgumentList.Add(frameRate.Value.ToString("R", CultureInfo.InvariantCulture));
        }
        if (container == "asf") {
            // ASF 需要 Annex B 码流；直接写 AVCC 会使分隔 NAL 被误当作视频帧
            start.ArgumentList.Add("-bsf:v"); start.ArgumentList.Add("h264_mp4toannexb");
        }
        start.ArgumentList.Add("-f"); start.ArgumentList.Add(container); start.ArgumentList.Add(Path.GetFullPath(output));
        return RunAsync(start, token);
    }

    internal static async Task RunAsync(ProcessStartInfo start, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = start };
        if (!process.Start()) throw new IOException("The video packaging tool could not be started.");
        var errors = ReadErrorsAsync(process.StandardError);
        try {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) {
            // 先结束并等待外部进程退出，再允许上层删除临时文件
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { } // 取消与进程正常退出可能同时发生
            await process.WaitForExitAsync().ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            throw;
        }
        string details = await errors.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidDataException($"The video could not be packaged in the requested format. {details}");
    }

    internal static async Task<string> ReadErrorsAsync(StreamReader reader) {
        const int limit = 4096;
        var text = new StringBuilder();
        var buffer = new char[1024];
        int count;
        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) != 0) {
            text.Append(buffer, 0, count);
            if (text.Length > limit) text.Remove(0, text.Length - limit);
        }
        return text.ToString().Trim();
    }
}
