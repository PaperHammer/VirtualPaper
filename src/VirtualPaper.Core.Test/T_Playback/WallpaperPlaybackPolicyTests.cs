using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils.Hardware;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Cores.PlaybackControl;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services.Interfaces;
using VirtualPaper.Utils.Interfcaes;

namespace VirtualPaper.Core.Test.T_Playback;

[TestClass]
public partial class WallpaperPlaybackPolicyTests {
    private Mock<ISettings> _settings = null!;
    private Mock<IUserSettingsService> _userSettings = null!;
    private Mock<IMonitorManager> _monitors = null!;
    private Mock<IPowerService> _power = null!;
    private readonly List<WallpaperPlaybackPolicy> _instances = [];

    [TestInitialize]
    public void Initialize() {
        _settings = new Mock<ISettings>();
        _settings.SetupGet(settings => settings.RemoteDesktop).Returns(AppWpRunRulesEnum.KeepRun);
        _settings.SetupGet(settings => settings.BatteryPoweredn).Returns(AppWpRunRulesEnum.KeepRun);
        _settings.SetupGet(settings => settings.PowerSaving).Returns(AppWpRunRulesEnum.KeepRun);
        _userSettings = new Mock<IUserSettingsService>();
        _userSettings.SetupGet(service => service.Settings).Returns(_settings.Object);
        _userSettings.SetupGet(service => service.AppRules).Returns([]);
        _monitors = new Mock<IMonitorManager>();
        _power = new Mock<IPowerService>();
        _power.Setup(service => service.GetACPowerStatus()).Returns(PowerUtil.ACLineStatus.Online);
        _power.Setup(service => service.GetBatterySaverStatus()).Returns(PowerUtil.SystemStatusFlag.Off);
    }

    [TestCleanup]
    public void Cleanup() {
        foreach (var policy in _instances) policy.Dispose();
    }

    private WallpaperPlaybackPolicy CreatePolicy() {
        var policy = new WallpaperPlaybackPolicy(_userSettings.Object, _monitors.Object, _power.Object);
        policy.SimulateLockScreen(false);
        _instances.Add(policy);
        return policy;
    }

    [TestMethod]
    public void WallpaperPlaybackStatus_NotifiesEveryAssignment_WithoutEvaluatingRules() {
        var policy = CreatePolicy();
        List<PlaybackStatus> statuses = [];
        policy.PlaybackStatusChanged += (_, status) => statuses.Add(status);

        policy.WallpaperPlaybackStatus = PlaybackStatus.Paused;
        policy.WallpaperPlaybackStatus = PlaybackStatus.Paused;
        policy.WallpaperPlaybackStatus = PlaybackStatus.Silence;

        CollectionAssert.AreEqual(new[] { PlaybackStatus.Paused, PlaybackStatus.Paused, PlaybackStatus.Silence }, statuses);
        _power.Verify(service => service.GetACPowerStatus(), Times.Never);
    }

    [TestMethod]
    [DataRow(PlaybackStatus.Paused, true)]
    [DataRow(PlaybackStatus.Silence, false)]
    public void Evaluate_ManualStatus_ReturnsGlobalTransportState(PlaybackStatus status, bool paused) {
        var policy = CreatePolicy();
        policy.WallpaperPlaybackStatus = status;

        AssertSingleState(policy.Evaluate(false), paused, muted: true);
        _power.Verify(service => service.GetACPowerStatus(), Times.Never);
    }

    [TestMethod]
    public void Evaluate_ScreenSaver_TakesPriorityOverManualSilence() {
        var policy = CreatePolicy();
        policy.WallpaperPlaybackStatus = PlaybackStatus.Silence;

        AssertSingleState(policy.Evaluate(true), paused: true, muted: true);
    }

    [TestMethod]
    public void Evaluate_LockScreen_TakesPriorityOverManualSilence() {
        var policy = CreatePolicy();
        policy.WallpaperPlaybackStatus = PlaybackStatus.Silence;
        policy.SimulateLockScreen(true);

        AssertSingleState(policy.Evaluate(false), paused: true, muted: true);
    }

