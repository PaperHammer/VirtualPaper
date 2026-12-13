using System.ComponentModel;
using System.Diagnostics;
using Moq;
using VirtualPaper.Common;

namespace VirtualPaper.Core.Test.T_ScrSreen;

public partial class ScrControlTests {
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TerminationFailure_RetainsSessionAndBlocksAnotherPreview(bool closePipeFails) {
        var observed = new List<bool>();
        _sut.RunningChanged += (_, _) => observed.Add(_sut.IsRunning);
        await _sut.StartAsync();
        FireTick();
        SimulateWpLoaded();
        _launcher.Setup(item => item.Kill()).Throws(new Win32Exception("Termination was denied."));
        if (closePipeFails) _launcher.Setup(item => item.WriteStdin(It.IsAny<string>())).Throws(new IOException("Pipe closed."));

        ReportActivity();
        if (!closePipeFails) _time.Advance(TimeSpan.FromSeconds(5));

        Assert.IsTrue(_sut.IsRunning, "A failed termination must not report that the visible screen saver has exited.");
        CollectionAssert.AreEqual(new[] { true }, observed);
        Assert.IsFalse(await _sut.PreviewAsync());
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Once);
        _timer.Verify(item => item.Start(), Times.Once);
        Assert.AreEqual(1, _time.ActiveTimers, "Keep a bounded retry timer while the original process remains alive.");

