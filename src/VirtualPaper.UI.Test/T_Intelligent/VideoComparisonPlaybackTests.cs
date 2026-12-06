using System.Diagnostics;
using VirtualPaper.IntelligentPanel.Services;

namespace VirtualPaper.UI.Test.T_Intelligent;

[TestClass]
public class VideoComparisonPlaybackTests {
    public TestContext TestContext { get; set; } = null!;
    private string _root = null!;
    [TestInitialize] public void Setup() => _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-video-compare-" + Guid.NewGuid().ToString("N"))).FullName;
    [TestCleanup] public void Cleanup() => Directory.Delete(_root, true);

    [TestMethod]
    public async Task DifferentFrameRates_ShareTransportAndOnlyResultAudio_ThenReleaseFiles() {
        string source = await CreateVideoAsync("source.mp4", 24), result = await CreateVideoAsync("result.mp4", 60);
        using (var comparison = new VideoComparisonPlayback()) {
            Assert.IsTrue(comparison.SourcePlayer.IsMuted);
            Assert.IsFalse(comparison.ResultPlayer.IsMuted, "The enhanced video supplies audio by default.");
            Assert.AreSame(comparison.SourcePlayer.TimelineController, comparison.ResultPlayer.TimelineController);
            // 无 XAML 渲染目标时使用帧服务器，让原生播放管线仍可推进
            comparison.SourcePlayer.IsVideoFrameServerEnabled = comparison.ResultPlayer.IsVideoFrameServerEnabled = true;
            await comparison.OpenAsync(source, result, TestContext.CancellationToken);
            Assert.IsTrue(comparison.IsReady);
            await WaitAsync(() => comparison.IsPlaying, comparison);
            comparison.TogglePlayback();
            await WaitAsync(() => !comparison.IsPlaying, comparison);
            comparison.Seek(TimeSpan.FromSeconds(1));
            await WaitAsync(() => Math.Abs(comparison.Position.TotalSeconds - 1) < 0.1, comparison);
            comparison.SetResultAudio(false);
            Assert.IsTrue(comparison.SourcePlayer.IsMuted); Assert.IsTrue(comparison.ResultPlayer.IsMuted);
            comparison.SetResultAudio(true);
            Assert.IsTrue(comparison.SourcePlayer.IsMuted); Assert.IsFalse(comparison.ResultPlayer.IsMuted);
            comparison.TogglePlayback();
            await WaitAsync(() => comparison.IsPlaying, comparison);
        }
        // Dispose 后原始素材与结果均不应继续被比较播放器持有
        await AssertReleasedAsync(source);
        await AssertReleasedAsync(result);
    }

    [TestMethod]
    public async Task UnreadableVideo_FailsWithoutStartingAndCanReleaseFiles() {
        string broken = Path.Combine(_root, "broken.mp4"); await File.WriteAllTextAsync(broken, "not a video", TestContext.CancellationToken);
        using (var comparison = new VideoComparisonPlayback()) {
            await Assert.ThrowsAsync<InvalidOperationException>(() => comparison.OpenAsync(broken, broken, TestContext.CancellationToken));
            Assert.IsFalse(comparison.IsReady); Assert.IsFalse(comparison.IsPlaying);
            Assert.IsNotNull(comparison.Error);
        }
        await AssertReleasedAsync(broken);
    }

    [TestMethod]
    public async Task ClosingWhileLoading_CancelsWaitAndPreventsLatePlayback() {
        string path = await CreateVideoAsync("close.mp4", 30);
        var comparison = new VideoComparisonPlayback();
        var loading = comparison.OpenAsync(path, path, TestContext.CancellationToken);
        comparison.Dispose();
        await Assert.ThrowsAsync<OperationCanceledException>(() => loading);
        Assert.IsFalse(comparison.IsPlaying);
        comparison.Dispose();
        await AssertReleasedAsync(path);
    }

    private async Task AssertReleasedAsync(string path) {
        // WinRT 关闭会异步结束已发出的读取；限定等待，不通过 GC 掩盖资源泄漏
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (true) {
            try { using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return; }
            catch (IOException) { await Task.Delay(20, timeout.Token); }
        }
    }

    private async Task WaitAsync(Func<bool> predicate, VideoComparisonPlayback comparison) {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try { while (!predicate()) await Task.Delay(20, timeout.Token); }
        catch (OperationCanceledException) when (!TestContext.CancellationToken.IsCancellationRequested) {
            Assert.Fail($"Timeline={comparison.SourcePlayer.TimelineController.State}; Source={comparison.SourcePlayer.PlaybackSession.PlaybackState}; Result={comparison.ResultPlayer.PlaybackSession.PlaybackState}; Position={comparison.Position}; Error={comparison.Error}");
        }
    }

    private async Task<string> CreateVideoAsync(string name, int fps) {
        string output = Path.Combine(_root, name);
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Tools", "FFmpeg", "ffmpeg.exe")) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true
        };
        foreach (string argument in new[] { "-v", "error", "-f", "rawvideo", "-pixel_format", "bgr24", "-video_size", "64x32",
            "-framerate", fps.ToString(System.Globalization.CultureInfo.InvariantCulture), "-i", "pipe:0", "-c:v", "libx264", "-pix_fmt", "yuv420p", output }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync(TestContext.CancellationToken);
        try {
            byte[] frame = new byte[64 * 32 * 3]; Array.Fill(frame, (byte)96);
            for (int i = 0; i < fps * 3; i++) await process.StandardInput.BaseStream.WriteAsync(frame, TestContext.CancellationToken);
            process.StandardInput.Close();
            await process.WaitForExitAsync(TestContext.CancellationToken);
            Assert.AreEqual(0, process.ExitCode, await errors);
        }
        finally { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(CancellationToken.None); } }
        return output;
    }
}
