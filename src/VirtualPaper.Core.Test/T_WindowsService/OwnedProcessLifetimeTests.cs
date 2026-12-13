using System.Diagnostics;
using System.Collections.Concurrent;
using System.Text;
using VirtualPaper.Common;
using VirtualPaper.Services;
using VirtualPaper.Utils.Services;

namespace VirtualPaper.Core.Test.T_WindowsService;

[TestClass]
[TestCategory("Backend")]
[DoNotParallelize] // 进程握手与退出使用真实 OS 调度，和纯逻辑并发用例分开执行
public class OwnedProcessLifetimeTests {
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OwnedProcessTree_ExitsAfterTerminationOrJobClose(bool closeJob) {
        // 只启动本测试拥有的无窗口进程，子进程在父进程加入 Job 后创建，以验证继承关系
        const string script = """
            [IO.File]::AppendAllText('__TRACE__', "ready`n")
            $null = [Console]::ReadLine()
            [IO.File]::AppendAllText('__TRACE__', "input received`n")
            $info = New-Object System.Diagnostics.ProcessStartInfo
            $info.FileName = (Get-Process -Id $PID).Path
            $info.Arguments = '-NoLogo -NoProfile -NonInteractive -Command "Start-Sleep -Seconds 120"'
            $info.UseShellExecute = $false
            $info.CreateNoWindow = $true
            $child = [System.Diagnostics.Process]::Start($info)
            [IO.File]::AppendAllText('__TRACE__', "child pid: $($child.Id)`n")
            [Console]::WriteLine($child.Id)
            Start-Sleep -Seconds 120
            """;
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe")) {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
        };
        string trace = Path.Combine(Path.GetTempPath(), "vp-owned-process-" + Guid.NewGuid().ToString("N") + ".log");
        foreach (string argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(script.Replace("__TRACE__", trace.Replace("'", "''")))) }) info.ArgumentList.Add(argument);

        using var jobs = new JobService();
        using var launcher = new ProcessLauncher();
        var childStarted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = new ConcurrentQueue<string>();
        launcher.OutputDataReceived += (_, args) => {
            output.Enqueue(args.Data ?? "<null>");
            if (int.TryParse(args.Data, out int pid)) childStarted.TrySetResult(pid);
        };
        Process? parent = null, child = null;
        string phase = "starting parent";
        bool passed = false;
        try {
            launcher.Launch(info);
            parent = Process.GetProcessById(launcher.ProcessId);
            Assert.IsTrue(jobs.AddProcess(parent.Id, PluginName.ScrSaver));
            launcher.BeginOutputReadLine();
            launcher.WriteStdin("start");
            phase = "waiting for child PID";
            int childId = await childStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreNotEqual(Environment.ProcessId, childId);
            Assert.AreNotEqual(parent.Id, childId);
            child = Process.GetProcessById(childId);
            Assert.IsFalse(parent.HasExited);
            Assert.IsFalse(child.HasExited);

            if (closeJob) jobs.Close();
            else launcher.Kill();
            phase = "waiting for process tree exit";
            await Task.WhenAll(parent.WaitForExitAsync(), child.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsTrue(parent.HasExited);
            Assert.IsTrue(child.HasExited);
            passed = true;
        }
        catch (TimeoutException ex) {
            string progress;
            try { progress = File.Exists(trace) ? File.ReadAllText(trace) : "no script progress"; }
            catch (IOException error) { progress = error.Message; }
            throw new TimeoutException($"{phase}; parent={parent?.Id}; exited={parent?.HasExited}; "
                + $"pool threads={ThreadPool.ThreadCount}, pending={ThreadPool.PendingWorkItemCount}; "
                + $"stdout=[{string.Join(",", output)}]; script=[{progress}]; trace={trace}", ex);
        }
        finally {
            try { await StopOwnedProcessAsync(child); }
            finally { await StopOwnedProcessAsync(parent); }
            if (passed) {
                try { File.Delete(trace); }
                catch (IOException ex) { Console.WriteLine($"Process diagnostic retained: {trace} | {ex.Message}"); }
            }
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
