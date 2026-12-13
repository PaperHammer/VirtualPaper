using VirtualPaper.Core.Test.Infrastructure;
using System.IO;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class LoopModeRuntimeTests {
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task GroupChangeDuringResolution_UsesOneSnapshotAndRefreshesOnTheNextSelection(bool multipleSaves) {
        UseEditableGroup();
        await StartAsync();
        Assert.IsTrue(_loop.SetPaused(true));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IWpPlayerData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _resolve = (uid, _) => {
            if (uid != "second") return Task.FromResult<IWpPlayerData?>(_items.Single(item => item.WallpaperUid == uid));
            entered.TrySetResult();
            return release.Task;
        };
        var selecting = _loop.NextAsync();
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            _latestGroup = _latestGroup! with { WallpaperUids = ["third"] };
            if (multipleSaves) _latestGroup = _latestGroup with { WallpaperUids = ["first"] };
            release.SetResult(_items[1]);
            Assert.IsTrue(await selecting.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreEqual("second", _loop.State.WallpaperUid);
            Assert.IsTrue(await _loop.NextAsync());
            Assert.AreEqual(multipleSaves ? "first" : "third", _loop.State.WallpaperUid);
            Assert.IsFalse(await _loop.PreviousAsync());
            Assert.IsTrue(_loop.State.IsPaused);
            Assert.IsFalse(_loop.State.HasError);
        }
        finally { release.TrySetResult(_items[1]); await selecting.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    public async Task CancelledGroupRead_CannotOverwriteANewerSelectionWhenItCompletesLate() {
        UseEditableGroup();
        await StartAsync();
        Assert.IsTrue(_loop.SetPaused(true));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<WallpaperLoopGroup?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldGroup = _latestGroup;
        _readEditableGroup = _ => { entered.TrySetResult(); return release.Task; };
        using var cancellation = new CancellationTokenSource();
        var selecting = _loop.NextAsync(cancellation.Token);
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => selecting.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreEqual("first", _loop.State.WallpaperUid);
            Assert.IsFalse(_loop.State.HasError);
            _readEditableGroup = null;
            _latestGroup = oldGroup! with { WallpaperUids = ["third"] };
            Assert.IsTrue(await _loop.NextAsync());
            release.SetResult(oldGroup);
            Assert.IsTrue(await _loop.NextAsync());
            Assert.AreEqual("third", _loop.State.WallpaperUid);
            Assert.IsTrue(_loop.State.IsPaused);
        }
        finally { release.TrySetResult(oldGroup); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task GroupChange_RemapsRandomHistoryAndExcludesDisabledItems(bool removeCurrent) {
        UseEditableGroup();
        await StartAsync();
        Assert.IsTrue(_loop.SetPaused(true));
        Assert.IsTrue(await _loop.NextAsync());
        if (!removeCurrent) Assert.IsTrue(await _loop.NextAsync());
        Assert.IsTrue(await _loop.SetRandomAsync(true));
        // 删除历史中的 second，或禁用当前正显示的 second；仍有效的 first/third 保持可导航
        _latestGroup = _latestGroup! with { WallpaperUids = ["third", "second", "first"], DisabledWallpaperUids = ["second"] };

        Assert.IsTrue(await _loop.PreviousAsync());
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.IsTrue(await _loop.NextAsync());
        Assert.AreEqual("third", _loop.State.WallpaperUid);
        Assert.IsTrue(_loop.State.IsPaused);
        Assert.IsTrue(_loop.State.IsRandom);
        Assert.IsFalse(_loop.State.HasError);
    }

    [TestMethod]
    [DataRow("empty")]
    [DataRow("disabled")]
    [DataRow("deleted")]
    [DataRow("unreadable")]
    [DataRow("identity")]
    public async Task UnusableEditedGroup_PausesWithoutLosingCurrentWallpaper_AndCanRecover(string change) {
        UseEditableGroup();
        await StartAsync();
        var original = _latestGroup!;
        if (change == "unreadable")
            _readEditableGroup = _ => Task.FromException<WallpaperLoopGroup?>(new IOException("Group is unavailable."));
        else _latestGroup = change switch {
            "empty" => original with { WallpaperUids = [] },
            "disabled" => original with { DisabledWallpaperUids = original.WallpaperUids },
            "identity" => original with { Id = "another-group" },
            _ => null
        };

        Assert.IsFalse(await _loop.NextAsync());
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.IsTrue(_loop.State.IsPaused);
        Assert.IsTrue(_loop.State.HasError);
        _readEditableGroup = null;
        _latestGroup = original with { WallpaperUids = ["third"] };
        Assert.IsTrue(await _loop.NextAsync());
        Assert.AreEqual("third", _loop.State.WallpaperUid);
        Assert.IsTrue(_loop.State.IsPaused);
        Assert.IsFalse(_loop.State.HasError);
    }

    [TestMethod]
    public async Task TimedSelection_ReadsEditedGroupAtTheExistingDeadline() {
        UseEditableGroup();
        await StartAsync();
        var deadline = _clock.NextDue;
        _latestGroup = _latestGroup! with { WallpaperUids = ["first", "third"] };
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.AreEqual(deadline, _clock.NextDue);
        _clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => _loop.State.WallpaperUid == "third" && _clock.ActiveTimers == 1);
        Assert.AreEqual(_clock.GetUtcNow().AddSeconds(10), _clock.NextDue);
        Assert.IsFalse(_loop.State.IsPaused);
    }

    private void UseEditableGroup() {
        _loop.Dispose();
        _latestGroup = new() { Id = "group", Name = "Editable", WallpaperUids = _items.Select(item => item.WallpaperUid).ToArray() };
        _loop = MockFactory.CreateLoopMode(_latestGroup, (uid, token) => _resolve(uid, token), _clock,
            token => _readEditableGroup?.Invoke(token) ?? Task.FromResult<WallpaperLoopGroup?>(_latestGroup));
        _loop.SetInterval(10);
    }

    private WallpaperLoopGroup? _latestGroup;
    private Func<CancellationToken, Task<WallpaperLoopGroup?>>? _readEditableGroup;
}