        SimulateProcessExited();
        Assert.IsFalse(_sut.IsRunning);
        CollectionAssert.AreEqual(new[] { true, false }, observed);
        Assert.AreEqual(0, _time.ActiveTimers);
        _timer.Verify(item => item.Start(), Times.Exactly(2));
    }

    [TestMethod]
    public async Task TerminationPending_WaitsForActualExit_AndIgnoresLateReadyMessages() {
        await _sut.StartAsync();
        FireTick();
        SimulateWpLoaded();
        _launcher.Setup(item => item.Kill()); // Kill 已返回，但操作系统尚未报告进程退出
        ReportActivity();
        _time.Advance(TimeSpan.FromSeconds(5));
        SimulateWpLoaded();

        Assert.IsTrue(_sut.IsRunning);
        Assert.IsFalse(await _sut.PreviewAsync());
        _timer.Verify(item => item.Start(), Times.Once);
        SimulateProcessExited();
        Assert.IsFalse(_sut.IsRunning);
        Assert.AreEqual(0, _time.ActiveTimers);
        _timer.Verify(item => item.Start(), Times.Exactly(2));
    }

    [TestMethod]
    public async Task TerminationFailure_RetriesWithoutRestartingIdle_ThenReleasesTheSession() {
        await _sut.StartAsync();
        FireTick();
        SimulateWpLoaded();
        int attempts = 0;
        _launcher.Setup(item => item.Kill()).Callback(() => {
            if (++attempts == 1) throw new Win32Exception("Temporary failure.");
            _launcher.SetupGet(item => item.HasExited).Returns(true);
        });
        ReportActivity();
        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.IsTrue(_sut.IsRunning);

        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.AreEqual(2, attempts);
        Assert.IsFalse(_sut.IsRunning);
        Assert.AreEqual(0, _time.ActiveTimers);
        _timer.Verify(item => item.Start(), Times.Exactly(2));
        FireTick();
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Exactly(2));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task JobRegistrationFailure_StopsTheProcessBeforeAcceptingReady(bool throws) {
        if (throws) _jobService.Setup(item => item.AddProcess(It.IsAny<int>(), PluginName.ScrSaver))
            .Throws(new Win32Exception("Job assignment failed."));
        else _jobService.Setup(item => item.AddProcess(It.IsAny<int>(), PluginName.ScrSaver)).Returns(false);
        await _sut.StartAsync();
        FireTick();
        SimulateWpLoaded();

        Assert.IsFalse(_sut.IsRunning);
        _launcher.Verify(item => item.Kill(), Times.Once);
        _launcher.Verify(item => item.BeginOutputReadLine(), Times.Never);
        _timer.Verify(item => item.Start(), Times.Exactly(2));
        Assert.AreEqual(0, _time.ActiveTimers);
        _native.Verify(item => item.LockWorkStation(), Times.Never);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DisposeDuringTerminationFailure_KeepsTheProcessHandleUntilExit(bool receiveExitEvent) {
        const int processId = 42;
        _launcher.SetupGet(item => item.ProcessId).Returns(processId);
        await _sut.StartAsync();
        FireTick();
        SimulateWpLoaded();
        int attempts = 0;
        _launcher.Setup(item => item.Kill()).Callback(() => {
            if (++attempts == 1 || receiveExitEvent) throw new Win32Exception("Termination was denied.");
            _launcher.SetupGet(item => item.HasExited).Returns(true);
        });

        _sut.Dispose();
        Assert.IsTrue(_sut.IsRunning);
        _launcher.Verify(item => item.Dispose(), Times.Never);
        _jobService.Verify(item => item.StopPlugin(It.IsAny<int>()), Times.Never);
        _time.Advance(TimeSpan.FromSeconds(5));
        if (receiveExitEvent) SimulateProcessExited();
        _sut.Dispose();
        _time.Advance(TimeSpan.FromSeconds(20));

        Assert.IsFalse(_sut.IsRunning);
        Assert.AreEqual(0, _time.ActiveTimers);
        Assert.AreEqual(2, attempts);
        _jobService.Verify(item => item.AddProcess(processId, PluginName.ScrSaver), Times.Once);
        _jobService.Verify(item => item.StopPlugin(processId), Times.Once);
        _launcher.Verify(item => item.Dispose(), Times.Once);
        _timer.Verify(item => item.Start(), Times.Once);
    }

    [TestMethod]
    public async Task TerminationStatusFailure_WaitsForTheExitEventInsteadOfAssumingSuccess() {
        await _sut.StartAsync();
        FireTick();
        SimulateWpLoaded();
        _launcher.Setup(item => item.Kill());
        _launcher.SetupGet(item => item.HasExited).Throws(new Win32Exception("Process status is temporarily unavailable."));
        ReportActivity();
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.IsTrue(_sut.IsRunning);
        Assert.IsFalse(await _sut.PreviewAsync());
        _timer.Verify(item => item.Start(), Times.Once);
        SimulateProcessExited();
        Assert.IsFalse(_sut.IsRunning);
        Assert.AreEqual(0, _time.ActiveTimers);
    }

    [TestMethod]
    public async Task TerminationWithSynchronousExit_CleansUpAndNotifiesOnce() {
        var observed = new List<bool>();
        _sut.RunningChanged += (_, _) => observed.Add(_sut.IsRunning);
        await _sut.StartAsync();
        FireTick();
        SimulateWpLoaded();
        _launcher.Setup(item => item.Kill()).Callback(SimulateProcessExited);
        ReportActivity();
        _time.Advance(TimeSpan.FromSeconds(5));

        CollectionAssert.AreEqual(new[] { true, false }, observed);
        Assert.IsFalse(_sut.IsRunning);
        Assert.AreEqual(0, _time.ActiveTimers);
        _launcher.Verify(item => item.Kill(), Times.Once);
        _timer.Verify(item => item.Start(), Times.Exactly(2));
    }

    [TestMethod]
    public async Task JobRegistrationAndTerminationFailure_CannotStartAnotherUnprotectedProcess() {
        _jobService.Setup(item => item.AddProcess(It.IsAny<int>(), PluginName.ScrSaver)).Returns(false);
        _launcher.Setup(item => item.Kill()).Throws(new Win32Exception("Temporary termination failure."));
        await _sut.StartAsync();
        FireTick();

        Assert.IsFalse(_sut.IsRunning);
        Assert.IsFalse(await _sut.PreviewAsync());
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Once);
        _launcher.Verify(item => item.BeginOutputReadLine(), Times.Never);
        _timer.Verify(item => item.Start(), Times.Once);
        Assert.AreEqual(1, _time.ActiveTimers);
        SimulateProcessExited();
        Assert.AreEqual(0, _time.ActiveTimers);
        _timer.Verify(item => item.Start(), Times.Exactly(2));
    }
}