    [TestMethod]
    [DataRow(AppWpRunRulesEnum.Pause, true)]
    [DataRow(AppWpRunRulesEnum.Silence, false)]
    public void Evaluate_RemoteSession_UsesConfiguredRule(AppWpRunRulesEnum rule, bool paused) {
        _settings.SetupGet(settings => settings.RemoteDesktop).Returns(rule);
        var policy = CreatePolicy();
        policy.SimulateRemoteSession(true);

        AssertSingleState(policy.Evaluate(false), paused, muted: true);
    }

    [TestMethod]
    public void Evaluate_RemotePause_OnlyAppliesDuringRemoteSession() {
        _settings.SetupGet(settings => settings.RemoteDesktop).Returns(AppWpRunRulesEnum.Pause);
        var policy = CreatePolicy();
        policy.WallpaperPlaybackStatus = PlaybackStatus.Silence;
        policy.SimulateRemoteSession(true);
        AssertSingleState(policy.Evaluate(false), paused: true, muted: true);

        policy.SimulateRemoteSession(false);
        AssertSingleState(policy.Evaluate(false), paused: false, muted: true);
    }

    [TestMethod]
    [DataRow(AppWpRunRulesEnum.Pause, true)]
    [DataRow(AppWpRunRulesEnum.Silence, false)]
    public void Evaluate_BatteryOffline_UsesConfiguredRule(AppWpRunRulesEnum rule, bool paused) {
        _power.Setup(service => service.GetACPowerStatus()).Returns(PowerUtil.ACLineStatus.Offline);
        _settings.SetupGet(settings => settings.BatteryPoweredn).Returns(rule);

        AssertSingleState(CreatePolicy().Evaluate(false), paused, muted: true);
    }

    [TestMethod]
    [DataRow(AppWpRunRulesEnum.Pause, true)]
    [DataRow(AppWpRunRulesEnum.Silence, false)]
    public void Evaluate_PowerSaver_UsesConfiguredRule(AppWpRunRulesEnum rule, bool paused) {
        _power.Setup(service => service.GetBatterySaverStatus()).Returns(PowerUtil.SystemStatusFlag.On);
        _settings.SetupGet(settings => settings.PowerSaving).Returns(rule);
        // Battery rules must not apply while connected to AC power.
        _settings.SetupGet(settings => settings.BatteryPoweredn).Returns(AppWpRunRulesEnum.Pause);

        AssertSingleState(CreatePolicy().Evaluate(false), paused, muted: true);
    }

    [TestMethod]
    public void Evaluate_PreservesBatteryRulePriority_AndPreviousResultSnapshot() {
        _settings.SetupGet(settings => settings.BatteryPoweredn).Returns(AppWpRunRulesEnum.Silence);
        _settings.SetupGet(settings => settings.PowerSaving).Returns(AppWpRunRulesEnum.Pause);
        _power.Setup(service => service.GetBatterySaverStatus()).Returns(PowerUtil.SystemStatusFlag.On);
        _power.Setup(service => service.GetACPowerStatus()).Returns(PowerUtil.ACLineStatus.Offline);
        var policy = CreatePolicy();
        var first = policy.Evaluate(false);
        AssertSingleState(first, paused: false, muted: true);

        _power.Setup(service => service.GetACPowerStatus()).Returns(PowerUtil.ACLineStatus.Online);
        AssertSingleState(policy.Evaluate(false), paused: true, muted: true);
        AssertSingleState(first, paused: false, muted: true);
    }

    private static void AssertSingleState(IReadOnlyList<WallpaperPlaybackState> states, bool paused, bool muted) {
        Assert.HasCount(1, states);
        Assert.AreEqual(new WallpaperPlaybackState(null, IsPaused: paused, IsMuted: muted), states[0]);
    }
}
