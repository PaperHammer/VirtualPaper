using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;
using VirtualPaper.Core.Test.Infrastructure;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_ModeTests {
    [TestMethod]
    public async Task RestoreWithAnOutdatedLayout_KeepsTheCurrentModeAndPlayers() {
        await ApplyAsync("existing", 0);
        var modes = Modes();
        var players = _sut.Wallpapers.ToArray();
        var layout = new WallpaperLayout("unused", Display(0).DeviceId, Display(0).Content, RuntimeType.RImage.ToString());

        var result = await _sut.SetWallpaperAsync(new WallpaperModeRequest.Restore(layout,
            new(Display(0).Content, WallpaperArrangement.Duplicate), UseSavedMode: false), Display(0));

        Assert.IsFalse(result.IsFinished);
        CollectionAssert.AreEqual(modes, Modes());
        CollectionAssert.AreEqual(players, _sut.Wallpapers.ToArray());
        Assert.IsFalse(modes[0].StoppingToken.IsCancellationRequested);
        _players[0].Verify(player => player.Close(), Times.Never);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per, WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Duplicate, WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Expand, WallpaperArrangement.Duplicate)]
    public async Task LayoutChangedDuringMetadataRead_DiscardsTheOldTargetApply(WallpaperArrangement source, WallpaperArrangement target) {
        _arrangement = source;
        var first = Data("first");
        var second = Data("second");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IWpPlayerData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var loop = MockFactory.CreateLoopMode(new() { WallpaperUids = [first.WallpaperUid, second.WallpaperUid] }, (uid, _) => {
            if (uid == first.WallpaperUid) return Task.FromResult<IWpPlayerData?>(first);
            entered.TrySetResult();
            return release.Task;
        });
        _loopModeFactory.Setup(factory => factory.CreateAsync("layout-read", It.IsAny<CancellationToken>())).ReturnsAsync(loop);
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("layout-read", 86400), Display(0))).IsFinished);
        var players = _sut.Wallpapers.ToArray();
        var next = loop.NextAsync();
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            _arrangement = target;
            release.SetResult(second);
            Assert.IsFalse(await next.WaitAsync(TimeSpan.FromSeconds(5)));
            CollectionAssert.AreEqual(players, _sut.Wallpapers.ToArray());
            Assert.IsTrue(_sut.Wallpapers.All(player => player.Data.WallpaperUid == first.WallpaperUid && player.Data.Arrangement == source));
            Assert.IsFalse(loop.State.HasError);
        }
        finally { release.TrySetResult(second); await next.WaitAsync(TimeSpan.FromSeconds(5)); }
    }
}
