using System.Collections.ObjectModel;
using System.Reflection;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Cores.PlaybackControl;
using Monitor = VirtualPaper.Models.Cores.Monitor;

namespace VirtualPaper.Core.Test.T_Playback;

public partial class WallpaperPlaybackPolicyTests {
    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" \t ")]
    public void StateGeneration_InvalidMonitorId_DoesNotProduceGlobalOrTargetedUpdates(string? deviceId) {
        var monitor = new Monitor { DeviceId = deviceId! };
        var previous = new WallpaperPlaybackState("unrelated", IsMuted: true);
        List<WallpaperPlaybackState> states = [previous];

        foreach (var rule in Enum.GetValues<AppWpRunRulesEnum>()) {
            typeof(WallpaperPlaybackPolicy).GetMethod("AddWallpaperState", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, [states, rule, monitor, false]);
        }
        foreach (var rule in Enum.GetValues<AppParallaxRulesEnum>()) {
            typeof(WallpaperPlaybackPolicy).GetMethod("AddParallaxState", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, [states, rule, monitor]);
        }

        CollectionAssert.AreEqual(new[] { previous }, states);
    }

    [TestMethod]
    [DataRow(AppWpRunRulesEnum.KeepRun, false, false)]
    [DataRow(AppWpRunRulesEnum.Silence, false, true)]
    [DataRow(AppWpRunRulesEnum.Pause, true, true)]
    public void StateGeneration_NullMonitor_PreservesGlobalUpdates(AppWpRunRulesEnum rule, bool paused, bool muted) {
        List<WallpaperPlaybackState> states = [];
        typeof(WallpaperPlaybackPolicy).GetMethod("AddWallpaperState", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [states, rule, null, false]);
        foreach (var parallax in new[] { AppParallaxRulesEnum.Pause, AppParallaxRulesEnum.KeepRun }) {
            typeof(WallpaperPlaybackPolicy).GetMethod("AddParallaxState", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, [states, parallax, null]);
        }

        CollectionAssert.AreEqual(new[] {
            new WallpaperPlaybackState(null, IsPaused: paused, IsMuted: muted),
            new WallpaperPlaybackState(null, IsParallaxPaused: true),
            new WallpaperPlaybackState(null, IsParallaxPaused: false)
        }, states);
    }

    [TestMethod]
    [DataRow(AppWpRunRulesEnum.KeepRun, false, false)]
    [DataRow(AppWpRunRulesEnum.KeepRun, true, false)]
    [DataRow(AppWpRunRulesEnum.Silence, false, false)]
    [DataRow(AppWpRunRulesEnum.Silence, true, false)]
    [DataRow(AppWpRunRulesEnum.Pause, false, false)]
    [DataRow(AppWpRunRulesEnum.Pause, true, false)]
    [DataRow(AppWpRunRulesEnum.KeepRun, false, true)]
    [DataRow(AppWpRunRulesEnum.KeepRun, true, true)]
    [DataRow(AppWpRunRulesEnum.Silence, false, true)]
    [DataRow(AppWpRunRulesEnum.Silence, true, true)]
    [DataRow(AppWpRunRulesEnum.Pause, false, true)]
    [DataRow(AppWpRunRulesEnum.Pause, true, true)]
    public void ForegroundRule_CombinesAudioAndTransport_WithoutResumingPause(AppWpRunRulesEnum rule, bool fullscreen, bool forceMute) {
        _settings.SetupGet(settings => settings.AppFocus).Returns(rule);
        _settings.SetupGet(settings => settings.AppFullscreen).Returns(rule);
        _settings.SetupGet(settings => settings.IsAudioOnlyOnDesktop).Returns(forceMute);

        var states = Foreground(CreatePolicy(), desktop: false, fullscreen, spanned: false, focused: null);

        CollectionAssert.AreEqual(new[] {
            new WallpaperPlaybackState(null, IsPaused: rule == AppWpRunRulesEnum.Pause,
                IsMuted: forceMute || rule != AppWpRunRulesEnum.KeepRun),
            new WallpaperPlaybackState(null, IsParallaxPaused: true)
        }, states);
    }

    [TestMethod]
    public void Foreground_PerMonitor_ResumesOtherScreensMuted_AndPausesOnlyFocusedScreen() {
        var focused = new Monitor { DeviceId = "focused" };
        var other = new Monitor { DeviceId = "other" };
        _monitors.SetupGet(manager => manager.Monitors).Returns(new ObservableCollection<Monitor> { focused, other });
        _settings.SetupGet(settings => settings.WallpaperArrangement).Returns(WallpaperArrangement.Per);
        _settings.SetupGet(settings => settings.AppFullscreen).Returns(AppWpRunRulesEnum.Pause);
        _settings.SetupGet(settings => settings.IsAudioOnlyOnDesktop).Returns(true);

        var states = Foreground(CreatePolicy(), desktop: false, fullscreen: true, spanned: false, focused);

        CollectionAssert.AreEqual(new[] {
            new WallpaperPlaybackState("other", IsPaused: false, IsMuted: true),
            new WallpaperPlaybackState("focused", IsPaused: true, IsMuted: true),
            new WallpaperPlaybackState(null, IsParallaxPaused: true)
        }, states);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Foreground_Expand_UsesOneGlobalTarget(bool spanned) {
        _settings.SetupGet(settings => settings.WallpaperArrangement).Returns(WallpaperArrangement.Expand);
        _settings.SetupGet(settings => settings.AppFocus).Returns(AppWpRunRulesEnum.KeepRun);
        _settings.SetupGet(settings => settings.IsAudioOnlyOnDesktop).Returns(true);

        var states = Foreground(CreatePolicy(), desktop: false, fullscreen: false, spanned, new Monitor { DeviceId = "primary" });

        CollectionAssert.AreEqual(new[] {
            new WallpaperPlaybackState(null, IsPaused: spanned, IsMuted: true),
            new WallpaperPlaybackState(null, IsParallaxPaused: true)
        }, states);
    }

    [TestMethod]
    public void Foreground_Desktop_ResumesPlaybackAudioAndParallax() {
        _settings.SetupGet(settings => settings.IsAudioOnlyOnDesktop).Returns(true);

        var states = Foreground(CreatePolicy(), desktop: true, fullscreen: false, spanned: false, focused: null);

        CollectionAssert.AreEqual(new[] {
            new WallpaperPlaybackState(null, IsPaused: false, IsMuted: false),
            new WallpaperPlaybackState(null, IsParallaxPaused: false)
        }, states);
    }

    private static List<WallpaperPlaybackState> Foreground(WallpaperPlaybackPolicy policy, bool desktop, bool fullscreen, bool spanned, Monitor? focused) {
        var type = typeof(WallpaperPlaybackPolicy).GetNestedType("ForegroundState", BindingFlags.NonPublic)!;
        var foreground = Activator.CreateInstance(type, desktop, fullscreen, spanned, focused);
        List<WallpaperPlaybackState> states = [];
        typeof(WallpaperPlaybackPolicy).GetMethod("AddForegroundStates", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(policy, [states, foreground]);
        return states;
    }
}
