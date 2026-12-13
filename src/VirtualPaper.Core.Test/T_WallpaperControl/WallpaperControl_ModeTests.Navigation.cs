using VirtualPaper.Common;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Factories.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_ModeTests {
    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task PreviousAndRandom_UseTheExistingPlayerPipeline_WithoutChangingPauseOrTargetOwnership(WallpaperArrangement arrangement) {
        _arrangement = arrangement;
        using var loop = await StartScheduledLoopAsync(new ManualTimeProvider());
        Assert.IsTrue(loop.SetPaused(true));
        int changes = 0;
        _sut.WallpaperChanged += (_, _) => changes++;
        Assert.IsTrue(await loop.SetRandomAsync(true));
        Assert.AreEqual(0, changes, "Changing order must not save layouts or replace a player.");
        Assert.IsTrue(await loop.NextAsync());
        Assert.AreEqual("second", loop.State.WallpaperUid);
        Assert.IsTrue(await loop.PreviousAsync());
        Assert.AreEqual("first", loop.State.WallpaperUid);
        Assert.IsTrue(await loop.NextAsync());
        Assert.AreEqual("second", loop.State.WallpaperUid);
        Assert.IsTrue(loop.State.IsPaused);
        Assert.IsTrue(loop.State.IsRandom);
        Assert.AreSame(loop, _sut.GetPlayMode<IWallpaperLoopMode>(Display(0)));
        Assert.IsTrue(_sut.Wallpapers.All(player => player.Data.WallpaperUid == "second" && player.Data.Arrangement == arrangement));
    }
}
