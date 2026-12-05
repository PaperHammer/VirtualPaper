using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using OpenCvSharp;

namespace VirtualPaper.ML.SuperResolution.Video;

/// <summary>系统 HEVC 不可用时，以随包精简 FFmpeg 调用 NVIDIA 硬编；不加载整段视频</summary>
internal static class FfmpegVideoEncoder {
    internal static bool SupportsContainer(string extension) => extension.ToLowerInvariant() is ".mp4" or ".m4v" or ".mov" or ".mkv";

    internal static async Task<bool> CanEncodeAsync(uint width, uint height, double fps, CancellationToken token) {
        FfmpegMuxer.EnsureAvailable();
        string output = Path.Combine(Path.GetTempPath(), "vp-hevc-" + Guid.NewGuid().ToString("N") + ".mp4");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try {
            using var black = new Mat((int)height, (int)width, MatType.CV_8UC3, Scalar.Black);
            await WriteAsync(output, width, height, fps, [black], timeout.Token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return true;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return false; }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    internal static async Task WriteAsync(string output, uint width, uint height, double fps, IEnumerable<Mat> frames, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        FfmpegMuxer.EnsureAvailable();
        var start = new ProcessStartInfo(FfmpegMuxer.ExecutablePath) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true
        };
        string[] arguments = ["-hide_banner", "-loglevel", "error", "-n", "-f", "rawvideo", "-pixel_format", "bgr0",
            "-video_size", $"{width}x{height}", "-framerate", fps.ToString("R", CultureInfo.InvariantCulture), "-i", "pipe:0",
            "-an", "-c:v", "hevc_nvenc", "-preset", "p4", "-profile:v", "main", "-pix_fmt", "bgr0",
            "-rc", "vbr", "-cq", "20", "-b:v", "0", "-tag:v", "hvc1", Path.GetFullPath(output)];
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var bgra = new Mat();
        int length = checked((int)((ulong)width * height * 4));
        byte[] buffer = GC.AllocateUninitializedArray<byte>(length);
        using var process = new Process { StartInfo = start };
        if (!process.Start()) throw new IOException("The HEVC encoder could not be started.");
        var errors = FfmpegMuxer.ReadErrorsAsync(process.StandardError);
        try {
            foreach (var frame in frames) {
                token.ThrowIfCancellationRequested();
                if (frame.Width != width || frame.Height != height || frame.Type() != MatType.CV_8UC3)
                    throw new InvalidDataException("The HEVC encoder received an invalid frame.");
                Cv2.CvtColor(frame, bgra, ColorConversionCodes.BGR2BGRA);
                Marshal.Copy(bgra.Data, buffer, 0, length);
                await process.StandardInput.BaseStream.WriteAsync(buffer.AsMemory(0, length), token).ConfigureAwait(false);
            }
            process.StandardInput.Close();
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            string details = await errors.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new InvalidDataException("HEVC hardware encoding is unavailable. " + details);
        }
        catch {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            throw;
        }
    }
}
