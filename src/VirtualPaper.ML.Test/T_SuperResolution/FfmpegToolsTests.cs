using System.Diagnostics;
using VirtualPaper.Common.Utils.Files;
using VirtualPaper.ML.SuperResolution.Video;

namespace VirtualPaper.ML.Test.T_SuperResolution;

[TestClass]
public class FfmpegToolsTests {
    [TestMethod]
    public async Task DecodeProbe_RejectsErrorDiagnosticsEvenWhenTheToolExitsZero() {
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive"); start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("[Console]::Out.Write('{}'); [Console]::Error.Write('controlled decode error'); exit 0");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => FfmpegTools.RunAsync(start, timeout.Token, rejectErrors: true));
        StringAssert.Contains(error.Message, "controlled decode error");
    }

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
        Assert.AreEqual(container, VideoEnhancementRules.GetContainer(extension));

    [TestMethod]
    [DataRow(".webm")]
    [DataRow(".png")]
    [DataRow("")]
    public void UnsupportedOutput_IsRejected(string extension) =>
        Assert.Throws<NotSupportedException>(() => VideoEnhancementRules.GetContainer(extension));

    [TestMethod]
    public async Task AlreadyCancelled_DoesNotStartAProcess() {
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => FfmpegTools.RunAsync(new("does-not-exist.exe"), cancel.Token));
    }

    [TestMethod]
    public async Task InvalidInput_FailsWithoutChangingSourceOrOverwritingOutput() {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-mux-" + Guid.NewGuid().ToString("N"))).FullName;
        try {
            string input = Path.Combine(root, "含 空格.mp4"), output = Path.Combine(root, "existing.mp4");
            await File.WriteAllTextAsync(input, "invalid video"); await File.WriteAllTextAsync(output, "existing");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await Assert.ThrowsAsync<InvalidDataException>(() => FfmpegTools.ProbeAsync(input, false, timeout.Token));
            Assert.AreEqual("invalid video", await File.ReadAllTextAsync(input));
            Assert.AreEqual("existing", await File.ReadAllTextAsync(output));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task CancelRunningProcess_WaitsUntilTheProcessReleasesItsFiles() {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-mux-cancel-" + Guid.NewGuid().ToString("N"))).FullName;
        using var cancel = new CancellationTokenSource();
        Task<string>? running = null;
        try {
            string held = Path.Combine(root, "held.txt"), ready = Path.Combine(root, "ready.pid");
            // A headless child holds a file and floods stderr. This verifies drain,
            // bounded diagnostics and kill/wait independently of encoding speed.
            var start = new ProcessStartInfo("powershell.exe") {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
            };
            start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive"); start.ArgumentList.Add("-Command");
            // Publish readiness only after its writer closes, so the parent cannot race File.ReadAllTextAsync.
            start.ArgumentList.Add("$f=[IO.File]::Open($env:VP_MUX_HELD,'Create','Write','None'); [IO.File]::WriteAllText($env:VP_MUX_READY+'.tmp',[string]$PID); [IO.File]::Move($env:VP_MUX_READY+'.tmp',$env:VP_MUX_READY); while($true){[Console]::Error.WriteLine(('x'*2048))}");
            start.Environment["VP_MUX_HELD"] = held; start.Environment["VP_MUX_READY"] = ready;
            running = FfmpegTools.RunAsync(start, cancel.Token);
            // 并行推理时子进程启动可能超过 10 秒；启动等待和实际取消不能共用倒计时
            using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            int childId = 0;
            while (!File.Exists(ready) || !int.TryParse(await File.ReadAllTextAsync(ready, startup.Token), out childId)) {
                await Task.Delay(20, startup.Token); if (running.IsCompleted) await running;
            }
            using var child = Process.GetProcessById(childId);
            Assert.IsFalse(running.IsCompleted, "The controlled child exited before cancellation.");
            Assert.Throws<IOException>(() => { using var locked = File.Open(held, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); });
            cancel.Cancel();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await Assert.ThrowsAsync<OperationCanceledException>(() => running.WaitAsync(timeout.Token));
            Assert.IsTrue(child.HasExited, "Cancellation returned before the controlled process exited.");
            // 自有进程必须已退出；文件观察仍受系统过滤驱动或其他进程影响
            // 仅共享冲突可在同一截止时间内重试，持续占用、其他 I/O 错误仍失败
            using (var observer = await OpenReleasedFileAsync())
            using (File.Open(held, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { }

            async Task<FileStream> OpenReleasedFileAsync() {
                while (true) {
                    timeout.Token.ThrowIfCancellationRequested();
                    try { return File.Open(held, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
                    catch (IOException ex) when ((ex.HResult & 0xffff) == 32) { // ERROR_SHARING_VIOLATION
                        await Task.Delay(20, timeout.Token);
                    }
                }
            }
        }
        finally {
            // A readiness/assertion failure must still stop the owned child before deleting its files.
            cancel.Cancel();
            if (running != null) {
                try { await running; }
                catch (OperationCanceledException) { }
            }
            // 进程退出仍立即检查；目录清理的短重试不替代前面的文件可读断言
            Assert.IsTrue(await FileUtil.TryDeleteDirectoryAsync(root, initialDelay: 0, retryDelay: 200),
                "The controlled process stopped, but its temporary directory could not be removed.");
        }
    }
}
