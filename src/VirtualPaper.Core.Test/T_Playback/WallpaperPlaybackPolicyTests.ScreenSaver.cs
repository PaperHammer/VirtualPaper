using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils.Hardware;

namespace VirtualPaper.Core.Test.T_Playback;

public partial class WallpaperPlaybackPolicyTests {
    [TestMethod]
    [DataRow(PlaybackStatus.Paused)]
    [DataRow(PlaybackStatus.Silence)]
    public void ScreenSaverExit_PreservesTheManualStateThatExistedBeforeStarting(PlaybackStatus manual) {
        var policy = CreatePolicy();
        policy.WallpaperPlaybackStatus = manual;
        var before = policy.Evaluate(false).ToArray();
        AssertSingleState(policy.Evaluate(true), paused: true, muted: true);
        Assert.AreEqual(manual, policy.WallpaperPlaybackStatus);
        CollectionAssert.AreEqual(before, policy.Evaluate(false).ToArray());
    }

    [TestMethod]
    public void ScreenSaverExit_UsesTheLatestManualChoiceInsteadOfRestoringAnOldSnapshot() {
        var policy = CreatePolicy();
        policy.WallpaperPlaybackStatus = PlaybackStatus.Paused;
        AssertSingleState(policy.Evaluate(true), paused: true, muted: true);
        policy.WallpaperPlaybackStatus = PlaybackStatus.Silence;
        AssertSingleState(policy.Evaluate(true), paused: true, muted: true);
        AssertSingleState(policy.Evaluate(false), paused: false, muted: true);
        Assert.AreEqual(PlaybackStatus.Silence, policy.WallpaperPlaybackStatus);
    }

    [TestMethod]
    public void ScreenSaverExit_WhileLocked_DoesNotResumeTheDesktop() {
        var policy = CreatePolicy();
        policy.WallpaperPlaybackStatus = PlaybackStatus.Silence;
        AssertSingleState(policy.Evaluate(true), paused: true, muted: true);
        policy.SimulateLockScreen(true);
        AssertSingleState(policy.Evaluate(false), paused: true, muted: true);
        policy.SimulateLockScreen(false);
        AssertSingleState(policy.Evaluate(false), paused: false, muted: true);
    }

    [TestMethod]
    public void ScreenSaverExit_ReevaluatesTheCurrentPowerRules() {
        var policy = CreatePolicy();
        AssertSingleState(policy.Evaluate(true), paused: true, muted: true);
        _power.Setup(service => service.GetACPowerStatus()).Returns(PowerUtil.ACLineStatus.Offline);
        _settings.SetupGet(settings => settings.BatteryPoweredn).Returns(AppWpRunRulesEnum.Pause);
        AssertSingleState(policy.Evaluate(false), paused: true, muted: true);
        Assert.AreEqual(PlaybackStatus.Play, policy.WallpaperPlaybackStatus);
    }
}
