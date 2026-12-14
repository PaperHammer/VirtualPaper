using System.Reflection;
using Moq;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Cores.PlaybackControl;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services.Interfaces;
using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

[TestClass]
[DoNotParallelize]
public partial class WallpaperControl_PlaybackTests {
    private WallpaperControl _control = null!;
    private List<IWpPlayer> _players = null!;
    private Mock<IWpPlayer> _first = null!;
    private Mock<IWpPlayer> _second = null!;
    private Mock<IUserSettingsService> _userSettings = null!;
    private Mock<IMonitorManager> _monitors = null!;

    [TestInitialize]
    public void Initialize() {
        _userSettings = MockFactory.CreateUserSettings();
        _monitors = MockFactory.CreateMonitorManager(2);
        _monitors.Object.Monitors[0].DeviceId = "first";
        _monitors.Object.Monitors[1].DeviceId = "second";
        _control = new WallpaperControl(MockFactory.CreatePlayModeFactory(), _userSettings.Object,
            _monitors.Object, Mock.Of<IWallpaperFactory>(),
            MockFactory.CreateDesktopService(workerWValid: false).Object, Mock.Of<IJobService>());
        _players = (List<IWpPlayer>)typeof(WallpaperControl)
            .GetField("_wallpapers", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_control)!;
        _first = new Mock<IWpPlayer>();
        _second = new Mock<IWpPlayer>();
        _first.SetupGet(player => player.Monitor).Returns(_monitors.Object.Monitors[0]);
        _second.SetupGet(player => player.Monitor).Returns(_monitors.Object.Monitors[1]);
        _players.AddRange([_first.Object, _second.Object]);
        PublishPlayers();
    }

    [TestCleanup]
    public void Cleanup() {
        // These players were injected for state execution only, never started or registered with Jobs.
        _players.Clear();
        PublishPlayers();
        _control.Dispose();
    }

