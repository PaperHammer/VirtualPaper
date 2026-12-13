using System.Diagnostics;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Cores.ScreenSaver;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores;

namespace VirtualPaper.Core.Test.T_ScrSreen;

public partial class ScrControlTests {
    [TestMethod]
    [DataRow("query-failure")]
    [DataRow("query-exception")]
    [DataRow("unknown-state")]
    [DataRow("app-state")]
    [DataRow("no-window")]
    [DataRow("thread-failure")]
    [DataRow("invalid-pid")]
    [DataRow("empty-name")]
    [DataRow("process-exited")]
    public async Task AutomaticDetectionFailure_SkipsCycle_AndCanRetryAfterRecovery(string reason) {
        BlockAutomaticStart(reason);
        await _sut.StartAsync();
        FireTick();

        Assert.IsFalse(_sut.IsRunning);
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        _wpControl.Verify(item => item.GetPrimaryWpFilePathRType(), Times.Never);
        _timer.Verify(item => item.Start(), Times.Exactly(2));
        Assert.AreEqual(TimeSpan.FromMinutes(_settings.Object.Settings.WaitingTime), _timer.Object.Interval);
        Assert.IsTrue(_settings.Object.Settings.IsScreenSaverOn);

        SetAutomaticNotificationState(Native.QUERY_USER_NOTIFICATION_STATE.QUNS_ACCEPTS_NOTIFICATIONS);
        _native.Setup(item => item.GetForegroundWindow()).Returns(new nint(1));
        SetAutomaticForegroundProcess(123);
        _native.Setup(item => item.GetProcessNameById(It.IsAny<int>())).Returns("explorer");
        FireTick();
        SimulateWpLoaded();
        Assert.IsTrue(_sut.IsRunning);
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Once);
    }

    [TestMethod]
    [DataRow("fullscreen", true)]
    [DataRow("whitelist", true)]
    [DataRow("query-failure", true)]
    [DataRow("disabled", true)]
    [DataRow("fullscreen", false)]
    [DataRow("whitelist", false)]
    [DataRow("query-failure", false)]
    public async Task AutomaticConditionsChangeDuringPreparation_ReleasesModeWithoutLaunching(string reason, bool duringModeCreation) {
        _sut.Dispose();
        var creation = new TaskCompletionSource<IWallpaperPlayMode>(TaskCreationOptions.RunContinuationsAsynchronously);
        var selection = new TaskCompletionSource<WallpaperPlayRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mode = new Mock<IWallpaperPlayMode>();
        mode.Setup(item => item.GetWallpaperAsync(It.IsAny<CancellationToken>())).Returns(selection.Task);
        mode.Setup(item => item.Dispose()).Callback(() => released.TrySetResult());
        var factory = new Mock<IWallpaperPlayModeFactory>();
        factory.Setup(item => item.CreateAsync(It.IsAny<WallpaperModeRequest>(), It.IsAny<CancellationToken>())).Returns(creation.Task);
        _launcher.Setup(item => item.Launch(It.IsAny<ProcessStartInfo>())).Callback(() => launched.TrySetResult());
        var request = new WallpaperPlayRequest(new WpPlayerData { FilePath = @"C:\wp\valid.jpg", RType = RuntimeType.RImage });
        if (duringModeCreation) selection.SetResult(request);
        else creation.SetResult(mode.Object);
        _sut = BuildSut(factory.Object);
        await _sut.StartAsync();
        FireTick();
        factory.Verify(item => item.CreateAsync(It.IsAny<WallpaperModeRequest>(), It.IsAny<CancellationToken>()), Times.Once);

        BlockAutomaticStart(reason);
        if (duringModeCreation) creation.SetResult(mode.Object);
        else selection.SetResult(request);
        // 错误实现会启动进程，正确实现会释放模式；两条路径都主动发信号，不靠延时判断
        var outcome = await Task.WhenAny(released.Task, launched.Task).WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken);
        Assert.AreSame(released.Task, outcome, "Automatic conditions must be checked again before launching the screen saver.");
        Assert.IsFalse(_sut.IsRunning);
        mode.Verify(item => item.Dispose(), Times.Once);
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        _timer.Verify(item => item.Start(), reason == "disabled" ? Times.Once() : Times.Exactly(2));
        _native.Verify(item => item.LockWorkStation(), Times.Never);
    }

    [TestMethod]
    [DataRow(Native.QUERY_USER_NOTIFICATION_STATE.QUNS_ACCEPTS_NOTIFICATIONS)]
    [DataRow(Native.QUERY_USER_NOTIFICATION_STATE.QUNS_QUIET_TIME)]
    public async Task AutomaticKnownIdleState_AllowsLaunch(Native.QUERY_USER_NOTIFICATION_STATE state) {
        SetAutomaticNotificationState(state);
        await _sut.StartAsync();
        FireTick();
        SimulateWpLoaded();
        Assert.IsTrue(_sut.IsRunning);
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Once);
    }

    [TestMethod]
    [DataRow("query-failure")]
    [DataRow("query-exception")]
    [DataRow("process-exited")]
    public async Task Preview_DoesNotUseAutomaticDetectionFailures(string reason) {
        BlockAutomaticStart(reason);
        var preview = _sut.PreviewAsync();
        SimulateWpLoaded();
        Assert.IsTrue(await preview.WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken));
        _native.Verify(item => item.SHQueryUserNotificationState(out It.Ref<Native.QUERY_USER_NOTIFICATION_STATE>.IsAny), Times.Never);
        _native.Verify(item => item.GetForegroundWindow(), Times.Never);
    }

    [TestMethod]
    public async Task Preview_AvailabilityChangedDuringPreparation_StopsEvenBeforeTheNotificationArrives() {
        _sut.Dispose();
        bool available = true;
        var environment = new Mock<IScreenSaverEnvironment>();
        environment.SetupGet(item => item.IsAvailable).Returns(() => available);
        var creation = new TaskCompletionSource<IWallpaperPlayMode>(TaskCreationOptions.RunContinuationsAsynchronously);
        var mode = new Mock<IWallpaperPlayMode>();
        mode.Setup(item => item.GetWallpaperAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new WallpaperPlayRequest(
            new WpPlayerData { FilePath = @"C:\wp\valid.jpg", RType = RuntimeType.RImage }));
        var factory = new Mock<IWallpaperPlayModeFactory>();
        factory.Setup(item => item.CreateAsync(It.IsAny<WallpaperModeRequest>(), It.IsAny<CancellationToken>())).Returns(creation.Task);
        _sut = BuildSut(factory.Object, environment.Object);
        var preview = _sut.PreviewAsync();
        available = false;
        creation.SetResult(mode.Object);

        Assert.IsFalse(await preview.WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken));
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        _native.Verify(item => item.SHQueryUserNotificationState(out It.Ref<Native.QUERY_USER_NOTIFICATION_STATE>.IsAny), Times.Never);
    }

    private void BlockAutomaticStart(string reason) {
        switch (reason) {
            case "query-failure": SetAutomaticNotificationState(Native.QUERY_USER_NOTIFICATION_STATE.QUNS_ACCEPTS_NOTIFICATIONS, unchecked((int)0x80004005)); break;
            case "query-exception": _native.Setup(item => item.SHQueryUserNotificationState(out It.Ref<Native.QUERY_USER_NOTIFICATION_STATE>.IsAny)).Throws(new InvalidOperationException("Query failed.")); break;
            case "unknown-state": SetAutomaticNotificationState(0); break;
            case "app-state": SetAutomaticNotificationState((Native.QUERY_USER_NOTIFICATION_STATE)7); break;
            case "no-window": _native.Setup(item => item.GetForegroundWindow()).Returns(0); break;
            case "thread-failure": SetAutomaticForegroundProcess(123, 0); break;
            case "invalid-pid": SetAutomaticForegroundProcess(0); break;
            case "empty-name": _native.Setup(item => item.GetProcessNameById(It.IsAny<int>())).Returns(string.Empty); break;
            case "process-exited": _native.Setup(item => item.GetProcessNameById(It.IsAny<int>())).Throws(new ArgumentException("Process exited.")); break;
            case "fullscreen": SetAutomaticNotificationState(Native.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN); break;
            case "whitelist": _sut.AddToWhiteList("explorer"); break;
            case "disabled": _settings.Object.Settings.IsScreenSaverOn = false; break;
            default: throw new ArgumentOutOfRangeException(nameof(reason));
        }
    }

    private void SetAutomaticNotificationState(Native.QUERY_USER_NOTIFICATION_STATE state, int result = 0) =>
        _native.Setup(item => item.SHQueryUserNotificationState(out state)).Returns(result);

    private void SetAutomaticForegroundProcess(int processId, uint threadId = 1) =>
        _native.Setup(item => item.GetWindowThreadProcessId(It.IsAny<nint>(), out processId)).Returns(threadId);
}
