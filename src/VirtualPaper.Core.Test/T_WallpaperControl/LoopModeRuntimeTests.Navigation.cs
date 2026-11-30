using Moq;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class LoopModeRuntimeTests {
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PreviousAfterLosingTheCurrentPlayer_RestoresTheLastAppliedWallpaper(bool random) {
        await StartAsync();
        await _loop.SetRandomAsync(random);
        _context.Setup(host => host.ApplyAsync(It.IsAny<Func<CancellationToken, Task<WallpaperPlayRequest?>>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Func<CancellationToken, Task<WallpaperPlayRequest?>> prepare, CancellationToken token) => {
                await prepare(token);
                return new WallpaperModeApplyResult(false, string.Empty);
            });
        Assert.IsFalse(await _loop.NextAsync());
        Assert.AreEqual(string.Empty, _loop.State.WallpaperUid);
        Assert.IsTrue(_loop.State.CanGoPrevious);
        UseSuccessfulApply();
        Assert.IsTrue(await _loop.PreviousAsync());
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.IsTrue(_loop.State.IsPaused);
    }

    [TestMethod]
    public async Task FailedSequentialSwitch_PreviousStartsFromTheActuallyDisplayedWallpaper() {
        await StartAsync();
        Assert.IsTrue(await _loop.NextAsync());
        _context.Setup(host => host.ApplyAsync(It.IsAny<Func<CancellationToken, Task<WallpaperPlayRequest?>>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Func<CancellationToken, Task<WallpaperPlayRequest?>> prepare, CancellationToken token) => {
                await prepare(token);
                return new WallpaperModeApplyResult(false, "second");
            });
        Assert.IsFalse(await _loop.NextAsync());
        Assert.AreEqual("second", _loop.State.WallpaperUid);
        UseSuccessfulApply();
        Assert.IsTrue(await _loop.PreviousAsync());
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.IsTrue(_loop.State.IsPaused);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StoppedOrDisposedMode_CannotChangeOrderOrNavigateBack(bool dispose) {
        await StartAsync();
        if (dispose) _loop.Dispose(); else _loop.Stop();
        Assert.IsFalse(await _loop.PreviousAsync());
        Assert.IsFalse(await _loop.SetRandomAsync(true));
        Assert.IsFalse(_loop.State.IsRandom);
        Assert.IsFalse(_loop.State.CanGoPrevious);
        Assert.AreEqual("first", _loop.State.WallpaperUid);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PreviousSequential_WrapsAndSkipsMissingMembers_WithoutChangingPause(bool paused) {
        await StartAsync();
        if (paused) Assert.IsTrue(_loop.SetPaused(true));
        Assert.IsTrue(_loop.State.CanGoPrevious);
        Assert.IsTrue(await _loop.PreviousAsync());
        Assert.AreEqual("third", _loop.State.WallpaperUid);
        File.Delete(_items[1].FilePath);
        Assert.IsTrue(await _loop.PreviousAsync());
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.AreEqual(paused, _loop.State.IsPaused);
        Assert.IsFalse(_loop.State.HasError);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RandomPrevious_ReplaysActualHistory_AndNextMovesForwardBeforeDrawingAgain(bool paused) {
        await StartAsync();
        if (paused) Assert.IsTrue(_loop.SetPaused(true));
        Assert.IsTrue(await _loop.SetRandomAsync(true));
        Assert.IsFalse(_loop.State.CanGoPrevious);
        Assert.IsTrue(await _loop.NextAsync());
        string second = _loop.State.WallpaperUid;
        Assert.AreNotEqual("first", second);
        Assert.IsTrue(await _loop.NextAsync());
        string third = _loop.State.WallpaperUid;
        Assert.AreNotEqual(second, third);
        Assert.IsTrue(await _loop.PreviousAsync());
        Assert.AreEqual(second, _loop.State.WallpaperUid);
        Assert.IsTrue(await _loop.PreviousAsync());
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.IsFalse(_loop.State.CanGoPrevious);
        Assert.IsFalse(await _loop.PreviousAsync());
        Assert.IsTrue(await _loop.NextAsync());
        Assert.AreEqual(second, _loop.State.WallpaperUid);
        Assert.IsTrue(await _loop.NextAsync());
        Assert.AreEqual(third, _loop.State.WallpaperUid);
        Assert.AreEqual(paused, _loop.State.IsPaused);
        Assert.IsTrue(_loop.State.IsRandom);
    }

    [TestMethod]
    public async Task RandomSelection_KeepsTheCurrentWallpaperWhenEveryOtherMemberIsMissing() {
        await StartAsync();
        File.Delete(_items[1].FilePath);
        File.Delete(_items[2].FilePath);
        Assert.IsTrue(await _loop.SetRandomAsync(true));
        Assert.IsTrue(await _loop.NextAsync());
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.IsFalse(_loop.State.HasError);
        Assert.IsFalse(_loop.State.CanGoPrevious);
    }

    [TestMethod]
    public async Task RandomPrevious_SkipsDeletedHistoryEntries() {
        await StartAsync();
        Assert.IsTrue(await _loop.NextAsync());
        string middle = _loop.State.WallpaperUid;
        Assert.IsTrue(await _loop.NextAsync());
        await _loop.SetRandomAsync(true);
        File.Delete(_items.Single(item => item.WallpaperUid == middle).FilePath);
        Assert.IsTrue(await _loop.PreviousAsync());
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.IsFalse(_loop.State.CanGoPrevious);
        Assert.IsFalse(_loop.State.HasError);
    }

    [TestMethod]
    public async Task FailedApply_DoesNotInventAnEntryInThePlaybackHistory() {
        await StartAsync();
        await _loop.SetRandomAsync(true);
        _context.Setup(host => host.ApplyAsync(It.IsAny<Func<CancellationToken, Task<WallpaperPlayRequest?>>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Func<CancellationToken, Task<WallpaperPlayRequest?>> prepare, CancellationToken token) => {
                await prepare(token);
                return new WallpaperModeApplyResult(false, "first");
            });
        Assert.IsFalse(await _loop.NextAsync());
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.IsFalse(_loop.State.CanGoPrevious);
        Assert.IsTrue(_loop.State.HasError);
        UseSuccessfulApply();
        Assert.IsTrue(await _loop.NextAsync());
        Assert.IsTrue(_loop.State.CanGoPrevious);
        Assert.IsTrue(await _loop.PreviousAsync());
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.IsTrue(_loop.State.IsPaused);
    }

    [TestMethod]
    public async Task CancelledPrevious_KeepsHistoryPosition_AndIgnoresTheLateResolution() {
        await StartAsync();
        await _loop.SetRandomAsync(true);
        await _loop.NextAsync();
        string current = _loop.State.WallpaperUid;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolved = new TaskCompletionSource<IWpPlayerData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _resolve = (_, _) => { entered.TrySetResult(); return resolved.Task; };
        using var cancellation = new CancellationTokenSource();
        var previous = _loop.PreviousAsync(cancellation.Token);
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => previous);
            Assert.AreEqual(current, _loop.State.WallpaperUid);
            Assert.IsTrue(_loop.State.CanGoPrevious);
            Assert.IsFalse(_loop.State.HasError);
        }
        finally { resolved.TrySetResult(_items[0]); }
        _resolve = (uid, _) => Task.FromResult<IWpPlayerData?>(_items.Single(item => item.WallpaperUid == uid));
        Assert.IsTrue(await _loop.PreviousAsync());
        Assert.AreEqual("first", _loop.State.WallpaperUid);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ChangingRandomOrder_WaitsForTheCurrentSwitch_AndCanBeCancelledIndependently(bool cancel) {
        await StartAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolved = new TaskCompletionSource<IWpPlayerData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _resolve = (_, _) => { entered.TrySetResult(); return resolved.Task; };
        var next = _loop.NextAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        var change = _loop.SetRandomAsync(true, cancellation.Token);
        try {
            Assert.IsFalse(change.IsCompleted);
            Assert.IsFalse(_loop.State.IsRandom);
            if (cancel) {
                cancellation.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(() => change);
            }
        }
        finally { resolved.TrySetResult(_items[1]); }
        Assert.IsTrue(await next);
        if (!cancel) Assert.IsTrue(await change);
        Assert.AreEqual(!cancel, _loop.State.IsRandom);
        Assert.AreEqual("second", _loop.State.WallpaperUid);
    }

    [TestMethod]
    public async Task RandomHistory_IsBounded_WhileRetainingTheRecentPlaybackOrder() {
        await StartAsync();
        await _loop.SetRandomAsync(true);
        var played = new List<string> { "first" };
        for (int index = 0; index < 260; index++) {
            Assert.IsTrue(await _loop.NextAsync());
            Assert.AreNotEqual(played[^1], _loop.State.WallpaperUid);
            played.Add(_loop.State.WallpaperUid);
        }
        for (int offset = 1; offset < 256; offset++) {
            Assert.IsTrue(await _loop.PreviousAsync());
            Assert.AreEqual(played[played.Count - offset - 1], _loop.State.WallpaperUid);
        }
        Assert.IsFalse(_loop.State.CanGoPrevious);
        Assert.IsFalse(await _loop.PreviousAsync());
    }

    [TestMethod]
    public async Task RandomOrderChange_RetainsTheCurrentWallpaper_AndRestartsTheFullInterval() {
        await StartAsync();
        _clock.Advance(TimeSpan.FromSeconds(4));
        await _loop.SetRandomAsync(true);
        var due = _clock.GetUtcNow().AddSeconds(10);
        await UntilAsync(() => _clock.ActiveTimers == 1 && _clock.NextDue == due);
        _clock.Advance(TimeSpan.FromSeconds(9));
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await UntilAsync(() => _loop.State.WallpaperUid != "first");
        Assert.IsFalse(_loop.State.IsPaused);
    }

    [TestMethod]
    public async Task MissingPreviousHistory_DoesNotPauseOrResetTheCurrentTimer() {
        await StartAsync();
        await _loop.SetRandomAsync(true);
        await _loop.NextAsync();
        string current = _loop.State.WallpaperUid;
        await UntilAsync(() => _clock.ActiveTimers == 1);
        var due = _clock.NextDue;
        File.Delete(_items[0].FilePath);
        Assert.IsFalse(await _loop.PreviousAsync());
        Assert.AreEqual(current, _loop.State.WallpaperUid);
        Assert.IsFalse(_loop.State.IsPaused);
        Assert.IsFalse(_loop.State.HasError);
        Assert.AreEqual(due, _clock.NextDue);
    }
}
