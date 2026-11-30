using System.Text.Json;
using VirtualPaper.Cores.WpControl.PlayModes;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class LoopModeRuntimeTests {
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task RestoredMode_StartsWithTheSavedItemAndOptions_ThenWaitsAFullInterval(bool random, bool paused) {
        _loop.RestoreState(new() { GroupId = "group", WallpaperUid = "second", IntervalSeconds = 20, Random = random, Paused = paused });
        var first = await _loop.GetWallpaperAsync();
        Assert.AreEqual("second", first.Data.WallpaperUid);
        _loop.Initialize(_context.Object, new(true, first.Data.WallpaperUid));
        _running = _loop.RunAsync();
        Assert.AreEqual(paused, _loop.State.IsPaused);
        Assert.AreEqual(random, _loop.State.IsRandom);
        Assert.AreEqual(20, _loop.State.IntervalSeconds);
        if (random) Assert.IsFalse(_loop.State.CanGoPrevious, "Previous-session navigation history is not restored.");
        if (paused) {
            Assert.AreEqual(0, _clock.ActiveTimers);
            _clock.Advance(TimeSpan.FromHours(1));
            Assert.AreEqual("second", _loop.State.WallpaperUid);
            Assert.IsTrue(_loop.SetPaused(false));
        }
        await UntilAsync(() => _clock.ActiveTimers == 1);
        _clock.Advance(TimeSpan.FromSeconds(19));
        Assert.AreEqual("second", _loop.State.WallpaperUid);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await UntilAsync(() => _loop.State.WallpaperUid != "second");
        if (!random) Assert.AreEqual("third", _loop.State.WallpaperUid);
    }

    [TestMethod]
    [DataRow("second", true, "third")]
    [DataRow("removed", false, "first")]
    public async Task MissingSavedItem_UsesAnotherAvailableMember(string saved, bool deleteFile, string expected) {
        _loop.RestoreState(new() { GroupId = "group", WallpaperUid = saved });
        if (deleteFile) File.Delete(_items[1].FilePath);
        Assert.AreEqual(expected, (await _loop.GetWallpaperAsync()).Data.WallpaperUid);
    }

    [TestMethod]
    public async Task Snapshot_DoesNotStorePolicyPauseOrSchedulingAndHistoryInternals() {
        await StartAsync();
        Assert.IsTrue(await _loop.NextAsync());
        SetPolicyPaused(true);
        var snapshot = _loop.CaptureState();
        var saved = snapshot.Parameters.Deserialize(WallpaperModeSnapshotContext.Default.WallpaperLoopResumeState)!;
        Assert.AreEqual("second", saved.WallpaperUid);
        Assert.IsFalse(saved.Paused);
        CollectionAssert.AreEquivalent(new[] { "GroupId", "WallpaperUid", "IntervalSeconds", "Random", "Paused" },
            snapshot.Parameters.EnumerateObject().Select(property => property.Name).ToArray());
    }
}
