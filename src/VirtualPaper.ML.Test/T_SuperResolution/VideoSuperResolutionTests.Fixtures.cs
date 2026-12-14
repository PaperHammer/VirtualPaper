using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using OpenCvSharp;
using VirtualPaper.ML.SuperResolution.Video;

namespace VirtualPaper.ML.Test.T_SuperResolution;

public partial class VideoSuperResolutionTests {
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video", name);

    private static IEnumerable<Mat> ColorFrames(int count, Size size, bool identical = false) {
        for (int i = 0; i < count; i++) {
            using var frame = new Mat(size, MatType.CV_8UC3, new Scalar(30 + (identical ? 0 : i * 5), 70, 150));
            yield return frame;
        }
    }

    // 成品校验不经生产读取器；OpenCV 的文件路径 API 依赖本机代码页，跨区域时会误报零帧
    // 直接解码为 BGR 像素，逐帧借用同一 Mat；枚举结束或提前停止时都释放自有进程
    private static IEnumerable<Mat> ReadOutputFrames(string path, Size size, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        byte[] pixels = new byte[checked(size.Width * size.Height * 3)];
        using var frame = new Mat(size, MatType.CV_8UC3);
        var start = new ProcessStartInfo(FfmpegTools.ExecutablePath) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-threads", "2", "-i", path,
            "-map", "0:v:0", "-an", "-sn", "-dn", "-fps_mode", "passthrough", "-pix_fmt", "bgr24", "-c:v", "rawvideo", "-threads:v", "1", "-f", "rawvideo", "pipe:1" })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("The output decoder could not be started.");
        var errors = process.StandardError.ReadToEndAsync();
        try {
            while (true) {
                int read = process.StandardOutput.BaseStream.ReadAtLeastAsync(pixels, pixels.Length, false, token).AsTask().GetAwaiter().GetResult();
                if (read == 0) break;
                Assert.AreEqual(pixels.Length, read, "The output decoder returned an incomplete frame.");
                Marshal.Copy(pixels, 0, frame.Data, pixels.Length);
                yield return frame;
            }
            process.WaitForExitAsync(token).GetAwaiter().GetResult();
            string error = errors.GetAwaiter().GetResult();
            Assert.AreEqual(0, process.ExitCode, error);
            Assert.AreEqual(string.Empty, error);
        }
        finally {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            process.WaitForExit();
            errors.GetAwaiter().GetResult();
        }
    }

    // 夹具生成明确使用随包软件编码，不经生产后端选择器，也不依赖 Windows 编码器或 GPU
    private static async Task WriteVideoFixtureAsync(string path, IEnumerable<Mat> frames, double fps, CancellationToken token) {
        using var iterator = frames.GetEnumerator();
        Assert.IsTrue(iterator.MoveNext());
        var size = iterator.Current.Size();
        var start = new ProcessStartInfo(FfmpegTools.ExecutablePath) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true
        };
        foreach (string argument in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-n", "-f", "rawvideo",
            "-pixel_format", "bgr24", "-video_size", $"{size.Width}x{size.Height}", "-framerate", fps.ToString("R", CultureInfo.InvariantCulture),
            "-i", "pipe:0", "-an", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "16", "-bf", "0", "-pix_fmt", "yuv420p", path })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("The fixture encoder could not be started.");
        var errors = process.StandardError.ReadToEndAsync();
        byte[] pixels = new byte[checked(size.Width * size.Height * 3)];
        try {
            do {
                token.ThrowIfCancellationRequested();
                var frame = iterator.Current;
                Assert.AreEqual(size, frame.Size());
                Assert.AreEqual(MatType.CV_8UC3, frame.Type());
                Assert.IsTrue(frame.IsContinuous());
                Marshal.Copy(frame.Data, pixels, 0, pixels.Length);
                await process.StandardInput.BaseStream.WriteAsync(pixels, token);
            } while (iterator.MoveNext());
            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
            Assert.AreEqual(0, process.ExitCode, await errors);
        }
        finally {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync();
            await errors;
        }
    }
}
