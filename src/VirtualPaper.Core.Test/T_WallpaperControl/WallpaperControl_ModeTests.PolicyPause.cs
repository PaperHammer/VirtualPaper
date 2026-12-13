using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_ModeTests {
    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task PlaybackPolicy_PausesTheModeTimer_AndResumeWaitsAFullInterval(WallpaperArrangement arrangement) {
        _arrangement = arrangement;
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        clock.Advance(TimeSpan.FromSeconds(4));
        _sut.ApplyPlaybackStates([new(null, IsPaused: true)]);
        Assert.IsTrue(loop.State.IsPolicyPaused);
        Assert.IsFalse(loop.State.IsPaused);
        await UntilAsync(() => clock.ActiveTimers == 0);
        clock.Advance(TimeSpan.FromHours(1));
        Assert.AreEqual("first", loop.State.WallpaperUid);
        _sut.ApplyPlaybackStates([new(null, IsPaused: false)]);
        var due = clock.GetUtcNow().AddSeconds(10);
        await UntilAsync(() => clock.ActiveTimers == 1 && clock.NextDue == due);
        clock.Advance(TimeSpan.FromSeconds(9));
        Assert.AreEqual("first", loop.State.WallpaperUid);
        clock.Advance(TimeSpan.FromSeconds(1));
        await UntilAsync(() => loop.State.WallpaperUid == "second");
    }

    [TestMethod]
    public async Task IndependentTargets_KeepSeparatePolicyPauseAndTimers() {
        var clock = new ManualTimeProvider();
        using var first = await StartScheduledLoopAsync(clock);
        var data = new[] { Data("other-first"), Data("other-second") };
        using var other = MockFactory.CreateLoopMode(new() { Id = "other", WallpaperUids = data.Select(item => item.WallpaperUid).ToArray() },
            (uid, _) => Task.FromResult(data.FirstOrDefault(item => item.WallpaperUid == uid)), clock);
        _loopModeFactory.Setup(factory => factory.CreateAsync("other", It.IsAny<CancellationToken>())).ReturnsAsync(other);
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("other", 10), Display(1))).IsFinished);
        await UntilAsync(() => clock.ActiveTimers == 2);

        _sut.ApplyPlaybackStates([new(Display(0).DeviceId, IsPaused: true)]);
        await UntilAsync(() => clock.ActiveTimers == 1);
        clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => other.State.WallpaperUid == "other-second");
        Assert.AreEqual("first", first.State.WallpaperUid);
        Assert.IsTrue(first.State.IsPolicyPaused);
        Assert.IsFalse(other.State.IsPolicyPaused);
        _sut.ApplyPlaybackStates([new(null, IsMuted: true, IsParallaxPaused: true)]);
        Assert.IsTrue(first.State.IsPolicyPaused);
        Assert.IsFalse(other.State.IsPolicyPaused);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Duplicate, false)]
    [DataRow(WallpaperArrangement.Expand, true)]
    public async Task SharedTargets_UseTheFinalPauseStateOfTheirActualPlayers(WallpaperArrangement arrangement, bool paused) {
        _arrangement = arrangement;
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        _sut.ApplyPlaybackStates([new(null, IsPaused: false), new(Display(0).DeviceId, IsPaused: true)]);
        Assert.AreEqual(paused, loop.State.IsPolicyPaused);
        await UntilAsync(() => clock.ActiveTimers == (paused ? 0 : 1));

        if (arrangement == WallpaperArrangement.Duplicate) {
            clock.Advance(TimeSpan.FromSeconds(10));
            await UntilAsync(() => loop.State.WallpaperUid == "second");
            _sut.ApplyPlaybackStates([new(Display(1).DeviceId, IsPaused: true)]);
        }
        else {
            _sut.ApplyPlaybackStates([new(Display(1).DeviceId, IsPaused: false)]);
        }
        Assert.IsTrue(loop.State.IsPolicyPaused);
        await UntilAsync(() => clock.ActiveTimers == 0);
        _sut.ApplyPlaybackStates([new(Display(0).DeviceId, IsPaused: false)]);
        Assert.IsFalse(loop.State.IsPolicyPaused);
        await UntilAsync(() => clock.ActiveTimers == 1);
    }

    [TestMethod]
    public async Task OrderedBatches_AreMergedBeforeNotification_AndUnchangedStatesDoNotResetTheTimer() {
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        int notifications = 0;
        ContextOf(loop).PlaybackStateChanged += (_, _) => notifications++;
        var due = clock.NextDue;
        clock.Advance(TimeSpan.FromSeconds(3));
        _sut.ApplyPlaybackStates([new(null, IsPaused: true), new(Display(0).DeviceId, IsPaused: false)]);
        Assert.AreEqual(0, notifications);
        Assert.AreEqual(due, clock.NextDue);

        _sut.ApplyPlaybackStates([new(null, IsPaused: true)]);
        await UntilAsync(() => clock.ActiveTimers == 0);
        for (int index = 0; index < 3; index++) _sut.ApplyPlaybackStates([new(null, IsPaused: true)]);
        _sut.ApplyPlaybackStates([new(null, IsMuted: true, IsParallaxPaused: true)]);
        Assert.AreEqual(1, notifications);
        _sut.ApplyPlaybackStates([new(Display(0).DeviceId, IsPaused: true), new(null, IsPaused: false)]);
        due = clock.GetUtcNow().AddSeconds(10);
        await UntilAsync(() => clock.ActiveTimers == 1 && clock.NextDue == due);
        Assert.AreEqual(2, notifications);
        clock.Advance(TimeSpan.FromSeconds(4));
        _sut.ApplyPlaybackStates([new(null, IsPaused: false)]);
        Assert.AreEqual(due, clock.NextDue);
        Assert.AreEqual(2, notifications);
    }

    [TestMethod]
    public async Task CachedPause_IsAvailableWhenTheFirstModeStarts() {
        var clock = new ManualTimeProvider();
        _sut.ApplyPlaybackStates([new(null, IsPaused: true)]);
        var data = new[] { Data("first"), Data("second") };
        using var loop = MockFactory.CreateLoopMode(new() { WallpaperUids = data.Select(item => item.WallpaperUid).ToArray() },
            (uid, _) => Task.FromResult(data.FirstOrDefault(item => item.WallpaperUid == uid)), clock);
        _loopModeFactory.Setup(factory => factory.CreateAsync("initially-paused", It.IsAny<CancellationToken>())).ReturnsAsync(loop);
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("initially-paused", 10), Display(0))).IsFinished);
        Assert.IsTrue(loop.State.IsPolicyPaused);
        Assert.IsTrue(ContextOf(loop).IsPlaybackPaused);
        Assert.AreEqual(0, clock.ActiveTimers);
        clock.Advance(TimeSpan.FromHours(1));
        Assert.AreEqual("first", loop.State.WallpaperUid);
        _sut.ApplyPlaybackStates([new(null, IsPaused: false)]);
        await UntilAsync(() => clock.ActiveTimers == 1);
        clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => loop.State.WallpaperUid == "second");
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task PolicyResume_AfterThePlayerExits_StillRestartsTheModeAndRecoversPlayback(WallpaperArrangement arrangement) {
        _arrangement = arrangement;
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        _sut.ApplyPlaybackStates([new(null, IsPaused: true)]);
        await UntilAsync(() => clock.ActiveTimers == 0);
        foreach (var player in _sut.Wallpapers.ToArray()) player.Closing?.Invoke(player, EventArgs.Empty);
        Assert.IsEmpty(_sut.Wallpapers);
        Assert.IsTrue(_sut.HasPlayModes);
        _sut.ApplyPlaybackStates([new(null, IsPaused: false)]);
        var due = clock.GetUtcNow().AddSeconds(10);
        await UntilAsync(() => clock.ActiveTimers == 1 && clock.NextDue == due);
        clock.Advance(TimeSpan.FromSeconds(10));
        int expectedPlayers = arrangement == WallpaperArrangement.Duplicate ? 2 : 1;
        await UntilAsync(() => loop.State.WallpaperUid == "second" && _sut.Wallpapers.Count == expectedPlayers);
        Assert.IsFalse(loop.State.IsPolicyPaused);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Duplicate, false)]
    [DataRow(WallpaperArrangement.Expand, true)]
    public async Task SharedTargetWithoutPlayers_StillUsesItsOwnLayoutPauseRule(WallpaperArrangement arrangement, bool remainsPaused) {
        _arrangement = arrangement;
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        _sut.ApplyPlaybackStates([new(null, IsPaused: true)]);
        await UntilAsync(() => clock.ActiveTimers == 0);
        foreach (var player in _sut.Wallpapers.ToArray()) player.Closing?.Invoke(player, EventArgs.Empty);
        Assert.IsEmpty(_sut.Wallpapers);

        // 无播放器时，复制布局仍检查所有屏；跨屏布局仍检查主屏
        _sut.ApplyPlaybackStates([new(Display(1).DeviceId, IsPaused: false)]);
        Assert.AreEqual(remainsPaused, loop.State.IsPolicyPaused);
        await UntilAsync(() => clock.ActiveTimers == (remainsPaused ? 0 : 1));
        _sut.ApplyPlaybackStates([new(Display(0).DeviceId, IsPaused: false)]);
        Assert.IsFalse(loop.State.IsPolicyPaused);
        await UntilAsync(() => clock.ActiveTimers == 1);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TargetedPause_DoesNotReplaceTheDefaultForANewMonitor(bool globalPaused) {
        _sut.ApplyPlaybackStates([new(null, IsPaused: globalPaused), new(Display(0).DeviceId, IsPaused: !globalPaused)]);
        var added = new VirtualPaper.Models.Cores.Monitor { DeviceId = "new-monitor" };
        _monitors.Object.Monitors.Add(added);
        var clock = new ManualTimeProvider();
        var data = new[] { Data("first"), Data("second") };
        using var loop = MockFactory.CreateLoopMode(new() { WallpaperUids = data.Select(item => item.WallpaperUid).ToArray() },
            (uid, _) => Task.FromResult(data.FirstOrDefault(item => item.WallpaperUid == uid)), clock);
        _loopModeFactory.Setup(factory => factory.CreateAsync("new-monitor-group", It.IsAny<CancellationToken>())).ReturnsAsync(loop);

        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("new-monitor-group", 10), added)).IsFinished);

        Assert.AreEqual(globalPaused, loop.State.IsPolicyPaused);
        Assert.IsFalse(loop.State.IsPaused);
        if (!globalPaused) await UntilAsync(() => clock.ActiveTimers == 1);
        Assert.AreEqual(globalPaused ? 0 : 1, clock.ActiveTimers);
    }

    [TestMethod]
    public async Task PolicyNotifications_RunOutsideTheModeLock_AndIsolateFailingObservers() {
        using var loop = await StartScheduledLoopAsync(new ManualTimeProvider());
        var context = ContextOf(loop);
        var observed = new TaskCompletionSource<IWallpaperLoopMode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        context.PlaybackStateChanged += (_, _) => throw new InvalidOperationException("Observer failed");
        context.PlaybackStateChanged += (_, _) => {
            var lookup = Task.Run(() => _sut.GetPlayMode<IWallpaperLoopMode>(Display(0)));
            observed.TrySetResult(lookup.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
        };
        _sut.ApplyPlaybackStates([new(null, IsPaused: true)]);
        Assert.AreSame(loop, await observed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.IsTrue(loop.State.IsPolicyPaused);
    }
}
