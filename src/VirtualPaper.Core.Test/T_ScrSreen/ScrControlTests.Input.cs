using System.Diagnostics;
using Moq;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Utils.Interfcaes;
using VirtualPaper.Views.WindowsMsg;

namespace VirtualPaper.Core.Test.T_ScrSreen;

public partial class ScrControlTests {
    private void TickNow() => _capturedTick?.Invoke(_timer.Object, EventArgs.Empty);

    [TestMethod]
    public async Task Idle_HighFrequencyActivity_DoesNotRestartTimerOrResetBaselinePerInput() {
        await _sut.StartAsync();
        for (int i = 0; i < 1000; i++) ReportActivity();

        Assert.AreEqual(1, _timer.Invocations.Count(item => item.Method.Name == nameof(IDispatcherTimer.Start)));
        _timer.Verify(item => item.Stop(), Times.Never);
        _msgWindow.Verify(item => item.ResetActivityBaseline(), Times.Once);
        _native.Verify(item => item.GetForegroundWindow(), Times.Never);
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
    }

    [TestMethod]
    public async Task Idle_InputBeforeDeadline_ReschedulesOnlyRemainingWait_AndLaunchesAtExactBoundary() {
        await _sut.StartAsync();
        _time.Advance(TimeSpan.FromSeconds(59));
        ReportActivity();
        _time.Advance(TimeSpan.FromSeconds(1));
        TickNow();

        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        Assert.AreEqual(TimeSpan.FromSeconds(59), _timer.Object.Interval);
        _time.Advance(TimeSpan.FromSeconds(59) - TimeSpan.FromMilliseconds(1));
        TickNow();
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        Assert.AreEqual(TimeSpan.FromMilliseconds(1), _timer.Object.Interval);
        _time.Advance(TimeSpan.FromMilliseconds(1));
        TickNow();
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Once);
    }

    [TestMethod]
    public async Task ActivityBaseline_IsResetForNewWaitAndStartup_NotForEachActivity() {
        await _sut.StartAsync();
        _msgWindow.Verify(item => item.ResetActivityBaseline(), Times.Once);
        ReportActivity();
        _msgWindow.Verify(item => item.ResetActivityBaseline(), Times.Once);
        FireTick();
        SimulateWpLoaded();
        _msgWindow.Verify(item => item.ResetActivityBaseline(), Times.Exactly(2));
        ReportActivity();
        _msgWindow.Verify(item => item.ResetActivityBaseline(), Times.Exactly(2));
        SimulateProcessExited();
        _msgWindow.Verify(item => item.ResetActivityBaseline(), Times.Exactly(3));
    }

    [TestMethod]
    public async Task RawInputWithoutUserActivity_DoesNotControlScreenSaver() {
        await _sut.StartAsync();
        FireTick();
        SimulateWpLoaded();
        _msgWindow.Raise(item => item.MouseMoveRaw += null, new MouseRawArgs(100, 200));
        _msgWindow.Raise(item => item.KeyboardClickRaw += null, new KeyboardClickRawArgs(32));
        _msgWindow.Raise(item => item.MouseDownRaw += null, new MouseClickRawArgs(0, 0, RawInputMouseBtn.Left));
        _msgWindow.Raise(item => item.MouseUpRaw += null, new MouseClickRawArgs(0, 0, RawInputMouseBtn.Left));
        _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Never);
        ReportActivity();
        _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Once);
    }

    [TestMethod]
    public void Dispose_RemovesTheSingleUserActivitySubscriptionExactlyOnce() {
        _sut.Dispose();
        _sut.Dispose();
        _msgWindow.VerifyAdd(item => item.UserActivity += It.IsAny<EventHandler>(), Times.Once);
        _msgWindow.VerifyRemove(item => item.UserActivity -= It.IsAny<EventHandler>(), Times.Once);
    }

    [TestMethod]
    public async Task ContinuousActivityAcrossTicks_RemainsIdle_WithoutAccumulatingSubscriptions() {
        await _sut.StartAsync();
        for (int i = 1; i <= 180; i++) {
            _time.Advance(TimeSpan.FromSeconds(1));
            ReportActivity();
            if (i % 60 == 0) TickNow();
        }
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        _timer.Verify(item => item.Start(), Times.Exactly(4));
        Assert.AreEqual(1, _capturedTick?.GetInvocationList().Length);
        FireTick();
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Once);
    }

    [TestMethod]
    public async Task EnvironmentResume_StartsFreshIdleWait_AndRequestsFreshInputBaseline() {
        await _sut.StartAsync();
        _time.Advance(TimeSpan.FromSeconds(50));
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.Off);
        _time.Advance(TimeSpan.FromHours(1));
        _environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        _msgWindow.Verify(item => item.ResetActivityBaseline(), Times.Exactly(2));
        _time.Advance(TimeSpan.FromSeconds(59));
        TickNow();
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        Assert.AreEqual(TimeSpan.FromSeconds(1), _timer.Object.Interval);
        _time.Advance(TimeSpan.FromSeconds(1));
        TickNow();
        _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Once);
        _msgWindow.Verify(item => item.ResetActivityBaseline(), Times.Exactly(3));
    }
}
