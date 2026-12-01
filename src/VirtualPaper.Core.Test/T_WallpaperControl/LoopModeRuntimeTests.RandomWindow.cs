using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;
using VirtualPaper.Core.Test.Infrastructure;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class LoopModeRuntimeTests {
    [TestMethod]
    [DataRow(1, 0)]
    [DataRow(2, 1)]
    [DataRow(4, 1)]
    [DataRow(5, 3)]
    [DataRow(6, 3)]
    [DataRow(7, 5)]
    [DataRow(12, 5)]
    public async Task RandomSelection_AvoidsTheRecentWindowForItsPoolSize(int count, int window) {
        using var loop = await CreateRandomPoolAsync(count);
        var played = new List<string> { loop.State.WallpaperUid };
        for (int turn = 0; turn < 120; turn++) {
            Assert.IsTrue(await loop.NextAsync());
            string current = loop.State.WallpaperUid;
            if (count > 1) Assert.AreNotEqual(played[^1], current);
            Assert.IsFalse(played.TakeLast(window).Contains(current), $"Pool size {count} repeated one of the last {window} selections.");
            played.Add(current);
        }
    }

    [TestMethod]
    public async Task RandomSelection_WhenFreshCandidatesAreMissing_FallsBackToTheOldestNonCurrentItem() {
        using var loop = await CreateRandomPoolAsync(7);
        await loop.SetRandomAsync(false);
        for (int turn = 1; turn <= 4; turn++) Assert.IsTrue(await loop.NextAsync());
        Assert.AreEqual("pool-4", loop.State.WallpaperUid);
        await loop.SetRandomAsync(true);
        File.Delete(PoolPath(5));
        File.Delete(PoolPath(6));
        Assert.IsTrue(await loop.NextAsync());
        Assert.AreEqual("pool-0", loop.State.WallpaperUid);
        Assert.IsTrue(await loop.NextAsync());
        Assert.AreEqual("pool-1", loop.State.WallpaperUid);
        Assert.IsFalse(loop.State.HasError);
    }

    [TestMethod]
    public async Task RandomSelection_UsesActualPlaybackEvents_AfterGoingBackAndChangingOrder() {
        using var loop = await CreateRandomPoolAsync(7);
        await loop.SetRandomAsync(false);
        for (int turn = 1; turn <= 6; turn++) Assert.IsTrue(await loop.NextAsync());
        await loop.SetRandomAsync(true);
        for (int turn = 0; turn < 4; turn++) Assert.IsTrue(await loop.PreviousAsync());
        Assert.AreEqual("pool-2", loop.State.WallpaperUid);
        // 最近实际播放为 6、5、4、3、2；导航游标之前却是 0、1、2
        await loop.SetRandomAsync(false);
        await loop.SetRandomAsync(true);
        Assert.IsTrue(await loop.NextAsync());
        Assert.Contains(loop.State.WallpaperUid, new[] { "pool-0", "pool-1" });
    }

    [TestMethod]
    public async Task FailedSwitch_DoesNotConsumeTheRecentWindow_AndTheUnplayedItemRemainsEligible() {
        using var loop = await CreateRandomPoolAsync(7);
        await loop.SetRandomAsync(false);
        for (int turn = 1; turn <= 4; turn++) Assert.IsTrue(await loop.NextAsync());
        await loop.SetRandomAsync(true);
        string attempted = string.Empty;
        _context.Setup(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()))
            .Returns(async (IWallpaperSelection selection, CancellationToken token) => {
                string uid = (await selection.PrepareAsync(token))!.Value.Data.WallpaperUid;
                if (attempted.Length == 0) attempted = uid;
                return new WallpaperModeApplyResult(false, "pool-4");
            });
        Assert.IsFalse(await loop.NextAsync());
        Assert.Contains(attempted, new[] { "pool-5", "pool-6" });
        File.Delete(PoolPath(attempted == "pool-5" ? 6 : 5));
        UseSuccessfulApply();
        Assert.IsTrue(await loop.NextAsync());
        Assert.AreEqual(attempted, loop.State.WallpaperUid);
        Assert.IsTrue(loop.State.IsPaused);
    }

    [TestMethod]
    public async Task RandomSelection_WithOnlyTwoSurvivingMembers_NeverFallsBackToTheCurrentOne() {
        using var loop = await CreateRandomPoolAsync(7);
        for (int index = 2; index < 7; index++) File.Delete(PoolPath(index));
        string previous = loop.State.WallpaperUid;
        for (int turn = 0; turn < 30; turn++) {
            Assert.IsTrue(await loop.NextAsync());
            Assert.AreNotEqual(previous, loop.State.WallpaperUid);
            previous = loop.State.WallpaperUid;
        }
        Assert.IsFalse(loop.State.HasError);
    }

    [TestMethod]
    public async Task RandomFallback_WithRepeatedRecentEntries_UsesTheirLastPlaybackOrder() {
        using var loop = await CreateRandomPoolAsync(7);
        await loop.SetRandomAsync(false);
        for (int turn = 0; turn < 3; turn++) Assert.IsTrue(await loop.NextAsync());
        await loop.SetRandomAsync(true);
        Assert.IsTrue(await loop.PreviousAsync());
        Assert.IsTrue(await loop.PreviousAsync());
        Assert.AreEqual("pool-1", loop.State.WallpaperUid);
        // 最近实际播放为 1、2、3、2、1；3 的最后一次播放早于 2
        // 切换顺序清除前进历史，但保留近期实际播放记录
        await loop.SetRandomAsync(false);
        await loop.SetRandomAsync(true);
        foreach (int index in new[] { 0, 4, 5, 6 }) File.Delete(PoolPath(index));

        Assert.IsTrue(await loop.NextAsync());
        Assert.AreEqual("pool-3", loop.State.WallpaperUid);
        Assert.IsTrue(await loop.NextAsync());
        Assert.AreEqual("pool-2", loop.State.WallpaperUid);
        Assert.IsFalse(loop.State.HasError);
    }

    private async Task<LoopMode> CreateRandomPoolAsync(int count) {
        var items = Enumerable.Range(0, count).Select(index => {
            File.WriteAllBytes(PoolPath(index), [1]);
            return new WpPlayerData { WallpaperUid = "pool-" + index, RType = RuntimeType.RImage, FilePath = PoolPath(index) };
        }).ToArray();
        var loop = MockFactory.CreateLoopMode(new() { Id = "random-window", WallpaperUids = items.Select(item => item.WallpaperUid).ToArray() },
            (uid, _) => Task.FromResult<IWpPlayerData?>(items.Single(item => item.WallpaperUid == uid)), _clock);
        try {
            var first = await loop.GetWallpaperAsync();
            loop.Initialize(_context.Object, new(true, first.Data.WallpaperUid));
            await loop.SetRandomAsync(true);
            return loop;
        }
        catch { loop.Dispose(); throw; }
    }

    private string PoolPath(int index) => Path.Combine(_root, "pool-" + index + ".png");
}
