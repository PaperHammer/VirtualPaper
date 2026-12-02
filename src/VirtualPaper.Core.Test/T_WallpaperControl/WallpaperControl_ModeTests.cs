using System.Collections;
using System.Reflection;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services.Interfaces;
using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

[TestClass]
[TestCategory("Backend")]
[DoNotParallelize]
public partial class WallpaperControl_ModeTests {
    [TestInitialize]
    public void Initialize() {
        _settings = MockFactory.CreateUserSettings();
        Mock.Get(_settings.Object.Settings).SetupGet(item => item.WallpaperArrangement).Returns(() => _arrangement);
        _monitors = MockFactory.CreateMonitorManager(2);
        _factory.Setup(item => item.CreatePlayer(It.IsAny<IWpPlayerData>(), It.IsAny<IMonitor>(), false))
            .Returns((IWpPlayerData data, IMonitor monitor, bool _) => {
                var player = TestDataBuilder.CreateWpPlayer(data, monitor);
                IWpPlayerData current = data;
                player.SetupGet(item => item.Data).Returns(() => current);
                player.Setup(item => item.UpdateAsync(It.IsAny<IWpPlayerData>(), It.IsAny<CancellationToken>())).Callback<IWpPlayerData, CancellationToken>((value, _) => current = value).ReturnsAsync(true);
                _players.Add(player);
                return player.Object;
            });
        _sut = new WallpaperControl(MockFactory.CreatePlayModeFactory(_loopModeFactory.Object), _settings.Object, _monitors.Object, _factory.Object,
            MockFactory.CreateDesktopService(workerWValid: false).Object, _jobs.Object);
    }

    [TestCleanup]
    public void Cleanup() {
        _sut.Dispose();
        TestDataBuilder.CleanupTempFiles(_files);
    }

