using Moq;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class LoopModeRuntimeTests {
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RestoreEvent_IsSubscribedOnce_AndDetachedOnStopOrDispose(bool dispose) {
        await StartAsync();
        _loop.Initialize(_context.Object, new(true, "first"));
        _context.VerifyAdd(host => host.PlayerRestoreCompleted += It.IsAny<EventHandler>(), Times.Once);
        if (dispose) _loop.Dispose(); else _loop.Stop();
        await _running!.WaitAsync(TimeSpan.FromSeconds(5));
        _loop.Dispose();
        _loop.Stop();
        _context.VerifyRemove(host => host.PlayerRestoreCompleted -= It.IsAny<EventHandler>(), Times.Once);
        _context.Raise(host => host.PlayerRestoreCompleted += null, EventArgs.Empty);
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.AreEqual(0, _clock.ActiveTimers);
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.IsFalse(_loop.State.IsActive);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RestoreEvent_PreservesPausedAndFailedState_WithoutStartingAnotherTimer(bool failed) {
        await StartAsync(initialSuccess: !failed);
        if (!failed) Assert.IsTrue(_loop.SetPaused(true));
        await UntilAsync(() => _clock.ActiveTimers == 0);
        var before = _loop.State;
        _clock.Advance(TimeSpan.FromHours(1));
        _context.Raise(host => host.PlayerRestoreCompleted += null, EventArgs.Empty);
        Assert.AreEqual(before, _loop.State);
        Assert.AreEqual(0, _clock.ActiveTimers);
        Assert.IsTrue(_loop.SetPaused(false));
        var due = _clock.GetUtcNow().AddSeconds(10);
        await UntilAsync(() => _clock.ActiveTimers == 1 && _clock.NextDue == due);
        _clock.Advance(TimeSpan.FromSeconds(9));
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await UntilAsync(() => _loop.State.WallpaperUid == "second");
    }

    [TestMethod]
    public async Task ReplacingContext_DetachesTheOldSubscription_AndRejectsItsAlreadyCapturedCallback() {
        EventHandler? captured = null;
        _context.SetupAdd(host => host.PlayerRestoreCompleted += It.IsAny<EventHandler>()).Callback<EventHandler>(handler => captured = handler);
        await StartAsync();
        Assert.IsNotNull(captured);
        _clock.Advance(TimeSpan.FromSeconds(4));
        var replacement = new Mock<IWallpaperPlayModeContext>();
        replacement.Setup(host => host.ApplyAsync(It.IsAny<Func<CancellationToken, Task<WallpaperPlayRequest?>>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Func<CancellationToken, Task<WallpaperPlayRequest?>> prepare, CancellationToken token) => {
                var request = await prepare(token);
                return request.HasValue ? new WallpaperModeApplyResult(true, request.Value.Data.WallpaperUid) : (WallpaperModeApplyResult?)null;
            });
        _loop.Initialize(replacement.Object, new(true, "first"));
        _context.VerifyRemove(host => host.PlayerRestoreCompleted -= It.IsAny<EventHandler>(), Times.Once);
        replacement.VerifyAdd(host => host.PlayerRestoreCompleted += It.IsAny<EventHandler>(), Times.Once);
        var due = _clock.GetUtcNow().AddSeconds(10);
        await UntilAsync(() => _clock.ActiveTimers == 1 && _clock.NextDue == due);
        _clock.Advance(TimeSpan.FromSeconds(2));
        // 发布方可能已截取委托快照；退订后迟到的旧回调也不能推迟当前上下文的计时
        captured(_context.Object, EventArgs.Empty);
        _clock.Advance(TimeSpan.FromSeconds(8));
        await UntilAsync(() => _loop.State.WallpaperUid == "second");
        _loop.Stop();
        await _running!.WaitAsync(TimeSpan.FromSeconds(5));
        replacement.VerifyRemove(host => host.PlayerRestoreCompleted -= It.IsAny<EventHandler>(), Times.Once);
    }
}
