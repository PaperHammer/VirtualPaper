using System.Diagnostics;
using Microsoft.Win32;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Cores.AppUpdate;

namespace VirtualPaper.Core.Test.T_ScrSreen;

public partial class ScrControlTests {
    [TestMethod]
    [DoNotParallelize]
    public async Task Preview_CanceledWhileWaitingForUpdates_PreservesExistingIdleTimer() {
        await _sut.StartAsync();
        var idleTick = _capturedTick;
        _timer.Invocations.Clear();
        UpdateLock.RegisterAll();
        UpdateLock.ReleaseAll();
        UpdateLock.Lock(PluginName.ScrSaver);
        using var lifetime = new CancellationTokenSource();
        try {
            var preview = _sut.PreviewAsync(lifetime.Token);
            Assert.IsFalse(preview.IsCompleted);
            lifetime.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => preview.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreSame(idleTick, _capturedTick);
            _timer.Verify(item => item.Stop(), Times.Never);
            _timer.Verify(item => item.Start(), Times.Never);
            _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        }
        finally { UpdateLock.ReleaseAll(); }

        FireTick();
        SimulateWpLoaded();
        Assert.IsTrue(_sut.IsRunning);
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Once);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Playback_SetupFailure_RestoresIdleWaitForAutomaticStartupAndPreview(bool isPreview) {
        await _sut.StartAsync();
        _timer.Invocations.Clear();
        _msgWindow.Invocations.Clear();
        var failure = new InvalidOperationException("Input baseline unavailable");
        _msgWindow.SetupSequence(item => item.ResetActivityBaseline()).Throws(failure).Pass();

        if (isPreview)
            Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _sut.PreviewAsync()));
        else FireTick();

        _timer.Verify(item => item.Stop(), Times.Once);
        _timer.Verify(item => item.Start(), Times.Once);
        _msgWindow.Verify(item => item.ResetActivityBaseline(), Times.Exactly(2));
        Assert.AreEqual(TimeSpan.FromMinutes(_settings.Object.Settings.WaitingTime), _timer.Object.Interval);
        Assert.AreEqual(1, _capturedTick?.GetInvocationList().Length);
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        Assert.IsFalse(_sut.IsRunning);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Preview_StartsImmediately_WithoutChangingSettings_AndNeverLocks(bool automatic) {
        _settings.Object.Settings.IsScreenSaverOn = automatic;
        _settings.Object.Settings.WaitingTime = 7;
        _settings.Object.Settings.IsRunningLock = true;
        if (automatic) await _sut.StartAsync();
        _sut.ChangeLockStatu(true);
        _timer.Invocations.Clear();

        var preview = _sut.PreviewAsync();
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Once);
        Assert.IsFalse(preview.IsCompleted);
        SimulateWpLoaded();
        Assert.IsTrue(await preview);
        ReportActivity();
        _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Once);
        _native.Verify(item => item.LockWorkStation(), Times.Never);
        SimulateProcessExited();

        Assert.IsFalse(_sut.IsRunning);
        Assert.AreEqual(automatic, _settings.Object.Settings.IsScreenSaverOn);
        Assert.IsTrue(_settings.Object.Settings.IsRunningLock);
        Assert.AreEqual(7, _settings.Object.Settings.WaitingTime);
        _timer.Verify(item => item.Start(), automatic ? Times.Once() : Times.Never());
        if (automatic) Assert.AreEqual(TimeSpan.FromMinutes(7), _timer.Object.Interval);
        _settings.Verify(item => item.Save<Models.Cores.Interfaces.ISettings>(), Times.Never);
    }

    [TestMethod]
    public async Task Preview_RepeatedRequests_DoNotReplaceStartingOrRunningSession() {
        var preview = _sut.PreviewAsync();
        Assert.IsFalse(await _sut.PreviewAsync());
        SimulateWpLoaded();
        Assert.IsTrue(await preview);
        Assert.IsFalse(await _sut.PreviewAsync());
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Once);
        _launcher.Verify(item => item.Kill(), Times.Never);
        _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Never);
    }

    [TestMethod]
    public async Task Preview_DoesNotReplaceAnAutomaticScreenSaver() {
        await _sut.StartAsync();
        FireTick();
        SimulateWpLoaded();
        Assert.IsFalse(await _sut.PreviewAsync());
        Assert.IsTrue(_sut.IsRunning);
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Once);
        _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Never);
    }

    [TestMethod]
    [DataRow("locked")]
    [DataRow("display-off")]
    [DataRow("disposed")]
    public async Task Preview_UnavailableEnvironmentOrDisposedController_DoesNotLaunch(string condition) {
        if (condition == "locked") _environment.OnSessionChanged(SessionSwitchReason.SessionLock);
        else if (condition == "display-off") _environment.OnDisplayStateChanged(Native.MonitorDisplayState.Off);
        else _sut.Dispose();
        Assert.IsFalse(await _sut.PreviewAsync());
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        _timer.Verify(item => item.Start(), Times.Never);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Preview_StartupFailure_CleansSessionAndRestoresOnlyEnabledAutomation(bool noContent) {
        await _sut.StartAsync();
        _timer.Invocations.Clear();
        if (noContent) _wpControl.Setup(item => item.GetPrimaryWpFilePathRType()).Returns((string.Empty, (RuntimeType?)null));
        else _launcher.Setup(item => item.Launch(It.IsAny<ProcessStartInfo>())).Throws(new InvalidOperationException("Launch failed"));
        Assert.IsFalse(await _sut.PreviewAsync());
        Assert.IsFalse(_sut.IsRunning);
        Assert.AreEqual(0, _time.ActiveTimers);
        _timer.Verify(item => item.Start(), Times.Once);
        _native.Verify(item => item.LockWorkStation(), Times.Never);
    }

    [TestMethod]
    public async Task Preview_StartupTimeout_ReleasesWaiterAndThenCleansProcess() {
        var preview = _sut.PreviewAsync();
        _time.Advance(TimeSpan.FromSeconds(50));
        Assert.IsFalse(await preview);
        _time.Advance(TimeSpan.FromSeconds(5));
        _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Once);
        _launcher.Verify(item => item.Kill(), Times.Once);
        Assert.AreEqual(0, _time.ActiveTimers);
        Assert.IsFalse(_sut.IsRunning);
    }

    [TestMethod]
    public async Task Preview_InputDuringStartup_CancelsWithoutLockingOrEnablingAutomation() {
        _settings.Object.Settings.IsScreenSaverOn = false;
        _sut.ChangeLockStatu(true);
        var preview = _sut.PreviewAsync();
        ReportActivity();
        Assert.IsFalse(await preview);
        SimulateWpLoaded();
        Assert.IsFalse(_sut.IsRunning);
        SimulateProcessExited();
        _native.Verify(item => item.LockWorkStation(), Times.Never);
        _timer.Verify(item => item.Start(), Times.Never);
    }

    [TestMethod]
    public async Task Preview_CallerCancellation_StopsItsSessionAndReleasesWaiter() {
        using var lifetime = new CancellationTokenSource();
        var preview = _sut.PreviewAsync(lifetime.Token);
        lifetime.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => preview);
        _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Once);
        SimulateProcessExited();
        Assert.AreEqual(0, _time.ActiveTimers);
        _native.Verify(item => item.LockWorkStation(), Times.Never);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Preview_StopOrDisposeDuringStartup_CompletesPendingRequestAndDoesNotRestart(bool dispose) {
        await _sut.StartAsync();
        var preview = _sut.PreviewAsync();
        _timer.Invocations.Clear();
        if (dispose) _sut.Dispose();
        else _sut.Stop();
        Assert.IsFalse(await preview);
        SimulateWpLoaded();
        SimulateProcessExited();
        _timer.Verify(item => item.Start(), Times.Never);
        Assert.AreEqual(0, _time.ActiveTimers);
    }

    [TestMethod]
    public async Task Preview_UserRequestBypassesAutomaticForegroundRestrictions() {
        var busy = Native.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE;
        _native.Setup(item => item.SHQueryUserNotificationState(out busy)).Returns(0);
        _sut.AddToWhiteList("explorer");
        var preview = _sut.PreviewAsync();
        SimulateWpLoaded();
        Assert.IsTrue(await preview);
        _native.Verify(item => item.GetForegroundWindow(), Times.Never);
    }
}
