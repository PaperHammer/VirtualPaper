using System.Diagnostics;
using Microsoft.Win32;
using Moq;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Cores.ScreenSaver;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Views.WindowsMsg;

namespace VirtualPaper.Core.Test.T_ScrSreen;

public partial class ScrControlTests {
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void Constructor_EnvironmentNotificationSeesInitializedDependencies() {
        _sut.Dispose();
        _timer.Invocations.Clear();
        var environment = new Mock<IScreenSaverEnvironment>();
        environment.SetupGet(item => item.IsAvailable).Returns(false);
        environment.SetupAdd(item => item.AvailabilityChanged += It.IsAny<EventHandler>())
            .Callback<EventHandler>(handler => handler(environment.Object, EventArgs.Empty));

        _sut = BuildSut(environment: environment.Object);

        _timer.Verify(item => item.Stop(), Times.Once);
        _timer.Verify(item => item.Start(), Times.Never);
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
    }

    [TestMethod]
    public async Task Unavailable_StartAndStaleTickCannotLaunch_ResumeStartsFullIdleWait() {
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.Off);
        await _sut.StartAsync();
        _timer.Verify(item => item.Start(), Times.Never);
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        var staleTick = _capturedTick;
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.Off);
        staleTick?.Invoke(_timer.Object, EventArgs.Empty);
        _msgWindow.Raise(item => item.KeyboardClickRaw += null, new KeyboardClickRawArgs(32));
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        _timer.Verify(item => item.Start(), Times.Exactly(2));
        _timer.VerifySet(item => item.Interval = TimeSpan.FromMinutes(_settings.Object.Settings.WaitingTime), Times.Exactly(2));
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never,
            "Availability resumes the idle timer, not the screen saver itself.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Unavailable_ClosesCurrentSessionWithoutLocking_AndIgnoresLateReady(bool ready) {
        _settings.Object.Settings.IsRunningLock = true;
        await _sut.StartAsync();
        FireTick();
        if (ready) SimulateWpLoaded();

        _environment.OnSessionChanged(SessionSwitchReason.SessionLock);
        _environment.OnSessionChanged(SessionSwitchReason.RemoteDisconnect);
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.Off);
        _msgWindow.Raise(item => item.KeyboardClickRaw += null, new KeyboardClickRawArgs(32));
        SimulateWpLoaded();
        _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Once);
        _native.Verify(item => item.LockWorkStation(), Times.Never);
        Assert.AreEqual(ready, _sut.IsRunning);
        SimulateProcessExited();
        Assert.IsFalse(_sut.IsRunning);
        Assert.AreEqual(0, _time.ActiveTimers);
        _timer.Verify(item => item.Start(), Times.Once);
        Assert.IsTrue(_settings.Object.Settings.IsScreenSaverOn);

        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        _environment.OnSessionChanged(SessionSwitchReason.SessionUnlock);
        _timer.Verify(item => item.Start(), Times.Once);
        _environment.OnSessionChanged(SessionSwitchReason.RemoteConnect);
        _environment.OnSessionChanged(SessionSwitchReason.RemoteConnect);
        _timer.Verify(item => item.Start(), Times.Exactly(2));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ResumeWhileClosing_WaitsForExitOrExistingTimeout_BeforeRestartingIdle(bool timeout) {
        await _sut.StartAsync();
        FireTick();
        SimulateWpLoaded();
        _environment.OnPowerStateChanged(Native.PowerBroadcastEvent.Suspend);
        _environment.OnPowerStateChanged(Native.PowerBroadcastEvent.ResumeAutomatic);
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        _timer.Verify(item => item.Start(), Times.Once);
        _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Once);

        if (timeout) _time.Advance(TimeSpan.FromSeconds(5));
        else SimulateProcessExited();
        Assert.IsFalse(_sut.IsRunning);
        Assert.AreEqual(0, _time.ActiveTimers);
        _launcher.Verify(item => item.Kill(), Times.Once);
        _timer.Verify(item => item.Start(), Times.Exactly(2));
    }

    [TestMethod]
    public async Task ClosePipeFailure_WhileUnavailable_CleansUpWithoutRestartingIdle() {
        await _sut.StartAsync();
        FireTick();
        SimulateWpLoaded();
        _launcher.Setup(item => item.WriteStdin(It.IsAny<string>())).Throws(new IOException("Pipe closed."));
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.Off);
        Assert.IsFalse(_sut.IsRunning);
        _launcher.Verify(item => item.Kill(), Times.Once);
        _timer.Verify(item => item.Start(), Times.Once);
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        _timer.Verify(item => item.Start(), Times.Exactly(2));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StopOrDisposeWhileUnavailable_ResumeCannotReenable(bool dispose) {
        await _sut.StartAsync();
        FireTick();
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.Off);
        if (dispose) _sut.Dispose();
        else { _sut.Stop(); SimulateProcessExited(); }
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        _msgWindow.Raise(item => item.KeyboardClickRaw += null, new KeyboardClickRawArgs(32));
        _timer.Verify(item => item.Start(), Times.Once);
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Once);
        _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Once);
    }

    [TestMethod]
    public async Task RapidDisplayChanges_ExitWhileUnavailable_DoesNotRestartUntilFinalResume() {
        await _sut.StartAsync();
        FireTick();
        SimulateWpLoaded();
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.Off);
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.Off);
        SimulateProcessExited();
        _timer.Verify(item => item.Start(), Times.Once);
        _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Once);
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        _timer.Verify(item => item.Start(), Times.Exactly(2));
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Once);
    }

    [TestMethod]
    public void Dispose_UnsubscribesEnvironmentExactlyOnce() {
        _sut.Dispose();
        var environment = new Mock<IScreenSaverEnvironment>();
        environment.SetupGet(item => item.IsAvailable).Returns(true);
        _sut = BuildSut(environment: environment.Object);
        _sut.Dispose();
        _sut.Dispose();
        environment.VerifyAdd(item => item.AvailabilityChanged += It.IsAny<EventHandler>(), Times.Once);
        environment.VerifyRemove(item => item.AvailabilityChanged -= It.IsAny<EventHandler>(), Times.Once);
    }

    [TestMethod]
    public async Task UnavailableDuringModeCreation_ReleasesLateModeWithoutLaunching() {
        _sut.Dispose();
        _settings.Object.Settings.ScreenSaverSource = new() { Source = VirtualPaper.Common.Runtime.ScreenSaver.ScreenSaverSource.Group, GroupId = "group" };
        var creation = new TaskCompletionSource<IWallpaperPlayMode>(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mode = new Mock<IWallpaperPlayMode>();
        mode.Setup(item => item.Dispose()).Callback(() => released.TrySetResult());
        var factory = new Mock<IWallpaperPlayModeFactory>();
        factory.Setup(item => item.CreateAsync(It.IsAny<VirtualPaper.Cores.WpControl.PlayModes.WallpaperModeRequest>(), It.IsAny<CancellationToken>()))
            .Returns(creation.Task);
        _sut = BuildSut(factory.Object);
        await _sut.StartAsync();
        FireTick();
        factory.Verify(item => item.CreateAsync(It.IsAny<VirtualPaper.Cores.WpControl.PlayModes.WallpaperModeRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.Off);
        creation.SetResult(mode.Object);
        await released.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.CancellationToken);
        mode.Verify(item => item.Stop(), Times.Once);
        mode.Verify(item => item.Dispose(), Times.Once);
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        _timer.Verify(item => item.Start(), Times.Exactly(2));
    }
}
