using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace VirtualPaper.ML.SuperResolution.Video;

/// <summary>随包媒体工具的启动、受限输出与取消清理</summary>
internal static class FfmpegTools {
    internal static string ExecutablePath => ToolPath("ffmpeg");
    internal static string ProbePath => ToolPath("ffprobe");
    private static string ToolPath(string name) => Path.Combine(AppContext.BaseDirectory, "Tools", "FFmpeg", name + (OperatingSystem.IsWindows() ? ".exe" : ""));
    internal static void EnsureAvailable() {
        foreach (string path in new[] { ExecutablePath, ProbePath })
            if (!File.Exists(path)) throw new FileNotFoundException("The bundled media tool is missing.", path);
    }

    // 缩略图只查清单；处理前统计实际解码帧数，避免容器声明数与可显示帧数不一致
    internal static async Task<JsonElement> ProbeAsync(string path, bool countPackets, CancellationToken token, int? sampleStream = null,
        bool countDecodedFrames = false) {
        EnsureAvailable();
        var start = new ProcessStartInfo(ProbePath) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in new[] { "-v", "error", "-show_streams", "-show_format", "-show_chapters", "-show_data_hash", "sha256", "-of", "json" }) start.ArgumentList.Add(argument);
        if (countPackets) start.ArgumentList.Add("-count_packets");
        if (countDecodedFrames) start.ArgumentList.Add("-count_frames");
        if (sampleStream is int index)
            foreach (string argument in new[] { "-select_streams", index.ToString(System.Globalization.CultureInfo.InvariantCulture), "-read_intervals", "%+#64", "-show_entries", "packet=pts_time,dts_time,duration_time" }) start.ArgumentList.Add(argument);
        start.ArgumentList.Add(Path.GetFullPath(path));
        using var json = JsonDocument.Parse(await RunAsync(start, token, rejectErrors: countDecodedFrames).ConfigureAwait(false));
        return json.RootElement.Clone();
    }

    internal static async Task<string> RunAsync(ProcessStartInfo start, CancellationToken token, bool rejectErrors = false) {
        token.ThrowIfCancellationRequested();
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        using var process = Process.Start(start) ?? throw new IOException("The media tool could not be started.");
        // 同时读取两条管道，避免子进程因 stderr 写满而等待；输出大小各自设限
        var output = ReadTextAsync(process.StandardOutput, 4 * 1024 * 1024, token);
        var errors = ReadErrorsAsync(process.StandardError);
        try {
            string text = await output.ConfigureAwait(false);
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            string details = await errors.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0 || rejectErrors && details.Length != 0)
                throw new InvalidDataException("The media file could not be processed. " + details);
            return text;
        }
        finally {
            // 取消或解析失败也先结束并等待进程，避免返回后仍持有媒体文件
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            await errors.ConfigureAwait(false);
        }
    }

    private static async Task<string> ReadTextAsync(StreamReader reader, int limit, CancellationToken token) {
        var text = new StringBuilder(); char[] buffer = new char[4096]; int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0) {
            if (text.Length + count > limit) throw new InvalidDataException("The media metadata is too large.");
            text.Append(buffer, 0, count);
        }
        return text.ToString();
    }

    internal static async Task<string> ReadErrorsAsync(StreamReader reader) {
        var text = new StringBuilder(); char[] buffer = new char[1024]; int count;
        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0) {
            text.Append(buffer, 0, count);
            if (text.Length > 4096) text.Remove(0, text.Length - 4096);
        }
        return text.ToString().Trim();
    }
}