    [TestMethod]
    [DataRow(true, true, false)]
    [DataRow(true, true, true)]
    [DataRow(false, true, false)]
    [DataRow(false, true, true)]
    [DataRow(false, false, false)]
    [DataRow(false, false, true)]
    public void ApplyPlaybackStates_ChangesOnlyRequestedPlayers(bool paused, bool muted, bool targeted) {
        var detached = new Mock<IWpPlayer>();
        _players.Add(detached.Object);
        PublishPlayers();

        _control.ApplyPlaybackStates([new(targeted ? "first" : null, IsPaused: paused, IsMuted: muted)]);

        Mock<IWpPlayer>[] players = [_first, _second, detached];
        for (int i = 0; i < players.Length; i++) {
            bool affected = !targeted || i == 0;
            players[i].Verify(player => player.SetMute(muted), affected ? Times.Once : Times.Never);
            players[i].Verify(player => player.Pause(), affected && paused ? Times.Once : Times.Never);
            players[i].Verify(player => player.Play(), affected && !paused ? Times.Once : Times.Never);
            players[i].Verify(player => player.PauseParallax(), Times.Never);
            players[i].Verify(player => player.ResumeParallax(), Times.Never);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ApplyPlaybackStates_AfterPause_RestoresRequestedAudioBeforeResume(bool muted) {
        List<string> calls = [];
        _first.Setup(player => player.SetMute(It.IsAny<bool>())).Callback<bool>(value => calls.Add($"mute:{value}"));
        _first.Setup(player => player.Pause()).Callback(() => calls.Add("pause"));
        _first.Setup(player => player.Play()).Callback(() => calls.Add("play"));

        _control.ApplyPlaybackStates([new("first", IsPaused: true, IsMuted: true)]);
        _control.ApplyPlaybackStates([new("first", IsPaused: false, IsMuted: muted)]);

        CollectionAssert.AreEqual(new[] { "mute:True", "pause", $"mute:{muted}", "play" }, calls);
        _second.Verify(player => player.SetMute(It.IsAny<bool>()), Times.Never);
        _second.Verify(player => player.Play(), Times.Never);
        _second.Verify(player => player.Pause(), Times.Never);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ApplyPlaybackStates_GlobalAndTargetedUpdates_ApplyOnlyTheLastMatchingValues(bool targetedFirst) {
        var global = new WallpaperPlaybackState(null, IsPaused: false, IsMuted: false, IsParallaxPaused: false);
        var targeted = new WallpaperPlaybackState("first", IsPaused: true, IsMuted: true, IsParallaxPaused: true);
        List<string> calls = [];
        _first.Setup(player => player.SetMute(It.IsAny<bool>())).Callback<bool>(value => calls.Add($"mute:{value}"));
        _first.Setup(player => player.Play()).Callback(() => calls.Add("play"));
        _first.Setup(player => player.Pause()).Callback(() => calls.Add("pause"));
        _first.Setup(player => player.PauseParallax()).Callback(() => calls.Add("parallax:pause"));
        _first.Setup(player => player.ResumeParallax()).Callback(() => calls.Add("parallax:resume"));

        _control.ApplyPlaybackStates(targetedFirst ? [targeted, global] : [global, targeted]);

        CollectionAssert.AreEqual(targetedFirst
            ? new[] { "mute:False", "play", "parallax:resume" }
            : new[] { "mute:True", "pause", "parallax:pause" }, calls);
        _second.Verify(player => player.SetMute(false), Times.Once);
        _second.Verify(player => player.SetMute(true), Times.Never);
        _second.Verify(player => player.Play(), Times.Once);
        _second.Verify(player => player.Pause(), Times.Never);
        _second.Verify(player => player.ResumeParallax(), Times.Once);
        _second.Verify(player => player.PauseParallax(), Times.Never);
    }

    [TestMethod]
    public void ApplyPlaybackStates_PartialUpdates_PreserveOtherFieldsAndDoNotRepeatCommands() {
        _control.ApplyPlaybackStates([
            new(null, IsPaused: false, IsMuted: true),
            new("first", IsPaused: true),
            new(null, IsParallaxPaused: true),
            new("first", IsParallaxPaused: false),
            new(null)
        ]);

        foreach (var player in new[] { _first, _second }) {
            player.Verify(item => item.SetMute(true), Times.Once);
            player.Verify(item => item.SetMute(false), Times.Never);
        }
        _first.Verify(player => player.Pause(), Times.Once);
        _first.Verify(player => player.Play(), Times.Never);
        _first.Verify(player => player.ResumeParallax(), Times.Once);
        _first.Verify(player => player.PauseParallax(), Times.Never);
        _second.Verify(player => player.Play(), Times.Once);
        _second.Verify(player => player.Pause(), Times.Never);
        _second.Verify(player => player.PauseParallax(), Times.Once);
        _second.Verify(player => player.ResumeParallax(), Times.Never);
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public void ApplyPlaybackStates_ParallaxOnly_PreservesTransportAndAudio(bool paused, bool targeted) {
        _control.ApplyPlaybackStates([new(targeted ? "first" : null, IsParallaxPaused: paused)]);

        _first.Verify(player => player.PauseParallax(), paused ? Times.Once : Times.Never);
        _first.Verify(player => player.ResumeParallax(), paused ? Times.Never : Times.Once);
        _second.Verify(player => player.PauseParallax(), !targeted && paused ? Times.Once : Times.Never);
        _second.Verify(player => player.ResumeParallax(), !targeted && !paused ? Times.Once : Times.Never);
        foreach (var player in new[] { _first, _second }) {
            player.Verify(item => item.Play(), Times.Never);
            player.Verify(item => item.Pause(), Times.Never);
            player.Verify(item => item.SetMute(It.IsAny<bool>()), Times.Never);
        }
    }

    [TestMethod]
    public void ApplyPlaybackStates_AudioOnly_DoesNotResumePausedPlayer() {
        _control.ApplyPlaybackStates([new("first", IsMuted: true)]);

        _first.Verify(player => player.SetMute(true), Times.Once);
        _first.Verify(player => player.Play(), Times.Never);
        _first.Verify(player => player.Pause(), Times.Never);
        _second.Verify(player => player.SetMute(It.IsAny<bool>()), Times.Never);
    }

    [TestMethod]
    public void ApplyPlaybackStates_ExitedPlayer_IsSkipped() {
        _first.SetupGet(player => player.IsExited).Returns(true);

        _control.ApplyPlaybackStates([new(null, true, true, true)]);

        _first.Verify(player => player.SetMute(It.IsAny<bool>()), Times.Never);
        _first.Verify(player => player.Pause(), Times.Never);
        _first.Verify(player => player.PauseParallax(), Times.Never);
        _second.Verify(player => player.Pause(), Times.Once);
        _second.Verify(player => player.PauseParallax(), Times.Once);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ApplyPlaybackStates_PlayerExitsDuringExecution_SkipsRemainingOperations(bool exitsWhenMuting) {
        bool exited = false;
        _first.SetupGet(player => player.IsExited).Returns(() => exited);
        if (exitsWhenMuting) _first.Setup(player => player.SetMute(true)).Callback(() => exited = true);
        else _first.Setup(player => player.Pause()).Callback(() => exited = true);

        _control.ApplyPlaybackStates([new(null, true, true, true)]);

        _first.Verify(player => player.SetMute(true), Times.Once);
        _first.Verify(player => player.Pause(), exitsWhenMuting ? Times.Never : Times.Once);
        _first.Verify(player => player.PauseParallax(), Times.Never);
        _second.Verify(player => player.SetMute(true), Times.Once);
        _second.Verify(player => player.Pause(), Times.Once);
        _second.Verify(player => player.PauseParallax(), Times.Once);
    }

    [TestMethod]
    public void ApplyPlaybackStates_MissingTarget_DoesNotAffectOtherScreens() {
        _control.ApplyPlaybackStates([new("disconnected", true, true, true)]);

        foreach (var player in new[] { _first, _second }) {
            player.Verify(item => item.Play(), Times.Never);
            player.Verify(item => item.Pause(), Times.Never);
            player.Verify(item => item.SetMute(It.IsAny<bool>()), Times.Never);
            player.Verify(item => item.PauseParallax(), Times.Never);
        }
    }

    [TestMethod]
    public void ApplyPlaybackStates_PlayerCollectionChanges_DoNotSkipOrIncludeNewPlayersMidBatch() {
        var added = new Mock<IWpPlayer>(MockBehavior.Strict);
        _first.Setup(player => player.SetMute(true)).Callback(() => {
            Assert.AreEqual(1, _players.RemoveAll(player => ReferenceEquals(player, _first.Object)));
            _players.Add(added.Object);
            PublishPlayers();
        });

        _control.ApplyPlaybackStates([new(null, IsPaused: true, IsMuted: true), new(null, IsParallaxPaused: true)]);

        _second.Verify(player => player.Pause(), Times.Once);
        _second.Verify(player => player.PauseParallax(), Times.Once);
        added.VerifyNoOtherCalls();
    }

    [TestMethod]
    public void ApplyPlaybackStates_EmptyBatchOrNoPlayers_DoesNothing() {
        _control.ApplyPlaybackStates([]);
        _first.VerifyNoOtherCalls();
        _second.VerifyNoOtherCalls();

        _players.Clear();
        PublishPlayers();
        _control.ApplyPlaybackStates([new(null, true, true, true)]);
        _first.VerifyNoOtherCalls();
        _second.VerifyNoOtherCalls();
    }
    private void PublishPlayers() => typeof(WallpaperControl)
        .GetMethod("PublishWallpaperSnapshotUnsafe", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_control, null);
}
