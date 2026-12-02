using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Models.Cores;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_ModeTests {
    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task ScheduledLoop_AdvancesInOrderAndWraps_ThroughTheSharedPlayerPipeline(WallpaperArrangement arrangement) {
        _arrangement = arrangement;
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        Assert.AreEqual("first", LoopState(0).WallpaperUid);

        clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => LoopState(0).WallpaperUid == "second" && clock.ActiveTimers == 1);
        clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => LoopState(0).WallpaperUid == "first" && clock.ActiveTimers == 1);

        Assert.AreSame(loop, Modes().Single());
        Assert.IsTrue(_sut.Wallpapers.All(player => player.Data.WallpaperUid == "first" && player.Data.Arrangement == arrangement));
        Assert.HasCount(arrangement == WallpaperArrangement.Duplicate ? 2 : 1, _players);
        foreach (var player in _players) {
            player.Verify(item => item.UpdateAsync(It.IsAny<IWpPlayerData>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
            player.Verify(item => item.Close(), Times.Never);
        }
        _sut.CloseAllWallpapers();
        await UntilAsync(() => clock.ActiveTimers == 0);
    }

    [TestMethod]
    public async Task PausingStopsTheTimer_AndResumeStartsAFullIntervalWithoutCatchUp() {
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.IsTrue(_sut.GetPlayMode<IWallpaperLoopMode>(Display(0))!.SetPaused(true));
        await UntilAsync(() => clock.ActiveTimers == 0);
        clock.Advance(TimeSpan.FromHours(1));
        Assert.AreEqual("first", LoopState(0).WallpaperUid);

        Assert.IsTrue(_sut.GetPlayMode<IWallpaperLoopMode>(Display(0))!.SetPaused(false));
        await UntilAsync(() => clock.ActiveTimers == 1);
        clock.Advance(TimeSpan.FromSeconds(9));
        Assert.AreEqual("first", LoopState(0).WallpaperUid);
        clock.Advance(TimeSpan.FromSeconds(1));
        await UntilAsync(() => LoopState(0).WallpaperUid == "second");
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task ManualNextWorksWhilePaused_AndStopRetainsTheCurrentPlayers(WallpaperArrangement arrangement) {
        _arrangement = arrangement;
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        Assert.IsTrue(_sut.GetPlayMode<IWallpaperLoopMode>(Display(0))!.SetPaused(true));
        Assert.IsTrue(await _sut.GetPlayMode<IWallpaperLoopMode>(Display(0))!.NextAsync());
        Assert.AreEqual("second", LoopState(0).WallpaperUid);
        Assert.IsTrue(LoopState(0).IsPaused);
        var current = _sut.Wallpapers.ToArray();

        Assert.IsTrue(await _sut.GetPlayMode<IWallpaperLoopMode>(Display(0))!.StopLoopAsync());

        Assert.IsFalse(LoopState(0).IsActive);
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(0)));
        CollectionAssert.AreEqual(current, _sut.Wallpapers.ToArray());
        Assert.IsTrue(loop.StoppingToken.IsCancellationRequested);
        await UntilAsync(() => clock.ActiveTimers == 0);
        clock.Advance(TimeSpan.FromDays(1));
        CollectionAssert.AreEqual(current, _sut.Wallpapers.ToArray());
    }

    [TestMethod]
    public async Task MissingAllMembers_PausesWithAnError_InsteadOfRetryingForever() {
        var clock = new ManualTimeProvider();
        var first = Data("first");
        var second = Data("second");
        using var loop = await StartScheduledLoopAsync(clock, [first, second]);
        var player = _sut.Wallpapers.Single();
        File.Delete(first.FilePath); File.Delete(second.FilePath);

        clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => LoopState(0).HasError && clock.ActiveTimers == 0);

        Assert.IsTrue(LoopState(0).IsPaused);
        Assert.AreSame(player, _sut.Wallpapers.Single());
        clock.Advance(TimeSpan.FromDays(1));
        Assert.HasCount(1, _players);
    }

    [TestMethod]
    public async Task ManualNextResetsTheInterval_AndReplacingWithNormalCancelsFurtherTicks() {
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        clock.Advance(TimeSpan.FromSeconds(9));
        Assert.IsTrue(await _sut.GetPlayMode<IWallpaperLoopMode>(Display(0))!.NextAsync());
        var expected = clock.GetUtcNow().AddSeconds(10);
        await UntilAsync(() => clock.ActiveTimers == 1 && clock.NextDue == expected);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.AreEqual("second", LoopState(0).WallpaperUid);
        await ApplyAsync("manual", 0);
        await UntilAsync(() => clock.ActiveTimers == 0);
        clock.Advance(TimeSpan.FromDays(1));
        Assert.AreEqual("manual", _sut.Wallpapers.Single().Data.WallpaperUid);
        Assert.IsFalse(LoopState(0).IsActive);
    }

    [TestMethod]
    public async Task LoopMode_RejectsADelayedTickAfterPause_WithoutCoreSchedulingLogic() {
        var clock = new ManualTimeProvider();
        var data = Data("first");
        int reads = 0;
        using var loop = MockFactory.CreateLoopMode(new() { WallpaperUids = [data.WallpaperUid] }, (_, _) => {
            Interlocked.Increment(ref reads);
            return Task.FromResult<IWpPlayerData?>(data);
        }, clock);
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var settled = new TaskCompletionSource<WallpaperPlayRequest?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = new Mock<IWallpaperPlayModeContext>();
        context.Setup(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()))
            .Returns(async (IWallpaperSelection selection, CancellationToken token) => {
                queued.TrySetResult();
                await release.Task.WaitAsync(token);
                var request = await selection.PrepareAsync(token);
                settled.TrySetResult(request);
                return request.HasValue ? new WallpaperModeApplyResult(true, request.Value.Data.WallpaperUid) : (WallpaperModeApplyResult?)null;
            });
        Assert.AreSame(data, (await loop.GetWallpaperAsync()).Data);
        loop.SetInterval(10);
        loop.Initialize(context.Object, new(true, data.WallpaperUid));
        var running = loop.RunAsync();
        try {
            clock.Advance(TimeSpan.FromSeconds(10));
            await queued.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(loop.SetPaused(true));
            release.SetResult();
            Assert.IsNull(await settled.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreEqual(1, reads);
            Assert.IsTrue(loop.State.IsPaused);
        }
        finally {
            release.TrySetResult();
            loop.Stop();
            await running.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    public async Task FailedReplacement_KeepsThePreviousLoopAndItsFutureTicks() {
        var clock = new ManualTimeProvider();
        using var original = await StartScheduledLoopAsync(clock);
        var resolve = new TaskCompletionSource<IWpPlayerData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var replacement = MockFactory.CreateLoopMode(new() { WallpaperUids = ["missing"] }, (_, _) => resolve.Task);
        _loopModeFactory.Setup(factory => factory.CreateAsync("replacement", It.IsAny<CancellationToken>())).ReturnsAsync(replacement);
        var changing = _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("replacement"), Display(0));
        try {
            Assert.AreSame(replacement, Modes().Single());
            clock.Advance(TimeSpan.FromSeconds(10));
            resolve.SetResult(null);
            Assert.IsFalse((await changing.WaitAsync(TimeSpan.FromSeconds(5))).IsFinished);
            await UntilAsync(() => LoopState(0).WallpaperUid == "second" && clock.ActiveTimers == 1);
            Assert.AreSame(original, Modes().Single());
            Assert.IsFalse(original.StoppingToken.IsCancellationRequested);
            clock.Advance(TimeSpan.FromSeconds(10));
            await UntilAsync(() => LoopState(0).WallpaperUid == "first");
        }
        finally { resolve.TrySetResult(null); await changing.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    public async Task LoopMode_SerializesScheduledAndManualNext_ThroughResultAndIntervalUpdates() {
        var clock = new ManualTimeProvider();
        var items = new[] { Data("first"), Data("second"), Data("third") };
        using var loop = MockFactory.CreateLoopMode(new() { WallpaperUids = items.Select(item => item.WallpaperUid).ToArray() },
            (uid, _) => Task.FromResult<IWpPlayerData?>(items.Single(item => item.WallpaperUid == uid)), clock);
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = new Mock<IWallpaperPlayModeContext>();
        int calls = 0;
        context.Setup(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()))
            .Returns(async (IWallpaperSelection selection, CancellationToken token) => {
                int call = Interlocked.Increment(ref calls);
                var request = await selection.PrepareAsync(token);
                if (call == 1) { queued.TrySetResult(); await release.Task.WaitAsync(token); }
                return new WallpaperModeApplyResult(true, request!.Value.Data.WallpaperUid);
            });
        Assert.AreEqual("first", (await loop.GetWallpaperAsync()).Data.WallpaperUid);
        loop.SetInterval(10);
        loop.Initialize(context.Object, new(true, "first"));
        var running = loop.RunAsync();
        try {
            clock.Advance(TimeSpan.FromSeconds(10));
            await queued.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var next = loop.NextAsync();
            Assert.AreEqual(1, calls, "上一轮尚未完成状态更新时，下一轮不能开始应用");
            release.SetResult();
            Assert.IsTrue(await next.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreEqual(2, calls);
            Assert.AreEqual("third", loop.State.WallpaperUid);
            Assert.IsFalse(loop.State.HasError);
        }
        finally { release.TrySetResult(); loop.Stop(); await running.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    public async Task RebuildingPlayersRestartsTheInterval_WithoutAnImmediateOverdueSwitch() {
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        var data = _sut.Wallpapers.Single().Data;
        var player = TestDataBuilder.CreateWpPlayer(data, Display(0));
        IWpPlayerData current = data;
        player.SetupGet(item => item.Data).Returns(() => current);
        player.Setup(item => item.UpdateAsync(It.IsAny<IWpPlayerData>(), It.IsAny<CancellationToken>())).Callback<IWpPlayerData, CancellationToken>((value, _) => current = value).ReturnsAsync(true);
        var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.Setup(item => item.ShowAsync(It.IsAny<CancellationToken>())).Returns(() => { entered.TrySetResult(); return shown.Task; });
        _factory.Setup(factory => factory.CreatePlayer(data, Display(0), false)).Returns(player.Object);
        var reset = _sut.ResetWallpaperAsync();
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromHours(1));
            shown.SetResult(true);
            await reset.WaitAsync(TimeSpan.FromSeconds(5));
            var expected = clock.GetUtcNow().AddSeconds(10);
            await UntilAsync(() => clock.ActiveTimers == 1 && clock.NextDue == expected);
            Assert.AreEqual("first", LoopState(0).WallpaperUid);
            clock.Advance(TimeSpan.FromSeconds(10));
            await UntilAsync(() => LoopState(0).WallpaperUid == "second");
        }
        finally { shown.TrySetResult(true); await reset.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    public async Task LayoutConfigurationMismatch_DefersTheTick_AndCanResumeAfterRollback() {
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        _arrangement = WallpaperArrangement.Duplicate;
        clock.Advance(TimeSpan.FromSeconds(10));
        var expected = clock.GetUtcNow().AddSeconds(10);
        await UntilAsync(() => clock.ActiveTimers == 1 && clock.NextDue == expected);
        Assert.AreEqual("first", LoopState(0).WallpaperUid);
        Assert.IsFalse(loop.IsPaused);
        _arrangement = WallpaperArrangement.Per;
        clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => LoopState(0).WallpaperUid == "second");
    }

    private async Task<LoopMode> StartScheduledLoopAsync(ManualTimeProvider clock, IWpPlayerData[]? data = null) {
        data ??= [Data("first"), Data("second")];
        var loop = MockFactory.CreateLoopMode(new() { Id = "scheduled", WallpaperUids = data.Select(item => item.WallpaperUid).ToArray() },
            (uid, _) => Task.FromResult(data.FirstOrDefault(item => item.WallpaperUid == uid)), clock);
        _loopModeFactory.Setup(factory => factory.CreateAsync("scheduled", It.IsAny<CancellationToken>())).ReturnsAsync(loop);
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("scheduled", 10), Display(0))).IsFinished);
        await UntilAsync(() => clock.ActiveTimers == 1);
        return loop;
    }

    private WallpaperLoopState LoopState(int index) => _sut.GetPlayMode<IWallpaperLoopMode>(Display(index))?.State ?? new();

    private static async Task UntilAsync(Func<bool> condition) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(5, timeout.Token);
    }
}
