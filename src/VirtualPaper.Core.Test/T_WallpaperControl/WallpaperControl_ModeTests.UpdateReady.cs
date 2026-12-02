using Moq;
using VirtualPaper.Common;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Factories.Interfaces;
using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_ModeTests {
    [TestMethod]
    public async Task DuplicateLoop_PartialReadyFailure_PausesWithoutReplacingTheSuccessfulDisplay() {
        _arrangement = WallpaperArrangement.Duplicate;
        var first = ReuseData("first", RuntimeType.RImage);
        var second = ReuseData("second", RuntimeType.RVideo);
        var resolved = new List<string>();
        using var loop = MockFactory.CreateLoopMode(new() { Id = "partial-ready", WallpaperUids = ["first", "second"] },
            (uid, _) => { resolved.Add(uid); return Task.FromResult<IWpPlayerData?>(uid == "first" ? first : second); }, new ManualTimeProvider());
        _loopModeFactory.Setup(factory => factory.CreateAsync("partial-ready", It.IsAny<CancellationToken>())).ReturnsAsync(loop);
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("partial-ready"), Display(0))).IsFinished);
        var original = _sut.Wallpapers.ToArray();
        Mock.Get(original[0]).Setup(player => player.UpdateAsync(second, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        resolved.Clear();

        Assert.IsFalse(await loop.NextAsync());

        Assert.AreEqual("second", loop.State.WallpaperUid, "The successful second display must identify the applied candidate.");
        Assert.IsTrue(loop.State.IsPaused);
        Assert.IsTrue(loop.State.HasError);
        CollectionAssert.AreEqual(new[] { "second" }, resolved);
        Assert.AreSame(first, original[0].Data);
        Assert.AreSame(second, original[1].Data);
        Assert.HasCount(2, _sut.Wallpapers);
        foreach (var player in original) Mock.Get(player).Verify(item => item.Close(), Times.Never);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per, true, RuntimeType.RVideo)]
    [DataRow(WallpaperArrangement.Per, false, RuntimeType.RVideo)]
    [DataRow(WallpaperArrangement.Duplicate, true, RuntimeType.RVideo)]
    [DataRow(WallpaperArrangement.Duplicate, false, RuntimeType.RVideo)]
    [DataRow(WallpaperArrangement.Expand, true, RuntimeType.RVideo)]
    [DataRow(WallpaperArrangement.Expand, false, RuntimeType.RVideo)]
    [DataRow(WallpaperArrangement.Per, true, RuntimeType.RImage3D)]
    [DataRow(WallpaperArrangement.Per, false, RuntimeType.RImage3D)]
    [DataRow(WallpaperArrangement.Duplicate, true, RuntimeType.RImage3D)]
    [DataRow(WallpaperArrangement.Duplicate, false, RuntimeType.RImage3D)]
    [DataRow(WallpaperArrangement.Expand, true, RuntimeType.RImage3D)]
    [DataRow(WallpaperArrangement.Expand, false, RuntimeType.RImage3D)]
    public async Task ReusedUpdate_WaitsForEveryReadyResult_AndKeepsOldDataOnFailure(WallpaperArrangement arrangement, bool success, RuntimeType type) {
        _arrangement = arrangement;
        var initialType = type == RuntimeType.RImage3D ? type : RuntimeType.RImage;
        await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(ReuseData("original", initialType)), Display(0));
        var original = _sut.Wallpapers.ToArray();
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        foreach (var player in original) {
            var current = player.Data;
            Mock.Get(player).SetupGet(item => item.Data).Returns(() => current);
            Mock.Get(player).Setup(item => item.UpdateAsync(It.IsAny<IWpPlayerData>(), It.IsAny<CancellationToken>()))
                .Returns(async (IWpPlayerData next, CancellationToken token) => {
                    if (Interlocked.Increment(ref started) == original.Length) entered.TrySetResult();
                    bool loaded = await ready.Task.WaitAsync(token);
                    if (loaded) current = next;
                    return loaded;
                });
        }
        var replacement = ReuseData("replacement", type);
        var updating = _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(replacement), Display(0));
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(updating.IsCompleted, "The control must wait for content readiness, not only IPC dispatch.");
            Assert.IsTrue(original.All(player => player.Data.WallpaperUid == "original"));
            ready.SetResult(success);
            Assert.AreEqual(success, (await updating.WaitAsync(TimeSpan.FromSeconds(5))).IsFinished);
            Assert.HasCount(original.Length, _sut.Wallpapers);
            foreach (var player in original) {
                Assert.AreEqual(success ? "replacement" : "original", player.Data.WallpaperUid);
                Mock.Get(player).Verify(item => item.Close(), Times.Never);
            }
        }
        finally { ready.TrySetResult(false); }
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per, RuntimeType.RVideo)]
    [DataRow(WallpaperArrangement.Duplicate, RuntimeType.RVideo)]
    [DataRow(WallpaperArrangement.Expand, RuntimeType.RVideo)]
    [DataRow(WallpaperArrangement.Per, RuntimeType.RImage3D)]
    [DataRow(WallpaperArrangement.Duplicate, RuntimeType.RImage3D)]
    [DataRow(WallpaperArrangement.Expand, RuntimeType.RImage3D)]
    public async Task CancelledReadyWait_PreservesTheExistingPlayersAndData(WallpaperArrangement arrangement, RuntimeType type) {
        _arrangement = arrangement;
        var initialType = type == RuntimeType.RImage3D ? type : RuntimeType.RImage;
        await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(ReuseData("original", initialType)), Display(0));
        var original = _sut.Wallpapers.ToArray();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var player in original)
            Mock.Get(player).Setup(item => item.UpdateAsync(It.IsAny<IWpPlayerData>(), It.IsAny<CancellationToken>()))
                .Returns(async (IWpPlayerData _, CancellationToken token) => {
                    entered.TrySetResult();
                    await Task.Delay(Timeout.Infinite, token);
                    return true;
                });
        using var cancellation = new CancellationTokenSource();
        var updating = _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(ReuseData("cancelled", type)), Display(0), cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        Assert.IsFalse((await updating.WaitAsync(TimeSpan.FromSeconds(5))).IsFinished);
        Assert.HasCount(original.Length, _sut.Wallpapers);
        foreach (var player in original) {
            Assert.AreEqual("original", player.Data.WallpaperUid);
            Mock.Get(player).Verify(item => item.Close(), Times.Never);
        }
    }
}
