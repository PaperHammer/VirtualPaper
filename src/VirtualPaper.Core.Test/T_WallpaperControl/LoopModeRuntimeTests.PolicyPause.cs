using Moq;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class LoopModeRuntimeTests {
    [TestMethod]
    public async Task PolicyPause_StopsTheTimer_AndResumeWaitsAFullInterval() {
        await StartAsync();
        _clock.Advance(TimeSpan.FromSeconds(4));
        SetPolicyPaused(true);
        await UntilAsync(() => _clock.ActiveTimers == 0);
        Assert.IsTrue(_loop.State.IsPolicyPaused);
        Assert.IsFalse(_loop.State.IsPaused);
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.AreEqual("first", _loop.State.WallpaperUid);

        SetPolicyPaused(false);
        var due = _clock.GetUtcNow().AddSeconds(10);
        await UntilAsync(() => _clock.ActiveTimers == 1 && _clock.NextDue == due);
        _clock.Advance(TimeSpan.FromSeconds(9));
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await UntilAsync(() => _loop.State.WallpaperUid == "second");
    }

    [TestMethod]
    public async Task InitialPolicyPause_PreventsTheFirstTimer_AndRepeatedNotificationsDoNotResetIt() {
        _context.SetupGet(host => host.IsPlaybackPaused).Returns(true);
        var first = await _loop.GetWallpaperAsync();
        _loop.Initialize(_context.Object, new(true, first.Data.WallpaperUid));
        _running = _loop.RunAsync();
        Assert.AreEqual(0, _clock.ActiveTimers);
        _clock.Advance(TimeSpan.FromHours(1));
        SetPolicyPaused(false);
        var due = _clock.GetUtcNow().AddSeconds(10);
        await UntilAsync(() => _clock.ActiveTimers == 1 && _clock.NextDue == due);
        _clock.Advance(TimeSpan.FromSeconds(4));
        SetPolicyPaused(false);
        Assert.AreEqual(due, _clock.NextDue);
        _clock.Advance(TimeSpan.FromSeconds(6));
        await UntilAsync(() => _loop.State.WallpaperUid == "second");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PolicyResume_PreservesManualOrFailurePause(bool failed) {
        await StartAsync(initialSuccess: !failed);
        if (!failed) Assert.IsTrue(_loop.SetPaused(true));
        await UntilAsync(() => _clock.ActiveTimers == 0);
        SetPolicyPaused(true);
        SetPolicyPaused(false);
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.IsTrue(_loop.State.IsPaused);
        Assert.AreEqual(failed, _loop.State.HasError);
        Assert.IsFalse(_loop.State.IsPolicyPaused);
        Assert.AreEqual(0, _clock.ActiveTimers);
        Assert.IsTrue(_loop.SetPaused(false));
        await UntilAsync(() => _clock.ActiveTimers == 1);
        _clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => _loop.State.WallpaperUid == "second");
    }

    [TestMethod]
    public async Task ManualResumeAndNext_CannotResumeThePolicyBlockedTimer() {
        await StartAsync();
        SetPolicyPaused(true);
        await UntilAsync(() => _clock.ActiveTimers == 0);
        Assert.IsTrue(_loop.SetPaused(true));
        Assert.IsTrue(_loop.SetPaused(false));
        Assert.IsTrue(await _loop.NextAsync());
        Assert.AreEqual("second", _loop.State.WallpaperUid);
        Assert.IsTrue(_loop.State.IsPolicyPaused);
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.AreEqual("second", _loop.State.WallpaperUid);
        Assert.AreEqual(0, _clock.ActiveTimers);
        SetPolicyPaused(false);
        await UntilAsync(() => _clock.ActiveTimers == 1);
        _clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => _loop.State.WallpaperUid == "third");
    }

    [TestMethod]
    public async Task PolicyPause_InvalidatesATickAlreadyWaitingForThePlayerLock() {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var settled = new TaskCompletionSource<WallpaperPlayRequest?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Setup(host => host.ApplyAsync(It.IsAny<Func<CancellationToken, Task<WallpaperPlayRequest?>>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Func<CancellationToken, Task<WallpaperPlayRequest?>> prepare, CancellationToken token) => {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
                var request = await prepare(token);
                settled.TrySetResult(request);
                return request.HasValue ? new WallpaperModeApplyResult(true, request.Value.Data.WallpaperUid) : (WallpaperModeApplyResult?)null;
            });
        await StartAsync();
        _clock.Advance(TimeSpan.FromSeconds(10));
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            SetPolicyPaused(true);
            release.SetResult();
            Assert.IsNull(await settled.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreEqual("first", _loop.State.WallpaperUid);
            Assert.IsFalse(_loop.State.HasError);
        }
        finally { release.TrySetResult(); }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task PauseDuringScheduledResolution_DoesNotApplyOrConsumeTheCandidate(bool policy, bool resumeBeforeResolution) {
        await StartAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IWpPlayerData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var settled = new TaskCompletionSource<WallpaperPlayRequest?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolve = _resolve;
        _resolve = (_, _) => { entered.TrySetResult(); return release.Task; };
        _context.Setup(host => host.ApplyAsync(It.IsAny<Func<CancellationToken, Task<WallpaperPlayRequest?>>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Func<CancellationToken, Task<WallpaperPlayRequest?>> prepare, CancellationToken token) => {
                var request = await prepare(token);
                settled.TrySetResult(request);
                return request.HasValue ? new WallpaperModeApplyResult(true, request.Value.Data.WallpaperUid) : (WallpaperModeApplyResult?)null;
            });
        _clock.Advance(TimeSpan.FromSeconds(10));
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (policy) SetPolicyPaused(true); else Assert.IsTrue(_loop.SetPaused(true));
            // 即使读取完成前已恢复，旧轮次也不能抢先切换或推进候选位置
            if (resumeBeforeResolution) {
                if (policy) SetPolicyPaused(false); else Assert.IsTrue(_loop.SetPaused(false));
            }
            release.SetResult(_items[1]);
            Assert.IsNull(await settled.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreEqual("first", _loop.State.WallpaperUid);
            Assert.IsFalse(_loop.State.HasError);
        }
        finally { release.TrySetResult(_items[1]); _resolve = resolve; }
        UseSuccessfulApply();
        if (!resumeBeforeResolution) {
            if (policy) SetPolicyPaused(false); else Assert.IsTrue(_loop.SetPaused(false));
        }
        var due = _clock.GetUtcNow().AddSeconds(10);
        await UntilAsync(() => _clock.ActiveTimers == 1 && _clock.NextDue == due);
        _clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => _loop.State.WallpaperUid == "second");
    }

    [TestMethod]
    public async Task ScheduledResolutionWithoutAvailableItems_PausesOnce_AndCanRecoverAfterRepair() {
        await StartAsync();
        var resolve = _resolve;
        int reads = 0;
        var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Setup(host => host.NotifyChanged(It.Is<Exception>(error => error is InvalidOperationException)))
            .Callback(() => reported.TrySetResult());
        _resolve = (_, _) => { reads++; return Task.FromResult<IWpPlayerData?>(null); };
        _clock.Advance(TimeSpan.FromSeconds(10));
        await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await UntilAsync(() => _loop.State.HasError && _clock.ActiveTimers == 0);
        Assert.IsTrue(_loop.State.IsPaused);
        Assert.IsFalse(_loop.State.IsPolicyPaused);
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.AreEqual(_items.Length, reads);
        _context.Verify(host => host.NotifyChanged(It.Is<Exception>(error => error is InvalidOperationException)), Times.Once);

        _clock.Advance(TimeSpan.FromHours(1));
        Assert.AreEqual(_items.Length, reads);
        _resolve = resolve;
        Assert.IsTrue(_loop.SetPaused(false));
        await UntilAsync(() => _clock.ActiveTimers == 1);
        _clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => _loop.State.WallpaperUid == "second");
        Assert.IsFalse(_loop.State.HasError);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PolicySubscriptions_AreDetachedOnStopOrDispose_AndLateCallbacksAreIgnored(bool dispose) {
        EventHandler? captured = null;
        _context.SetupAdd(host => host.PlaybackStateChanged += It.IsAny<EventHandler>()).Callback<EventHandler>(handler => captured = handler);
        await StartAsync();
        _loop.Initialize(_context.Object, new(true, "first"));
        _context.VerifyAdd(host => host.PlaybackStateChanged += It.IsAny<EventHandler>(), Times.Once);
        Assert.IsNotNull(captured);
        if (dispose) _loop.Dispose(); else _loop.Stop();
        await _running!.WaitAsync(TimeSpan.FromSeconds(5));
        _context.VerifyRemove(host => host.PlaybackStateChanged -= It.IsAny<EventHandler>(), Times.Once);
        _context.SetupGet(host => host.IsPlaybackPaused).Returns(true);
        captured(_context.Object, EventArgs.Empty);
        Assert.IsFalse(_loop.State.IsPolicyPaused);
        Assert.AreEqual(0, _clock.ActiveTimers);
    }

    [TestMethod]
    public async Task ReplacingContext_RejectsTheOldPolicyCallbackAndReadsTheNewState() {
        EventHandler? captured = null;
        _context.SetupAdd(host => host.PlaybackStateChanged += It.IsAny<EventHandler>()).Callback<EventHandler>(handler => captured = handler);
        await StartAsync();
        var replacement = new Mock<IWallpaperPlayModeContext>();
        replacement.SetupGet(host => host.IsPlaybackPaused).Returns(true);
        _loop.Initialize(replacement.Object, new(true, "first"));
        await UntilAsync(() => _clock.ActiveTimers == 0);
        _context.VerifyRemove(host => host.PlaybackStateChanged -= It.IsAny<EventHandler>(), Times.Once);
        Assert.IsNotNull(captured);
        captured(_context.Object, EventArgs.Empty);
        Assert.IsTrue(_loop.State.IsPolicyPaused);
        Assert.AreEqual(0, _clock.ActiveTimers);
        _loop.Stop();
        await _running!.WaitAsync(TimeSpan.FromSeconds(5));
        replacement.VerifyRemove(host => host.PlaybackStateChanged -= It.IsAny<EventHandler>(), Times.Once);
    }

    private void SetPolicyPaused(bool paused) {
        _context.SetupGet(host => host.IsPlaybackPaused).Returns(paused);
        _context.Raise(host => host.PlaybackStateChanged += null, EventArgs.Empty);
    }
}
