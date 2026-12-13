using Moq;
using VirtualPaper.Common;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_ModeTests {
    public static IEnumerable<object[]> CompatibleUpdates() {
        foreach (var arrangement in new[] { WallpaperArrangement.Per, WallpaperArrangement.Duplicate, WallpaperArrangement.Expand })
            foreach (var current in new[] { RuntimeType.RImage, RuntimeType.RVideo, RuntimeType.RWeb })
                foreach (var next in new[] { RuntimeType.RImage, RuntimeType.RVideo, RuntimeType.RWeb })
                    yield return [arrangement, current, next];
    }

    [TestMethod]
    [DynamicData(nameof(CompatibleUpdates))]
    [DataRow(WallpaperArrangement.Per, RuntimeType.RImage3D, RuntimeType.RImage3D)]
    [DataRow(WallpaperArrangement.Duplicate, RuntimeType.RImage3D, RuntimeType.RImage3D)]
    [DataRow(WallpaperArrangement.Expand, RuntimeType.RImage3D, RuntimeType.RImage3D)]
    public async Task CompatibleRuntimeUpdate_PreservesPlayerInstancesAndProcesses(WallpaperArrangement arrangement, RuntimeType current, RuntimeType next) {
        _arrangement = arrangement;
        var original = ReuseData("original", current);
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(original), Display(0))).IsFinished);
        var before = _sut.Wallpapers.ToArray();
        int creations = _players.Count;
        var replacement = ReuseData("replacement", next);

        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(replacement), Display(0))).IsFinished);

        Assert.HasCount(creations, _players, "Compatible updates must not create another player process.");
        Assert.HasCount(before.Length, _sut.Wallpapers);
        for (int index = 0; index < before.Length; index++) {
            Assert.AreSame(before[index], _sut.Wallpapers[index]);
            Assert.AreSame(replacement, before[index].Data);
            Assert.AreEqual(arrangement, before[index].Data.Arrangement);
            Mock.Get(before[index]).Verify(player => player.UpdateAsync(replacement, It.IsAny<CancellationToken>()), Times.Once);
            Mock.Get(before[index]).Verify(player => player.Close(), Times.Never);
            Mock.Get(before[index]).Verify(player => player.ShowAsync(It.IsAny<CancellationToken>()), Times.Once);
        }
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per, RuntimeType.RImage, RuntimeType.RImage3D)]
    [DataRow(WallpaperArrangement.Per, RuntimeType.RImage3D, RuntimeType.RVideo)]
    [DataRow(WallpaperArrangement.Duplicate, RuntimeType.RVideo, RuntimeType.RImage3D)]
    [DataRow(WallpaperArrangement.Duplicate, RuntimeType.RImage3D, RuntimeType.RWeb)]
    [DataRow(WallpaperArrangement.Expand, RuntimeType.RWeb, RuntimeType.RImage3D)]
    [DataRow(WallpaperArrangement.Expand, RuntimeType.RImage3D, RuntimeType.RImage)]
    public async Task DifferentPlayerPage_ReplacesThePlayer(WallpaperArrangement arrangement, RuntimeType current, RuntimeType next) {
        _arrangement = arrangement;
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(ReuseData("original", current)), Display(0))).IsFinished);
        var original = _sut.Wallpapers.ToArray();

        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(ReuseData("replacement", next)), Display(0))).IsFinished);

        foreach (var player in original) {
            Assert.IsFalse(_sut.Wallpapers.Any(item => ReferenceEquals(item, player)));
            Mock.Get(player).Verify(item => item.Close(), Times.Once);
            Mock.Get(player).Verify(item => item.UpdateAsync(It.IsAny<IWpPlayerData>(), It.IsAny<CancellationToken>()), Times.Never);
        }
    }

    [TestMethod]
    public async Task PlayerRejectingReuse_IsReplacedEvenWithTheSameRuntime() {
        await ApplyAsync("original", 0);
        var original = _sut.Wallpapers.Single();
        Mock.Get(original).Setup(player => player.CanUpdate(It.IsAny<IWpPlayerData>())).Returns(false);

        await ApplyAsync("replacement", 0);

        Assert.AreNotSame(original, _sut.Wallpapers.Single());
        Mock.Get(original).Verify(player => player.Close(), Times.Once);
        Mock.Get(original).Verify(player => player.UpdateAsync(It.IsAny<IWpPlayerData>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task DuplicateWithMissingPlayer_ReusesHealthyDisplay_AndStartsOnlyTheMissingOne() {
        _arrangement = WallpaperArrangement.Duplicate;
        var original = ReuseData("original", RuntimeType.RImage);
        var failed = TestDataBuilder.CreateWpPlayer(original, Display(1), startSuccess: false);
        _factory.Setup(factory => factory.CreatePlayer(original, Display(1), false)).Returns(failed.Object);
        Assert.IsFalse((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(original), Display(0))).IsFinished);
        var healthy = _sut.Wallpapers.Single();
        var replacement = ReuseData("video", RuntimeType.RVideo);

        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(replacement), Display(0))).IsFinished);

        Assert.HasCount(2, _sut.Wallpapers);
        Assert.AreSame(healthy, _sut.Wallpapers.Single(player => player.Monitor?.DeviceId == Display(0).DeviceId));
        Mock.Get(healthy).Verify(player => player.Close(), Times.Never);
        _factory.Verify(factory => factory.CreatePlayer(replacement, Display(0), false), Times.Never);
        _factory.Verify(factory => factory.CreatePlayer(replacement, Display(1), false), Times.Once);
    }

    [TestMethod]
    public async Task DuplicateUpdateFails_StillWaitsForTheMissingDisplayToFinishStarting() {
        _arrangement = WallpaperArrangement.Duplicate;
        var original = ReuseData("original", RuntimeType.RImage);
        var unavailable = TestDataBuilder.CreateWpPlayer(original, Display(1), startSuccess: false);
        _factory.Setup(factory => factory.CreatePlayer(original, Display(1), false)).Returns(unavailable.Object);
        Assert.IsFalse((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(original), Display(0))).IsFinished);
        var retained = _sut.Wallpapers.Single();
        var replacement = ReuseData("replacement", RuntimeType.RVideo);
        Mock.Get(retained).Setup(player => player.UpdateAsync(replacement, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var pending = TestDataBuilder.CreateWpPlayer(replacement, Display(1));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.Setup(player => player.ShowAsync(It.IsAny<CancellationToken>())).Returns(() => {
            entered.TrySetResult();
            return ready.Task;
        });
        _factory.Setup(factory => factory.CreatePlayer(replacement, Display(1), false)).Returns(pending.Object);
        var updating = _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(replacement), Display(0));
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Mock.Get(retained).Verify(player => player.UpdateAsync(replacement, It.IsAny<CancellationToken>()), Times.Once);
            Assert.IsFalse(updating.IsCompleted, "A failed update must not abandon the other display's pending startup.");
            ready.SetResult(true);
            Assert.IsFalse((await updating.WaitAsync(TimeSpan.FromSeconds(5))).IsFinished);
            Assert.HasCount(2, _sut.Wallpapers);
            Assert.AreSame(original, retained.Data);
            Assert.AreSame(pending.Object, _sut.Wallpapers.Single(player => player.Monitor?.DeviceId == Display(1).DeviceId));
            Mock.Get(retained).Verify(player => player.Close(), Times.Never);
        }
        finally { ready.TrySetResult(false); }
    }

    [TestMethod]
    public async Task DuplicateUpdateFailure_DoesNotCloseTheOtherDisplayOrRestartHealthyPlayers() {
        _arrangement = WallpaperArrangement.Duplicate;
        await ApplyAsync("original", 0);
        var original = _sut.Wallpapers.ToArray();
        var replacement = ReuseData("web", RuntimeType.RWeb);
        Mock.Get(original[1]).Setup(player => player.UpdateAsync(replacement, It.IsAny<CancellationToken>())).Throws(new IOException("Update failed"));

        Assert.IsFalse((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(replacement), Display(0))).IsFinished);

        Assert.AreSame(original[0], _sut.Wallpapers.Single());
        Assert.AreSame(replacement, original[0].Data);
        Mock.Get(original[0]).Verify(player => player.Close(), Times.Never);
        Mock.Get(original[1]).Verify(player => player.Close(), Times.Once);
        _factory.Verify(factory => factory.CreatePlayer(replacement, It.IsAny<IMonitor>(), false), Times.Never);
    }

    private IWpPlayerData ReuseData(string id, RuntimeType type) {
        var data = Data(id);
        Mock.Get(data).SetupGet(item => item.RType).Returns(type);
        return data;
    }
}
