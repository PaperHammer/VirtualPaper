using System.Reflection;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils.Hardware;
using VirtualPaper.Cores;
using VirtualPaper.Cores.PlaybackControl;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Utils.Interfcaes;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_PlaybackTests {
    [TestMethod]
    [DataRow(WallpaperArrangement.Per, "manual")]
    [DataRow(WallpaperArrangement.Per, "lock")]
    [DataRow(WallpaperArrangement.Per, "screen-saver")]
    [DataRow(WallpaperArrangement.Duplicate, "manual")]
    [DataRow(WallpaperArrangement.Duplicate, "lock")]
    [DataRow(WallpaperArrangement.Duplicate, "screen-saver")]
    [DataRow(WallpaperArrangement.Expand, "manual")]
    [DataRow(WallpaperArrangement.Expand, "lock")]
    [DataRow(WallpaperArrangement.Expand, "screen-saver")]
    public void PolicyPipeline_GlobalPause_IsNotOverriddenByForegroundResume(WallpaperArrangement arrangement, string reason) {
        var settings = Mock.Get(_userSettings.Object.Settings);
        settings.SetupGet(value => value.WallpaperArrangement).Returns(arrangement);
        settings.SetupGet(value => value.AppFocus).Returns(AppWpRunRulesEnum.KeepRun);
        settings.SetupGet(value => value.AppFullscreen).Returns(AppWpRunRulesEnum.KeepRun);
        if (arrangement == WallpaperArrangement.Expand) KeepSharedPlayer();
        using var policy = CreatePolicy();
        policy.WallpaperPlaybackStatus = reason == "manual" ? PlaybackStatus.Paused : PlaybackStatus.Silence;
        policy.SimulateLockScreen(reason == "lock");

        _control.ApplyPlaybackStates(policy.Evaluate(reason == "screen-saver"));

        AssertAppliedState(_first, paused: true, muted: true, parallaxPaused: null);
        if (arrangement == WallpaperArrangement.Expand) _second.VerifyNoOtherCalls();
        else AssertAppliedState(_second, paused: true, muted: true, parallaxPaused: null);
        _userSettings.VerifyGet(service => service.AppRules, Times.Never);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void PolicyPipeline_AudioAndParallaxUpdates_PreserveGlobalPause(bool targeted) {
        using var policy = CreatePolicy();
        policy.WallpaperPlaybackStatus = PlaybackStatus.Paused;
        var states = policy.Evaluate(false).ToList();
        string? target = targeted ? "first" : null;
        states.Add(new(target, IsMuted: true));
        states.Add(new(target, IsParallaxPaused: false));

        _control.ApplyPlaybackStates(states);

        AssertAppliedState(_first, paused: true, muted: true, parallaxPaused: false);
        AssertAppliedState(_second, paused: true, muted: true, parallaxPaused: targeted ? null : false);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per, true)]
    [DataRow(WallpaperArrangement.Per, false)]
    [DataRow(WallpaperArrangement.Duplicate, true)]
    [DataRow(WallpaperArrangement.Duplicate, false)]
    public void PolicyPipeline_ForegroundPauseAndDesktopOnlyAudio_DoNotResumeTheTarget(WallpaperArrangement arrangement, bool fullscreen) {
        var settings = Mock.Get(_userSettings.Object.Settings);
        settings.SetupGet(value => value.WallpaperArrangement).Returns(arrangement);
        settings.SetupGet(value => value.IsAudioOnlyOnDesktop).Returns(true);
        settings.SetupGet(value => value.AppFullscreen).Returns(fullscreen ? AppWpRunRulesEnum.Pause : AppWpRunRulesEnum.KeepRun);
        settings.SetupGet(value => value.AppFocus).Returns(fullscreen ? AppWpRunRulesEnum.KeepRun : AppWpRunRulesEnum.Pause);
        using var policy = CreatePolicy();

        var states = ForegroundStates(policy, desktop: false, fullscreen, spanned: false);
        _control.ApplyPlaybackStates(states);

        AssertAppliedState(_first, paused: true, muted: true, parallaxPaused: true);
        AssertAppliedState(_second, paused: false, muted: true, parallaxPaused: true);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    public void PolicyPipeline_Desktop_PreservesCurrentGlobalAudioRestore(WallpaperArrangement arrangement) {
        var settings = Mock.Get(_userSettings.Object.Settings);
        settings.SetupGet(value => value.WallpaperArrangement).Returns(arrangement);
        settings.SetupGet(value => value.IsAudioOnlyOnDesktop).Returns(true);
        using var policy = CreatePolicy();

        var states = ForegroundStates(policy, desktop: true, fullscreen: false, spanned: false);
        Assert.IsTrue(states.Any(state => state.MonitorDeviceId == "second" && state.IsMuted == true));
        _control.ApplyPlaybackStates(states);

        // 记录现有行为：回到桌面时全局恢复声音，是否仅目标屏有声属于独立的策略决定
        AssertAppliedState(_first, paused: false, muted: false, parallaxPaused: false);
        AssertAppliedState(_second, paused: false, muted: false, parallaxPaused: false);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PolicyPipeline_Expand_ControlsTheSharedPlayer(bool spanned) {
        var settings = Mock.Get(_userSettings.Object.Settings);
        settings.SetupGet(value => value.WallpaperArrangement).Returns(WallpaperArrangement.Expand);
        settings.SetupGet(value => value.IsAudioOnlyOnDesktop).Returns(true);
        settings.SetupGet(value => value.AppFocus).Returns(AppWpRunRulesEnum.KeepRun);
        KeepSharedPlayer();
        using var policy = CreatePolicy();

        var states = ForegroundStates(policy, desktop: false, fullscreen: false, spanned);
        _control.ApplyPlaybackStates(states);

        AssertAppliedState(_first, paused: spanned, muted: true, parallaxPaused: true);
        _second.VerifyNoOtherCalls();
    }

    private void KeepSharedPlayer() {
        Assert.AreEqual(1, _players.RemoveAll(player => ReferenceEquals(player, _second.Object)));
        PublishPlayers();
        Assert.AreSame(_first.Object, _players.Single());
    }

    private WallpaperPlaybackPolicy CreatePolicy() {
        var settings = Mock.Get(_userSettings.Object.Settings);
        settings.SetupGet(value => value.RemoteDesktop).Returns(AppWpRunRulesEnum.KeepRun);
        settings.SetupGet(value => value.BatteryPoweredn).Returns(AppWpRunRulesEnum.KeepRun);
        settings.SetupGet(value => value.PowerSaving).Returns(AppWpRunRulesEnum.KeepRun);
        settings.SetupGet(value => value.StatuMechanism).Returns(StatuMechanismEnum.Per);
        _userSettings.SetupGet(service => service.AppRules).Returns([]);
        var power = new Mock<IPowerService>();
        power.Setup(service => service.GetACPowerStatus()).Returns(PowerUtil.ACLineStatus.Online);
        power.Setup(service => service.GetBatterySaverStatus()).Returns(PowerUtil.SystemStatusFlag.Off);
        var policy = new WallpaperPlaybackPolicy(_userSettings.Object, _monitors.Object, power.Object);
        policy.SimulateLockScreen(false);
        return policy;
    }

    private List<WallpaperPlaybackState> ForegroundStates(WallpaperPlaybackPolicy policy, bool desktop, bool fullscreen, bool spanned) {
        // 固定前台输入，执行真实策略计算，不切换系统前台窗口
        var type = typeof(WallpaperPlaybackPolicy).GetNestedType("ForegroundState", BindingFlags.NonPublic)!;
        var foreground = Activator.CreateInstance(type, desktop, fullscreen, spanned, _monitors.Object.Monitors[0]);
        List<WallpaperPlaybackState> states = [];
        typeof(WallpaperPlaybackPolicy).GetMethod("AddForegroundStates", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(policy, [states, foreground]);
        return states;
    }

    private static void AssertAppliedState(Mock<IWpPlayer> player, bool paused, bool muted, bool? parallaxPaused) {
        player.Verify(value => value.SetMute(muted), Times.Once);
        player.Verify(value => value.SetMute(!muted), Times.Never);
        player.Verify(value => value.Pause(), paused ? Times.Once : Times.Never);
        player.Verify(value => value.Play(), paused ? Times.Never : Times.Once);
        player.Verify(value => value.PauseParallax(), parallaxPaused == true ? Times.Once : Times.Never);
        player.Verify(value => value.ResumeParallax(), parallaxPaused == false ? Times.Once : Times.Never);
    }
}
