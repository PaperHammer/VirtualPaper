using Moq;
using VirtualPaper.Common;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;
using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_ModeTests {
    [TestMethod]
    public async Task PartiallyAppliedDuplicateLoop_RetainsHealthyPlayer_AndStartsPausedWithAnError() {
        _arrangement = WallpaperArrangement.Duplicate;
        var clock = new ManualTimeProvider();
        var data = Data("partial");
        var spare = Data("spare");
        var resolved = new List<string>();
        var failed = TestDataBuilder.CreateWpPlayer(data, Display(1));
        failed.Setup(player => player.ShowAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
        _factory.Setup(factory => factory.CreatePlayer(data, Display(1), false)).Returns(failed.Object);
        using var loop = MockFactory.CreateLoopMode(new() { Id = "partial", WallpaperUids = [data.WallpaperUid, spare.WallpaperUid] },
            (uid, _) => {
                resolved.Add(uid);
                return Task.FromResult<IWpPlayerData?>(uid == data.WallpaperUid ? data : spare);
            }, clock);
        _loopModeFactory.Setup(factory => factory.CreateAsync("partial", It.IsAny<CancellationToken>())).ReturnsAsync(loop);

        Assert.IsFalse((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("partial", 10), Display(0))).IsFinished);

        Assert.AreSame(loop, _sut.GetPlayMode<IWallpaperLoopMode>(Display(1)));
        Assert.IsTrue(loop.State.IsActive);
        Assert.IsTrue(loop.State.IsPaused);
        Assert.IsTrue(loop.State.HasError);
        Assert.AreEqual(data.WallpaperUid, loop.State.WallpaperUid);
        CollectionAssert.AreEqual(new[] { data.WallpaperUid }, resolved, "Partial success must retain the healthy player without selecting another member.");
        Assert.AreEqual(Display(0).DeviceId, _sut.Wallpapers.Single().Monitor!.DeviceId);
        failed.Verify(player => player.Close(), Times.Once);
        clock.Advance(TimeSpan.FromDays(1));
        Assert.AreEqual(0, clock.ActiveTimers);
        Assert.HasCount(1, _players);
        Assert.IsTrue(await loop.StopLoopAsync());
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(0)));
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task TypedModeLookup_RespectsSharedTargetsCapabilitiesAndLifetime(WallpaperArrangement arrangement) {
        _arrangement = arrangement;
        using var loop = await StartScheduledLoopAsync(new());
        Assert.AreSame(loop, _sut.GetPlayMode<IWallpaperLoopMode>(Display(0)));
        Assert.AreEqual(arrangement != WallpaperArrangement.Per, ReferenceEquals(loop, _sut.GetPlayMode<IWallpaperLoopMode>(Display(1))));
        Assert.IsNull(_sut.GetPlayMode<IWallpaperLoopMode>(null));
        Assert.IsNull(_sut.GetPlayMode<IWallpaperLoopMode>(new Models.Cores.Monitor { DeviceId = " " }));
        Assert.IsNull(_sut.GetPlayMode<IWallpaperLoopMode>(new Models.Cores.Monitor { DeviceId = "removed" }));
        await ApplyAsync("normal", 0);
        Assert.IsNull(_sut.GetPlayMode<IWallpaperLoopMode>(Display(0)));
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode<IWallpaperPlayMode>(Display(0))!.Mode);
        _sut.Dispose();
        Assert.IsNull(_sut.GetPlayMode<IWallpaperPlayMode>(Display(0)));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task IndependentDisplayLoops_KeepTheirOwnClockPauseAndCloseScope(bool removeDisplay) {
        var firstClock = new ManualTimeProvider();
        using var first = await StartScheduledLoopAsync(firstClock);
        var firstMonitor = Display(0);
        var secondMonitor = Display(1);
        var secondClock = new ManualTimeProvider();
        var items = new[] { Data("other-first"), Data("other-second") };
        using var second = MockFactory.CreateLoopMode(new() { Id = "other", WallpaperUids = items.Select(item => item.WallpaperUid).ToArray() },
            (uid, _) => Task.FromResult(items.FirstOrDefault(item => item.WallpaperUid == uid)), secondClock);
        _loopModeFactory.Setup(factory => factory.CreateAsync("other", It.IsAny<CancellationToken>())).ReturnsAsync(second);
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("other", 20), secondMonitor)).IsFinished);
        await UntilAsync(() => secondClock.ActiveTimers == 1);
        Assert.IsTrue(first.SetPaused(true));
        firstClock.Advance(TimeSpan.FromHours(1));
        secondClock.Advance(TimeSpan.FromSeconds(20));
        await UntilAsync(() => second.State.WallpaperUid == "other-second" && secondClock.ActiveTimers == 1);
        Assert.AreEqual("first", first.State.WallpaperUid);
        Assert.IsFalse(second.State.IsPaused);
        if (removeDisplay) {
            Mock.Get(_settings.Object.Settings).SetupProperty(item => item.SelectedMonitor, firstMonitor);
            _monitors.Object.Monitors.RemoveAt(0);
            _monitors.SetupGet(item => item.PrimaryMonitor).Returns(_monitors.Object.Monitors[0]);
            _monitors.Raise(item => item.MonitorUpdated += null, EventArgs.Empty);
        }
        else _sut.CloseWallpaper(firstMonitor);
        await UntilAsync(() => first.StoppingToken.IsCancellationRequested && firstClock.ActiveTimers == 0);
        Assert.IsFalse(second.StoppingToken.IsCancellationRequested);
        Assert.AreSame(second, _sut.GetPlayMode<IWallpaperLoopMode>(secondMonitor));
        secondClock.Advance(TimeSpan.FromSeconds(20));
        await UntilAsync(() => second.State.WallpaperUid == "other-first");
        Assert.AreEqual(secondMonitor.DeviceId, _sut.Wallpapers.Single().Monitor!.DeviceId);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task ClosingDuringScheduledResolution_CancelsWithoutWaitingForItsLateResult(WallpaperArrangement arrangement) {
        _arrangement = arrangement;
        var clock = new ManualTimeProvider();
        var first = Data("first");
        var second = Data("second");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<IWpPlayerData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var loop = MockFactory.CreateLoopMode(new() { Id = "closing", WallpaperUids = ["first", "second"] },
            (uid, _) => uid == "first" ? Task.FromResult<IWpPlayerData?>(first) : Delayed(), clock);
        Task<IWpPlayerData?> Delayed() { entered.TrySetResult(); return late.Task; }
        _loopModeFactory.Setup(factory => factory.CreateAsync("closing", It.IsAny<CancellationToken>())).ReturnsAsync(loop);
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("closing", 10), Display(0))).IsFinished);
        await UntilAsync(() => clock.ActiveTimers == 1);
        clock.Advance(TimeSpan.FromSeconds(10));
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            _sut.CloseWallpaper(Display(0));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(Data("replacement")), Display(0), timeout.Token)).IsFinished);
            Assert.IsTrue(loop.StoppingToken.IsCancellationRequested);
            Assert.IsFalse(late.Task.IsCompleted, "播放器锁必须在旧解析器返回前释放");
            late.SetResult(second);
            await UntilAsync(() => clock.ActiveTimers == 0);
            Assert.IsTrue(_sut.Wallpapers.All(player => player.Data.WallpaperUid == "replacement"));
            Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(0)));
        }
        finally { late.TrySetResult(second); }
    }

    [TestMethod]
    public async Task CancellingStopWhileAnotherOperationOwnsThePlayerLock_PreservesTheLoopForRetry() {
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        var data = Data("other-display");
        var pendingPlayer = TestDataBuilder.CreateWpPlayer(data, Display(1));
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pendingPlayer.Setup(player => player.ShowAsync(It.IsAny<CancellationToken>())).Returns(release.Task);
        _factory.Setup(factory => factory.CreatePlayer(data, Display(1), false)).Returns(pendingPlayer.Object);
        var loading = _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), Display(1));
        try {
            using var cancellation = new CancellationTokenSource();
            var stop = loop.StopLoopAsync(cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => stop.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreSame(loop, _sut.GetPlayMode<IWallpaperLoopMode>(Display(0)));
            Assert.IsFalse(loop.StoppingToken.IsCancellationRequested);
            release.SetResult(true);
            Assert.IsTrue((await loading.WaitAsync(TimeSpan.FromSeconds(5))).IsFinished);
            var current = _sut.Wallpapers.Single(player => player.Monitor!.DeviceId == Display(0).DeviceId);
            Assert.IsTrue(await loop.StopLoopAsync());
            Assert.AreSame(current, _sut.Wallpapers.Single(player => player.Monitor!.DeviceId == Display(0).DeviceId));
            Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(0)));
        }
        finally { release.TrySetResult(true); await loading.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    public async Task FailedCompletionFactory_PreservesTheLoopAndPlayers_AndAllowsRetry() {
        _sut.Dispose();
        var factory = new Mock<IWallpaperPlayModeFactory>();
        var original = MockFactory.CreatePlayModeFactory(_loopModeFactory.Object);
        bool fail = false;
        factory.Setup(item => item.CreateAsync(It.IsAny<WallpaperModeRequest>(), It.IsAny<CancellationToken>()))
            .Returns((WallpaperModeRequest request, CancellationToken token) => fail && request is WallpaperModeRequest.Normal
                ? Task.FromException<IWallpaperPlayMode>(new IOException("Normal factory unavailable")) : original.CreateAsync(request, token));
        _sut = new WallpaperControl(factory.Object, _settings.Object, _monitors.Object, _factory.Object,
            MockFactory.CreateDesktopService(workerWValid: false).Object, _jobs.Object);
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        var players = _sut.Wallpapers.ToArray();
        fail = true;
        await Assert.ThrowsExactlyAsync<IOException>(() => loop.StopLoopAsync());
        Assert.AreSame(loop, _sut.GetPlayMode<IWallpaperLoopMode>(Display(0)));
        CollectionAssert.AreEqual(players, _sut.Wallpapers.ToArray());
        Assert.IsFalse(loop.StoppingToken.IsCancellationRequested);
        Assert.IsTrue(await loop.NextAsync());
        Assert.AreEqual("second", loop.State.WallpaperUid);
        fail = false;
        Assert.IsTrue(await loop.StopLoopAsync());
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(0)));
        await UntilAsync(() => clock.ActiveTimers == 0);
    }

    [TestMethod]
    public async Task CompletingAPlayerlessLoop_RemovesTheModeWithoutCreatingAnotherPlayer() {
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        var player = _sut.Wallpapers.Single();
        player.Closing?.Invoke(player, EventArgs.Empty);
        Assert.IsEmpty(_sut.Wallpapers);
        Assert.AreSame(loop, _sut.GetPlayMode<IWallpaperLoopMode>(Display(0)));
        Assert.IsTrue(await loop.StopLoopAsync());
        Assert.IsNull(_sut.GetPlayMode<IWallpaperPlayMode>(Display(0)));
        Assert.HasCount(1, _players);
        Assert.IsTrue(loop.StoppingToken.IsCancellationRequested);
        await UntilAsync(() => clock.ActiveTimers == 0);
    }

    [TestMethod]
    public async Task ThrowingStateAndErrorObservers_CannotTerminateTheLoopScheduler() {
        var clock = new ManualTimeProvider();
        var first = Data("first");
        var second = Data("second");
        using var loop = await StartScheduledLoopAsync(clock, [first, second]);
        int errors = 0;
        _sut.PlayModeChanged += (_, _) => throw new InvalidOperationException("UI subscriber failed");
        _sut.WallpaperError += (_, _) => { Interlocked.Increment(ref errors); throw new InvalidOperationException("Error subscriber failed"); };
        File.Delete(first.FilePath); File.Delete(second.FilePath);
        clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => loop.State.HasError && clock.ActiveTimers == 0 && errors == 1);
        File.WriteAllBytes(first.FilePath, [1]); File.WriteAllBytes(second.FilePath, [1]);
        Assert.IsTrue(loop.SetPaused(false));
        await UntilAsync(() => clock.ActiveTimers == 1);
        clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => loop.State.WallpaperUid == "second");
        Assert.IsFalse(loop.State.HasError);
        Assert.IsFalse(loop.State.IsPaused);
        Assert.AreEqual(1, errors);
    }
}