    [TestMethod]
    public async Task NormalRequest_UsesTheInjectedModeFactoryBeforeApplyingWallpaper() {
        _sut.Dispose();
        var factory = new Mock<IWallpaperPlayModeFactory>();
        factory.Setup(item => item.CreateAsync(It.IsAny<WallpaperModeRequest>(), It.IsAny<CancellationToken>()))
            .Returns((WallpaperModeRequest request, CancellationToken token) =>
                MockFactory.CreatePlayModeFactory().CreateAsync(request, token));
        _sut = new WallpaperControl(factory.Object, _settings.Object, _monitors.Object, _factory.Object,
            MockFactory.CreateDesktopService(workerWValid: false).Object, _jobs.Object);
        var data = Data("from-factory");

        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), Display(0))).IsFinished);

        factory.Verify(item => item.CreateAsync(It.Is<WallpaperModeRequest>(request =>
            request is WallpaperModeRequest.Normal && ReferenceEquals(((WallpaperModeRequest.Normal)request).Data, data)
                && !((WallpaperModeRequest.Normal)request).IsFromPreview), It.IsAny<CancellationToken>()), Times.Once);
        Assert.AreSame(data, _sut.Wallpapers.Single().Data);
    }

    [TestMethod]
    public async Task ModeCreationFailure_KeepsExistingSessionsAndPlayers() {
        await ApplyAsync("existing", 0);
        var modes = Modes();
        var players = _sut.Wallpapers.ToArray();
        _loopModeFactory.Setup(factory => factory.CreateAsync("broken-group", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Group could not be read"));

        await Assert.ThrowsExactlyAsync<IOException>(() => _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("broken-group"), Display(0)));

        CollectionAssert.AreEqual(modes, Modes());
        CollectionAssert.AreEqual(players, _sut.Wallpapers.ToArray());
        Assert.IsFalse(modes[0].StoppingToken.IsCancellationRequested);
        _players[0].Verify(player => player.Close(), Times.Never);
        await ApplyAsync("retry-after-creation-failure", 0);
        Assert.AreEqual("retry-after-creation-failure", _sut.Wallpapers.Single().Data.WallpaperUid);
    }

    [TestMethod]
    public async Task Per_ReplacementReusesPlayer_AndStopsOnlyDisplacedMode() {
        await ApplyAsync("first", 0);
        var first = Modes().Single();
        await ApplyAsync("second", 1);
        var other = Modes().Single(mode => !ReferenceEquals(mode, first));

        var replacement = Data("replacement");
        replacement.Arrangement = WallpaperArrangement.Duplicate;
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(replacement), Display(0))).IsFinished);

        Assert.HasCount(2, _players);
        Assert.HasCount(2, Modes());
        Assert.IsTrue(first.StoppingToken.IsCancellationRequested);
        Assert.IsFalse(other.StoppingToken.IsCancellationRequested);
        Assert.AreSame(replacement, _sut.Wallpapers.Single(player => player.Monitor?.DeviceId == Display(0).DeviceId).Data);
        Assert.AreEqual(WallpaperArrangement.Per, replacement.Arrangement);
        foreach (var player in _players) player.Verify(item => item.Close(), Times.Never);
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(0)));
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(1)));
    }

    [TestMethod]
    public async Task Per_ClosingOneTargetKeepsTheOtherModeAndPlayer() {
        await ApplyAsync("first", 0);
        var first = Modes().Single();
        await ApplyAsync("second", 1);

        _sut.CloseWallpaper(Display(0));
        _sut.CloseWallpaper(Display(0));

        Assert.IsTrue(first.StoppingToken.IsCancellationRequested);
        Assert.IsNull(_sut.GetPlayMode(Display(0)));
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(1)));
        Assert.HasCount(1, Modes());
        Assert.AreSame(_players[1].Object, _sut.Wallpapers.Single());
        _players[0].Verify(item => item.Close(), Times.Once);
        _players[1].Verify(item => item.Close(), Times.Never);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task Shared_OneModeOwnsBothDisplays_ClosingSecondaryStopsWholeTarget(WallpaperArrangement arrangement) {
        _arrangement = arrangement;
        await ApplyAsync("shared", 0);
        var mode = Modes().Single();
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(0)));
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(1)));
        Assert.HasCount(arrangement == WallpaperArrangement.Duplicate ? 2 : 1, _sut.Wallpapers);

        _sut.CloseWallpaper(Display(1));

        Assert.IsTrue(mode.StoppingToken.IsCancellationRequested);
        Assert.IsEmpty(Modes());
        Assert.IsEmpty(_sut.Wallpapers);
        Assert.IsNull(_sut.GetPlayMode(Display(0)));
        foreach (var player in _players) player.Verify(item => item.Close(), Times.Once);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task LayoutSwitch_PerToSharedToPer_RetiresAllOverlappingModes(WallpaperArrangement shared) {
        await ApplyAsync("first", 0);
        await ApplyAsync("second", 1);
        var perModes = Modes();

        _arrangement = shared;
        await ApplyAsync("shared", 0);
        var sharedMode = Modes().Single();
        Assert.IsTrue(perModes.All(mode => mode.StoppingToken.IsCancellationRequested));
        Assert.IsTrue(_sut.Wallpapers.All(player => player.Data.Arrangement == shared));

        _arrangement = WallpaperArrangement.Per;
        await ApplyAsync("per-again", 1);

        Assert.IsTrue(sharedMode.StoppingToken.IsCancellationRequested);
        Assert.HasCount(1, Modes());
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(1)));
        Assert.IsNull(_sut.GetPlayMode(Display(0)));
        Assert.AreEqual(Display(1).DeviceId, _sut.Wallpapers.Single().Monitor?.DeviceId);
        Assert.AreEqual(WallpaperArrangement.Per, _sut.Wallpapers.Single().Data.Arrangement);
    }

    [TestMethod]
    public async Task Expand_ReusedPlayerReceivesCurrentArrangementWithNewData() {
        _arrangement = WallpaperArrangement.Expand;
        await ApplyAsync("original", 0);
        var oldMode = Modes().Single();
        var replacement = Data("replacement");

        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(replacement), Display(0))).IsFinished);

        Assert.HasCount(1, _players);
        Assert.AreSame(replacement, _sut.Wallpapers.Single().Data);
        Assert.AreEqual(WallpaperArrangement.Expand, replacement.Arrangement);
        Assert.IsTrue(oldMode.StoppingToken.IsCancellationRequested);
        Assert.HasCount(1, Modes());
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(1)));
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task SharedToPer_ReusingInputDataStillClosesWholePreviousTarget(WallpaperArrangement arrangement) {
        _arrangement = arrangement;
        var data = Data("same-input");
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), Display(0))).IsFinished);
        var oldMode = Modes().Single();
        var oldPlayers = _players.ToArray();
        _arrangement = WallpaperArrangement.Per;

        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), Display(1))).IsFinished);

        Assert.IsTrue(oldMode.StoppingToken.IsCancellationRequested);
        Assert.HasCount(1, Modes());
        Assert.AreEqual(Display(1).DeviceId, _sut.Wallpapers.Single().Monitor?.DeviceId);
        foreach (var player in oldPlayers) player.Verify(item => item.Close(), Times.Once);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per, WallpaperArrangement.Expand)]
    [DataRow(WallpaperArrangement.Expand, WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate, WallpaperArrangement.Per)]
    public async Task FailedFactory_WithReusedData_PreservesPreviousLayoutAndMode(
        WallpaperArrangement original, WallpaperArrangement replacement) {
        _arrangement = original;
        var data = Data("same-input-failed-switch");
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), Display(0))).IsFinished);
        var mode = Modes().Single();
        var players = _sut.Wallpapers.ToArray();
        _arrangement = replacement;
        _factory.Setup(factory => factory.CreatePlayer(data, It.IsAny<IMonitor>(), false))
            .Throws(new IOException("Player construction failed"));

        Assert.IsFalse((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), Display(0))).IsFinished);

        Assert.AreEqual(original, data.Arrangement, "A failed candidate must not change the live player's layout.");
        CollectionAssert.AreEqual(players, _sut.Wallpapers.ToArray());
        Assert.AreSame(mode, Modes().Single());
        Assert.IsFalse(mode.StoppingToken.IsCancellationRequested);
        Assert.HasCount(players.Length, _settings.Object.WallpaperLayouts);
        foreach (var layout in _settings.Object.WallpaperLayouts) {
            string expectedContent = original == WallpaperArrangement.Per ? Display(0).Content : original.ToString();
            Assert.AreEqual(expectedContent, layout.MonitorContent);
        }
        foreach (var player in _players) player.Verify(item => item.Close(), Times.Never);
        _sut.CloseWallpaper(Display(0));
        Assert.IsTrue(mode.StoppingToken.IsCancellationRequested);
        Assert.IsEmpty(Modes());
        Assert.IsEmpty(_sut.Wallpapers);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task FailedPrecheck_KeepsPreviousModeAndPlayers(WallpaperArrangement arrangement) {
        _arrangement = arrangement;
        await ApplyAsync("original", 0);
        var mode = Modes().Single();
        var original = _sut.Wallpapers.ToArray();
        var invalid = Data("missing");
        File.Delete(invalid.FilePath);

        Assert.IsFalse((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(invalid), Display(0))).IsFinished);
        Assert.IsFalse((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(invalid), Display(0))).IsFinished, "Repeated failure must not duplicate restored sessions.");

        Assert.AreSame(mode, Modes().Single());
        Assert.IsFalse(mode.StoppingToken.IsCancellationRequested);
        CollectionAssert.AreEqual(original, _sut.Wallpapers.ToArray());
        foreach (var player in _players) player.Verify(item => item.Close(), Times.Never);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedStartup_LeavesNoModeUnlessDuplicatePartiallySucceeded(bool partial) {
        _arrangement = partial ? WallpaperArrangement.Duplicate : WallpaperArrangement.Per;
        var data = Data("failure");
        var failed = TestDataBuilder.CreateWpPlayer(data, Display(partial ? 1 : 0), startSuccess: false);
        _factory.Setup(item => item.CreatePlayer(data, failed.Object.Monitor, false)).Returns(failed.Object);

        Assert.IsFalse((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), Display(0))).IsFinished);

        Assert.HasCount(partial ? 1 : 0, Modes());
        Assert.HasCount(partial ? 1 : 0, _sut.Wallpapers);
        Assert.AreEqual(partial ? PlaybackMode.Normal : (PlaybackMode?)null, _sut.GetPlayMode(Display(0)));
        failed.Verify(item => item.Close(), Times.Once);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task FailedLayoutPrecheck_RestoresBothIndependentModes(WallpaperArrangement shared) {
        await ApplyAsync("first", 0);
        await ApplyAsync("second", 1);
        var modes = Modes();
        _arrangement = shared;
        var invalid = Data("missing");
        File.Delete(invalid.FilePath);

        Assert.IsFalse((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(invalid), Display(0))).IsFinished);

        CollectionAssert.AreEquivalent(modes, Modes());
        Assert.IsFalse((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(invalid), Display(0))).IsFinished);
        CollectionAssert.AreEquivalent(modes, Modes(), "Repeated shared-layout failure must restore each original session exactly once.");
        Assert.IsTrue(modes.All(mode => !mode.StoppingToken.IsCancellationRequested));
        Assert.HasCount(2, _sut.Wallpapers);
        _sut.CloseWallpaper(Display(0));
        Assert.AreSame(_players[1].Object, _sut.Wallpapers.Single());
    }

    [TestMethod]
    public async Task FailedReplacementAfterOldPlayerClosed_DropsBothModeBindings() {
        await ApplyAsync("original", 0);
        var old = Modes().Single();
        var data = Data("different-runtime");
        Mock.Get(data).SetupGet(item => item.RType).Returns(RuntimeType.RImage3D);
        var failed = TestDataBuilder.CreateWpPlayer(data, Display(0), startSuccess: false);
        _factory.Setup(item => item.CreatePlayer(data, Display(0), false)).Returns(failed.Object);

        Assert.IsFalse((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), Display(0))).IsFinished);

        Assert.IsTrue(old.StoppingToken.IsCancellationRequested);
        Assert.IsEmpty(Modes());
        Assert.IsEmpty(_sut.Wallpapers);
        failed.Verify(item => item.Close(), Times.Once);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CloseWhileLoading_CancelsMode_AndLateShowCannotRegisterPlayer(bool closeAll) {
        var data = Data("pending");
        var pending = TestDataBuilder.CreateWpPlayer(data, Display(0));
        var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken received = default;
        pending.Setup(item => item.ShowAsync(It.IsAny<CancellationToken>())).Returns<CancellationToken>(token => {
            received = token;
            return shown.Task; // Simulates a backend that completes after cancellation.
        });
        _factory.Setup(item => item.CreatePlayer(data, Display(0), false)).Returns(pending.Object);
        var loading = _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), Display(0));
        var mode = Modes().Single();

        if (closeAll) _sut.CloseAllWallpapers(); else _sut.CloseWallpaper(Display(0));
        shown.SetResult(true);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.IsFalse((await loading.WaitAsync(timeout.Token)).IsFinished);

        Assert.IsTrue(received.IsCancellationRequested);
        Assert.IsTrue(mode.StoppingToken.IsCancellationRequested);
        Assert.IsEmpty(_sut.Wallpapers);
        Assert.IsEmpty(Modes());
        pending.Verify(item => item.Close(), Times.Once);
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(Data("retry")), Display(0))).IsFinished);
    }

    [TestMethod]
    public async Task CancelledWaiter_DoesNotReplaceCurrentModeOrBlockLaterRequest() {
        var data = Data("pending");
        var pending = TestDataBuilder.CreateWpPlayer(data, Display(0));
        var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.Setup(item => item.ShowAsync(It.IsAny<CancellationToken>())).Returns(shown.Task);
        _factory.Setup(item => item.CreatePlayer(data, Display(0), false)).Returns(pending.Object);
        var loading = _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), Display(0));
        var mode = Modes().Single();
        using var cancellation = new CancellationTokenSource();
        var waiting = _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(Data("waiter")), Display(0), token: cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => waiting);
        Assert.AreSame(mode, Modes().Single());
        Assert.IsFalse(mode.StoppingToken.IsCancellationRequested);

        shown.SetResult(true);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.IsTrue((await loading.WaitAsync(timeout.Token)).IsFinished);
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(Data("retry")), Display(1), token: timeout.Token)).IsFinished);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task Reset_AwaitsPlayerRecreation_AndKeepsModeLifetime(WallpaperArrangement arrangement) {
        _arrangement = arrangement;
        await ApplyAsync("original", 0);
        var mode = Modes().Single();
        int count = _sut.Wallpapers.Count;
        var originals = _players.ToArray();

        await _sut.ResetWallpaperAsync();

        Assert.AreSame(mode, Modes().Single());
        Assert.IsFalse(mode.StoppingToken.IsCancellationRequested);
        Assert.HasCount(count, _sut.Wallpapers);
        Assert.HasCount(count * 2, _players);
        Assert.IsTrue(_sut.Wallpapers.All(player => !originals.Any(old => ReferenceEquals(old.Object, player))));
        foreach (var original in originals) original.Verify(item => item.Close(), Times.Once);
    }

    [TestMethod]
    public async Task CloseDuringReset_DoesNotRestoreClosedTarget_ButRestoresOtherTarget() {
        await ApplyAsync("first", 0);
        await ApplyAsync("second", 1);
        var resetting = _sut.ResetWallpaperAsync(); // WorkerW retry yields before recreating players.
        _sut.CloseWallpaper(Display(0));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await resetting.WaitAsync(timeout.Token);

        Assert.IsNull(_sut.GetPlayMode(Display(0)));
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(1)));
        Assert.HasCount(1, Modes());
        Assert.AreEqual(Display(1).DeviceId, _sut.Wallpapers.Single().Monitor?.DeviceId);
    }

    [TestMethod]
    public async Task NaturalClosing_PrunesOnlyActualInstance_AndDelayedCallbackCannotStopReplacement() {
        await ApplyAsync("original", 0);
        var oldMode = Modes().Single();
        var old = _players.Single();
        var delayed = old.Object.Closing!;
        delayed(old.Object, EventArgs.Empty);
        Assert.IsTrue(oldMode.StoppingToken.IsCancellationRequested);
        Assert.IsEmpty(Modes());

        await ApplyAsync("replacement", 0);
        var replacement = Modes().Single();
        delayed(old.Object, EventArgs.Empty);

        Assert.AreSame(replacement, Modes().Single());
        Assert.IsFalse(replacement.StoppingToken.IsCancellationRequested);
        Assert.AreSame(_players[1].Object, _sut.Wallpapers.Single());
    }

    [TestMethod]
    public async Task Duplicate_PlayerExitKeepsSharedModeUntilLastPlayerExits() {
        _arrangement = WallpaperArrangement.Duplicate;
        await ApplyAsync("shared", 0);
        var mode = Modes().Single();
        var first = _players[0].Object;
        var second = _players[1].Object;

        first.Closing?.Invoke(first, EventArgs.Empty);

        Assert.AreSame(second, _sut.Wallpapers.Single());
        Assert.AreSame(mode, Modes().Single());
        Assert.IsFalse(mode.StoppingToken.IsCancellationRequested);
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(0)));
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(1)));
        _players[1].Verify(player => player.Close(), Times.Never);

        second.Closing?.Invoke(second, EventArgs.Empty);

        Assert.IsEmpty(_sut.Wallpapers);
        Assert.IsEmpty(Modes());
        Assert.IsTrue(mode.StoppingToken.IsCancellationRequested);
        Assert.IsNull(_sut.GetPlayMode(Display(0)));
        Assert.IsNull(_sut.GetPlayMode(Display(1)));
    }

    [TestMethod]
    public async Task InvalidCloseTarget_DoesNotStopSharedMode() {
        _arrangement = WallpaperArrangement.Duplicate;
        await ApplyAsync("shared", 0);
        var mode = Modes().Single();
        _sut.CloseWallpaper(null);
        _sut.CloseWallpaper(new Models.Cores.Monitor { DeviceId = "" });
        _sut.CloseWallpaper(new Models.Cores.Monitor { DeviceId = "unknown" });
        Assert.AreSame(mode, Modes().Single());
        Assert.IsFalse(mode.StoppingToken.IsCancellationRequested);
        Assert.HasCount(2, _sut.Wallpapers);
        Assert.IsNull(_sut.GetPlayMode(new Models.Cores.Monitor { DeviceId = "unknown" }));
    }

    [TestMethod]
    public async Task RemovedDisplay_StopsOnlyItsModeAndPlayer() {
        await ApplyAsync("first", 0);
        var removed = Display(0);
        var mode = Modes().Single();
        await ApplyAsync("second", 1);
        Mock.Get(_settings.Object.Settings).SetupProperty(item => item.SelectedMonitor, removed);
        _monitors.Object.Monitors.RemoveAt(0);
        _monitors.SetupGet(item => item.PrimaryMonitor).Returns(_monitors.Object.Monitors[0]);

        _monitors.Raise(item => item.MonitorUpdated += null, EventArgs.Empty);

        Assert.IsTrue(mode.StoppingToken.IsCancellationRequested);
        Assert.HasCount(1, Modes());
        Assert.AreSame(_players[1].Object, _sut.Wallpapers.Single());
        Assert.IsNull(_sut.GetPlayMode(removed));
    }

    [TestMethod]
    public async Task DisposeWhileLoading_CancelsMode_AndLetsPendingLoadExitNormally() {
        var data = Data("pending-dispose");
        var pending = TestDataBuilder.CreateWpPlayer(data, Display(0));
        var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.Setup(item => item.ShowAsync(It.IsAny<CancellationToken>())).Returns(shown.Task);
        _factory.Setup(item => item.CreatePlayer(data, Display(0), false)).Returns(pending.Object);
        var loading = _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), Display(0));
        var mode = Modes().Single();

        _sut.Dispose();
        shown.SetResult(true);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.IsFalse((await loading.WaitAsync(timeout.Token)).IsFinished);

        Assert.IsTrue(mode.StoppingToken.IsCancellationRequested);
        Assert.IsEmpty(Modes());
        Assert.IsEmpty(_sut.Wallpapers);
        pending.Verify(item => item.Close(), Times.Once);
    }

    [TestMethod]
    public async Task PlayerExitDuringCompletion_DoesNotLeaveAnEmptyModeBinding() {
        bool exited = false;
        _sut.WallpaperChanged += (_, _) => {
            if (exited || _sut.Wallpapers.Count == 0) return;
            exited = true;
            var player = _sut.Wallpapers[0];
            player.Closing?.Invoke(player, EventArgs.Empty);
        };

        await ApplyAsync("early-exit", 0);

        Assert.IsTrue(exited);
        Assert.IsEmpty(_sut.Wallpapers);
        Assert.IsEmpty(Modes());
    }

    private async Task ApplyAsync(string id, int display) =>
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(Data(id)), Display(display))).IsFinished);

    private Task<Grpc_SetWallpaperResponse> ApplyLoopAsync(IWallpaperPlayMode mode, IMonitor monitor, CancellationToken token = default) {
        const string groupId = "test-loop";
        _loopModeFactory.Setup(factory => factory.CreateAsync(groupId, It.IsAny<CancellationToken>())).ReturnsAsync(mode);
        return _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop(groupId), monitor, token);
    }

    private IWpPlayerData Data(string id) {
        var data = TestDataBuilder.CreateValidPlayerData(_files, wpId: id);
        data.SetupGet(item => item.WpEffectFilePathUsing).Returns(data.Object.FilePath);
        return data.Object;
    }

    private IMonitor Display(int index) => _monitors.Object.Monitors[index];

    // Inspect ownership/lifetime without exposing mutable mode instances in the production API.
    private IWallpaperPlayMode[] Modes() {
        var sessions = (IEnumerable)typeof(WallpaperControl).GetField("_playModes", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_sut)!;
        return sessions.Cast<object>().Select(session => (IWallpaperPlayMode)session.GetType()
            .GetProperty("Mode", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!).ToArray();
    }

    private WallpaperControl _sut = null!;
    private Mock<IUserSettingsService> _settings = null!;
    private Mock<IMonitorManager> _monitors = null!;
    private WallpaperArrangement _arrangement = WallpaperArrangement.Per;
    private readonly Mock<IWallpaperFactory> _factory = new();
    private readonly Mock<IWallpaperPlayModeFactory<string>> _loopModeFactory = new(MockBehavior.Strict);
    private readonly Mock<IJobService> _jobs = new();
    private readonly List<Mock<IWpPlayer>> _players = [];
    private readonly List<string> _files = [];
}
