using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class LoopModeRuntimeTests {
    [TestMethod]
    public async Task MissingForwardHistory_IsNotResolvedAgainDuringRandomFallback_AndRecoveryKeepsItsPosition() {
        await StartAsync();
        for (int turn = 0; turn < 3; turn++) Assert.IsTrue(await _loop.NextAsync());
        await _loop.SetRandomAsync(true);
        Assert.IsTrue(await _loop.PreviousAsync());
        Assert.IsTrue(await _loop.PreviousAsync());
        Assert.AreEqual("second", _loop.State.WallpaperUid);
        var resolve = _resolve;
        var attempted = new List<string>();
        _resolve = (uid, _) => {
            attempted.Add(uid);
            return Task.FromResult<IWpPlayerData?>(null);
        };

        Assert.IsFalse(await _loop.NextAsync());

        Assert.HasCount(3, attempted, "Missing history members must not be read again as fresh random candidates.");
        CollectionAssert.AreEquivalent(new[] { "first", "second", "third" }, attempted);
        Assert.AreEqual("second", _loop.State.WallpaperUid);
        _resolve = resolve;
        Assert.IsTrue(await _loop.NextAsync());
        Assert.AreEqual("third", _loop.State.WallpaperUid);
    }
}
