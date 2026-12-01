using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_ModeTests {
    [TestMethod]
    [DataRow("target")]
    [DataRow("all")]
    [DataRow("dispose")]
    public async Task CloseDuringModeCreation_CancelsTheRequest_AndReleasesItsLateMode(string scope) {
        await ApplyAsync("existing", 0);
        await ApplyAsync("other-display", 1);
        var data = Data("late-loop");
        using var loop = MockFactory.CreateLoopMode(new() { WallpaperUids = ["late-loop"] },
            (_, _) => Task.FromResult<IWpPlayerData?>(data));
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = loop.StoppingToken.Register(() => stopped.TrySetResult());
        var creation = new TaskCompletionSource<IWallpaperPlayMode>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken received = default;
        _loopModeFactory.Setup(factory => factory.CreateAsync("delayed", It.IsAny<CancellationToken>()))
            .Returns((string _, CancellationToken token) => { received = token; return creation.Task; });
        var starting = _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("delayed"), Display(0));
        try {
            if (scope == "target") _sut.CloseWallpaper(Display(0));
            else if (scope == "all") _sut.CloseAllWallpapers();
            else _sut.Dispose();
            creation.SetResult(loop);

            Assert.IsFalse((await starting.WaitAsync(TimeSpan.FromSeconds(5))).IsFinished);
            Assert.IsTrue(received.IsCancellationRequested, "Closing must also cancel a factory that has not produced a mode yet.");
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(loop.StoppingToken.IsCancellationRequested);
            Assert.HasCount(scope == "target" ? 1 : 0, _sut.Wallpapers);
            Assert.HasCount(scope == "target" ? 1 : 0, Modes());
            if (scope == "target") Assert.AreEqual("other-display", _sut.Wallpapers.Single().Data.WallpaperUid);
            Assert.HasCount(2, _players, "The late mode must never create another player.");
        }
        finally {
            creation.TrySetResult(loop);
            await starting.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per, 0, true)]
    [DataRow(WallpaperArrangement.Per, 1, false)]
    [DataRow(WallpaperArrangement.Duplicate, 1, true)]
    [DataRow(WallpaperArrangement.Expand, 1, true)]
    public async Task LaterRequest_SupersedesOnlyOverlappingPendingCreation(
        WallpaperArrangement arrangement, int laterDisplay, bool overlaps) {
        _arrangement = arrangement;
        var data = Data("late-loop");
        using var loop = MockFactory.CreateLoopMode(new() { WallpaperUids = ["late-loop"] },
            (_, _) => Task.FromResult<IWpPlayerData?>(data));
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = loop.StoppingToken.Register(() => stopped.TrySetResult());
        var creation = new TaskCompletionSource<IWallpaperPlayMode>(TaskCreationOptions.RunContinuationsAsynchronously);
        _loopModeFactory.Setup(factory => factory.CreateAsync("delayed", It.IsAny<CancellationToken>())).Returns(creation.Task);
        var earlier = _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("delayed"), Display(0));
        try {
            await ApplyAsync("latest", laterDisplay);
            creation.SetResult(loop);

            Assert.AreEqual(!overlaps, (await earlier.WaitAsync(TimeSpan.FromSeconds(5))).IsFinished);
            if (overlaps) await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(overlaps, loop.StoppingToken.IsCancellationRequested);
            Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(laterDisplay)));
            Assert.AreEqual("latest", _sut.Wallpapers.First(player => player.Monitor?.DeviceId == Display(laterDisplay).DeviceId
                || arrangement == WallpaperArrangement.Expand).Data.WallpaperUid);
            Assert.HasCount(overlaps ? 1 : 2, Modes());
            Assert.HasCount(arrangement == WallpaperArrangement.Duplicate || !overlaps ? 2 : 1, _players);
        }
        finally {
            creation.TrySetResult(loop);
            await earlier.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    public async Task CallerCancellationDuringCreation_ReturnsBeforeFactoryCompletes_AndDisposesItsLateResult() {
        await ApplyAsync("existing", 0);
        var original = _sut.Wallpapers.Single();
        var originalMode = Modes().Single();
        var creation = new TaskCompletionSource<IWallpaperPlayMode>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateMode = new Mock<IWallpaperPlayMode>(MockBehavior.Strict);
        lateMode.Setup(mode => mode.Stop());
        lateMode.Setup(mode => mode.Dispose()).Callback(() => disposed.TrySetResult());
        _loopModeFactory.Setup(factory => factory.CreateAsync("delayed", It.IsAny<CancellationToken>())).Returns(creation.Task);
        using var cancellation = new CancellationTokenSource();
        var starting = _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("delayed"), Display(0), cancellation.Token);
        try {
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => starting.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreSame(original, _sut.Wallpapers.Single());
            Assert.AreSame(originalMode, Modes().Single());
        }
        finally {
            creation.TrySetResult(lateMode.Object);
            try { await starting.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) { }
        }
        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        lateMode.Verify(mode => mode.Stop(), Times.Once);
        lateMode.Verify(mode => mode.Dispose(), Times.Once);
        lateMode.VerifyNoOtherCalls();
    }

    [TestMethod]
    [DataRow("layout")]
    [DataRow("removed-display")]
    public async Task TargetChangesDuringCreation_DoesNotApplyAnObsoleteRequest(string change) {
        var monitor = Display(0);
        var data = Data("obsolete");
        using var loop = MockFactory.CreateLoopMode(new() { WallpaperUids = ["obsolete"] },
            (_, _) => Task.FromResult<IWpPlayerData?>(data));
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = loop.StoppingToken.Register(() => stopped.TrySetResult());
        var creation = new TaskCompletionSource<IWallpaperPlayMode>(TaskCreationOptions.RunContinuationsAsynchronously);
        _loopModeFactory.Setup(factory => factory.CreateAsync("delayed", It.IsAny<CancellationToken>())).Returns(creation.Task);
        var starting = _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("delayed"), monitor);
        try {
            if (change == "layout") _arrangement = WallpaperArrangement.Duplicate;
            else {
                _monitors.Object.Monitors.RemoveAt(0);
                _monitors.Raise(manager => manager.MonitorUpdated += null, EventArgs.Empty);
            }
            creation.SetResult(loop);

            Assert.IsFalse((await starting.WaitAsync(TimeSpan.FromSeconds(5))).IsFinished);
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsEmpty(_players);
            Assert.IsEmpty(_sut.Wallpapers);
            Assert.IsEmpty(Modes());
        }
        finally {
            creation.TrySetResult(loop);
            await starting.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Duplicate, 0)]
    [DataRow(WallpaperArrangement.Duplicate, 1)]
    [DataRow(WallpaperArrangement.Expand, 0)]
    [DataRow(WallpaperArrangement.Expand, 1)]
    public async Task ClosingPendingSharedMode_PreservesTheOtherIndependentDisplay(WallpaperArrangement arrangement, int closedDisplay) {
        await ApplyAsync("first", 0);
        await ApplyAsync("second", 1);
        var survivor = _sut.Wallpapers.Single(player => player.Monitor?.DeviceId == Display(1 - closedDisplay).DeviceId);
        var modes = Modes();
        _arrangement = arrangement;
        var data = Data("late-shared");
        using var loop = MockFactory.CreateLoopMode(new() { WallpaperUids = ["late-shared"] },
            (_, _) => Task.FromResult<IWpPlayerData?>(data));
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = loop.StoppingToken.Register(() => stopped.TrySetResult());
        var creation = new TaskCompletionSource<IWallpaperPlayMode>(TaskCreationOptions.RunContinuationsAsynchronously);
        _loopModeFactory.Setup(factory => factory.CreateAsync("delayed-shared", It.IsAny<CancellationToken>())).Returns(creation.Task);
        var starting = _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("delayed-shared"), Display(0));
        try {
            _sut.CloseWallpaper(Display(closedDisplay));
            creation.SetResult(loop);

            Assert.IsFalse((await starting.WaitAsync(TimeSpan.FromSeconds(5))).IsFinished);
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreSame(survivor, _sut.Wallpapers.Single());
            Assert.AreSame(modes[1 - closedDisplay], Modes().Single());
            Assert.IsFalse(modes[1 - closedDisplay].StoppingToken.IsCancellationRequested);
            Assert.HasCount(2, _players, "A pending shared request must never acquire another display after closing.");
            _players[closedDisplay].Verify(player => player.Close(), Times.Once);
            _players[1 - closedDisplay].Verify(player => player.Close(), Times.Never);
        }
        finally {
            creation.TrySetResult(loop);
            await starting.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CloseWhileWaitingForPlayerLock_DoesNotReopenTheTarget(bool closeAll) {
        var data = Data("active-start");
        var player = TestDataBuilder.CreateWpPlayer(data, Display(0));
        var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.Setup(item => item.ShowAsync(It.IsAny<CancellationToken>())).Returns(shown.Task);
        _factory.Setup(factory => factory.CreatePlayer(data, Display(0), false)).Returns(player.Object);
        var active = _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), Display(0));
        var queued = _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(Data("queued")), Display(0));
        try {
            if (closeAll) _sut.CloseAllWallpapers(); else _sut.CloseWallpaper(Display(0));
            shown.SetResult(true);
            var responses = await Task.WhenAll(active, queued).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.IsTrue(responses.All(response => !response.IsFinished));
            Assert.IsEmpty(_sut.Wallpapers);
            Assert.IsEmpty(Modes());
            Assert.IsEmpty(_players, "The queued request must not start after closing releases the loading lock.");
        }
        finally {
            shown.TrySetResult(true);
            await Task.WhenAll(active, queued).WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
