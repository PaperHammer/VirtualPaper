using System.Diagnostics;
using VirtualPaper.ML.SuperResolution.Video;

namespace VirtualPaper.ML.Test.T_SuperResolution;

[TestClass]
public class FfmpegMuxerTests {
    [TestMethod]
    [DataRow(".mp4", "mp4")]
    [DataRow(".M4V", "mp4")]
    [DataRow(".mov", "mov")]
    [DataRow(".mkv", "matroska")]
    [DataRow(".avi", "avi")]
    [DataRow(".wmv", "asf")]
    [DataRow(".asf", "asf")]
    [DataRow(".3gp", "3gp")]
    [DataRow(".3g2", "3g2")]
    public void SupportedExtension_SelectsItsActualContainer(string extension, string container) =>
        Assert.AreEqual(container, FfmpegMuxer.GetContainer(extension));

    [TestMethod]
    [DataRow(".webm")]
    [DataRow(".png")]
    [DataRow("")]
    public void UnsupportedOutput_IsRejected(string extension) =>
        Assert.Throws<NotSupportedException>(() => FfmpegMuxer.GetContainer(extension));

    [TestMethod]
    public async Task AlreadyCancelled_DoesNotStartAProcess() {
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => FfmpegMuxer.RunAsync(new("does-not-exist.exe"), cancel.Token));
    }

    [TestMethod]
    public async Task InvalidInput_FailsWithoutChangingSourceOrOverwritingOutput() {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-mux-" + Guid.NewGuid().ToString("N"))).FullName;
        try {
            string input = Path.Combine(root, "含 空格.mp4"), output = Path.Combine(root, "existing.mp4");
            await File.WriteAllTextAsync(input, "invalid video"); await File.WriteAllTextAsync(output, "existing");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await Assert.ThrowsAsync<InvalidDataException>(() => FfmpegMuxer.MuxAsync(input, input, output, timeout.Token));
            Assert.AreEqual("invalid video", await File.ReadAllTextAsync(input));
            Assert.AreEqual("existing", await File.ReadAllTextAsync(output));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task CancelRunningProcess_WaitsUntilTheProcessReleasesItsFiles() {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-mux-cancel-" + Guid.NewGuid().ToString("N"))).FullName;
        try {
            string held = Path.Combine(root, "held.txt");
            // A headless child holds a file and floods stderr. This verifies drain,
            // bounded diagnostics and kill/wait independently of encoding speed.
            var start = new ProcessStartInfo("powershell.exe") {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
            };
            start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-Command");
            start.ArgumentList.Add("$f=[IO.File]::Open($env:VP_MUX_HELD,'Create','Write','None'); while($true){[Console]::Error.WriteLine(('x'*2048))}");
            start.Environment["VP_MUX_HELD"] = held;
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var running = FfmpegMuxer.RunAsync(start, cancel.Token);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!File.Exists(held)) { await Task.Delay(20, timeout.Token); if (running.IsCompleted) await running; }
            cancel.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => running.WaitAsync(timeout.Token));
            using var exclusive = File.Open(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
