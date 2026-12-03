using System.Diagnostics;
using System.Text;
using VirtualPaper.Common;
using VirtualPaper.Services;
using VirtualPaper.Utils.Services;

namespace VirtualPaper.Core.Test.T_WindowsService;

[TestClass]
[TestCategory("Backend")]
public class OwnedProcessLifetimeTests {
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OwnedProcessTree_ExitsAfterTerminationOrJobClose(bool closeJob) {
        // 只启动本测试拥有的无窗口进程，子进程在父进程加入 Job 后创建，以验证继承关系
        const string script = """
            $null = [Console]::ReadLine()
            $info = New-Object System.Diagnostics.ProcessStartInfo
            $info.FileName = (Get-Process -Id $PID).Path
            $info.Arguments = '-NoLogo -NoProfile -NonInteractive -Command "Start-Sleep -Seconds 120"'
            $info.UseShellExecute = $false
            $info.CreateNoWindow = $true
            $child = [System.Diagnostics.Process]::Start($info)
            [Console]::WriteLine($child.Id)
            Start-Sleep -Seconds 120
            """;
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe")) {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
        };
        foreach (string argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) }) info.ArgumentList.Add(argument);

        using var jobs = new JobService();
        using var launcher = new ProcessLauncher();
        var childStarted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        launcher.OutputDataReceived += (_, args) => {
            if (int.TryParse(args.Data, out int pid)) childStarted.TrySetResult(pid);
        };
        Process? parent = null, child = null;
        try {
            launcher.Launch(info);
            parent = Process.GetProcessById(launcher.ProcessId);
            Assert.IsTrue(jobs.AddProcess(parent.Id, PluginName.ScrSaver));
            launcher.BeginOutputReadLine();
            launcher.WriteStdin("start");
            int childId = await childStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreNotEqual(Environment.ProcessId, childId);
            Assert.AreNotEqual(parent.Id, childId);
            child = Process.GetProcessById(childId);
            Assert.IsFalse(parent.HasExited);
            Assert.IsFalse(child.HasExited);

            if (closeJob) jobs.Close();
            else launcher.Kill();
            await Task.WhenAll(parent.WaitForExitAsync(), child.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsTrue(parent.HasExited);
            Assert.IsTrue(child.HasExited);
        }
        finally {
            try { await StopOwnedProcessAsync(child); }
            finally { await StopOwnedProcessAsync(parent); }
        }
    }

    private static async Task StopOwnedProcessAsync(Process? process) {
        if (process == null) return;
        using (process) {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [TestMethod]
    public async Task Launcher_CanBeDisposedFromItsExitNotification_AndKilledAgainSafely() {
        using var launcher = new ProcessLauncher();
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        launcher.Exited += (_, _) => { launcher.Dispose(); exited.TrySetResult(); };
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe")) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 120" })
            info.ArgumentList.Add(argument);
        Process? owned = null;
        try {
            launcher.Launch(info);
            owned = Process.GetProcessById(launcher.ProcessId);
            _ = owned.Handle;
            launcher.Kill();
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await owned.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsTrue(launcher.HasExited);
            launcher.Kill();
            Assert.IsTrue(owned.HasExited);
        }
        finally { await StopOwnedProcessAsync(owned); }
    }
}
