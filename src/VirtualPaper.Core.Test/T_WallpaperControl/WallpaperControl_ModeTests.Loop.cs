using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_ModeTests {
    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task Loop_UsesTheSharedPlayerPipeline_AndNormalReplacementStopsIt(WallpaperArrangement arrangement) {
        _arrangement = arrangement;
        var data = Data("loop-member");
        var mode = MockFactory.CreateLoopMode(new() { WallpaperUids = ["loop-member"] },
            (_, _) => Task.FromResult<IWpPlayerData?>(data));

        Assert.IsTrue((await ApplyLoopAsync(mode, Display(0))).IsFinished);

        Assert.AreSame(mode, Modes().Single());
        Assert.HasCount(arrangement == WallpaperArrangement.Duplicate ? 2 : 1, _sut.Wallpapers);
        Assert.IsTrue(_sut.Wallpapers.All(player => ReferenceEquals(data, player.Data) && player.Data.Arrangement == arrangement));
        Assert.AreEqual(PlaybackMode.Loop, _sut.GetPlayMode(Display(0)));
        Assert.AreEqual(arrangement == WallpaperArrangement.Per ? null : PlaybackMode.Loop, _sut.GetPlayMode(Display(1)));

        await ApplyAsync("manual-replacement", 0);

        Assert.IsTrue(mode.StoppingToken.IsCancellationRequested);
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(0)));
        Assert.IsTrue(_sut.Wallpapers.All(player => player.Data.WallpaperUid == "manual-replacement"));
    }

    [TestMethod]
    public async Task Loop_WithoutAvailableMembers_RestoresBothExistingNormalTargets() {
        await ApplyAsync("first", 0);
        await ApplyAsync("second", 1);
        var modes = Modes();
        var players = _sut.Wallpapers.ToArray();
        _arrangement = WallpaperArrangement.Duplicate;
        var loop = MockFactory.CreateLoopMode(new() { WallpaperUids = ["missing"] }, (_, _) => Task.FromResult<IWpPlayerData?>(null));

        Assert.IsFalse((await ApplyLoopAsync(loop, Display(0))).IsFinished);

        CollectionAssert.AreEquivalent(modes, Modes());
        CollectionAssert.AreEqual(players, _sut.Wallpapers.ToArray());
        Assert.IsTrue(modes.All(mode => !mode.StoppingToken.IsCancellationRequested));
        Assert.IsTrue(loop.StoppingToken.IsCancellationRequested);
    }

    [TestMethod]
    public async Task Loop_ClosingDuringSelection_CancelsResolutionAndCannotStartALatePlayer() {
        var pending = new TaskCompletionSource<IWpPlayerData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var data = Data("pending-loop");
        var loop = MockFactory.CreateLoopMode(new() { WallpaperUids = ["pending-loop"] }, (_, _) => pending.Task);
        var starting = ApplyLoopAsync(loop, Display(0));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try {
            Assert.AreSame(loop, Modes().Single());
            _sut.CloseWallpaper(Display(0));
            Assert.IsFalse((await starting.WaitAsync(timeout.Token)).IsFinished);
            Assert.IsTrue(loop.StoppingToken.IsCancellationRequested);
            Assert.IsEmpty(Modes());
            Assert.IsEmpty(_sut.Wallpapers);
            Assert.IsEmpty(_players);
            await ApplyAsync("retry", 0);
        }
        finally {
            pending.TrySetResult(data);
            await starting.WaitAsync(timeout.Token);
        }
    }
}
