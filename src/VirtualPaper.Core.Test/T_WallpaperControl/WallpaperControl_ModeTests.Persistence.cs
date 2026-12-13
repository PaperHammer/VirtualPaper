using System.Text.Json;
using Moq;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Common;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_ModeTests {
    [TestMethod]
    public async Task PolicyChanges_DoNotRewriteSavedOptions_AndFailedSavesCanBeRetried() {
        using var loop = await StartScheduledLoopAsync(new ManualTimeProvider());
        _settings.Invocations.Clear();
        _sut.ApplyPlaybackStates([new(null, IsPaused: true)]);
        _sut.ApplyPlaybackStates([new(null, IsPaused: false)]);
        _settings.Verify(settings => settings.Save<List<IWallpaperLayout>>(), Times.Never);

        int attempts = 0;
        _settings.Setup(settings => settings.Save<List<IWallpaperLayout>>()).Callback(() => {
            if (++attempts == 1) throw new IOException("Disk unavailable");
        });
        Assert.IsTrue(loop.SetPaused(true));
        Assert.IsTrue(loop.SetPaused(true));
        Assert.AreEqual(2, attempts, "A failed write must not be treated as already committed.");
        Assert.IsTrue(ReadSavedLoop().Paused);
        loop.SetInterval(42);
        Assert.AreEqual(42, ReadSavedLoop().IntervalSeconds);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task LostPlayer_KeepsARecoverableModeEntry_UntilTheModeIsExplicitlyStopped(WallpaperArrangement arrangement) {
        _arrangement = arrangement;
        using var loop = await StartScheduledLoopAsync(new ManualTimeProvider());
        foreach (var player in _sut.Wallpapers.ToArray()) player.Closing?.Invoke(player, EventArgs.Empty);
        Assert.IsEmpty(_sut.Wallpapers);
        Assert.IsTrue(loop.SetPaused(true));
        Assert.AreEqual("first", ReadSavedLoop().WallpaperUid);
        Assert.IsEmpty(_settings.Object.WallpaperLayouts.Single().FolderPath);
        Assert.IsTrue(ReadSavedLoop().Paused);
        Assert.IsTrue(await loop.StopLoopAsync());
        Assert.IsEmpty(_settings.Object.WallpaperLayouts);
    }

    [TestMethod]
    public async Task Dispose_WaitsForTheActiveSave_WithoutOverwritingItWithAnEmptyLayout() {
        using var loop = await StartScheduledLoopAsync(new ManualTimeProvider());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _settings.Setup(settings => settings.Save<List<IWallpaperLayout>>()).Callback(() => {
            entered.TrySetResult();
            release.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        });
        var save = Task.Run(() => loop.SetPaused(true));
        Task? dispose = null;
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            dispose = Task.Run(_sut.Dispose);
            release.SetResult();
            Assert.IsTrue(await save.WaitAsync(TimeSpan.FromSeconds(5)));
            await dispose.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(ReadSavedLoop().Paused);
            Assert.AreEqual("first", ReadSavedLoop().WallpaperUid);
        }
        finally {
            release.TrySetResult();
            await save.WaitAsync(TimeSpan.FromSeconds(5));
            if (dispose != null) await dispose.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private WallpaperLoopResumeState ReadSavedLoop() => _settings.Object.WallpaperLayouts.Single().PlayMode!.Value
        .Deserialize(WallpaperModeSnapshotContext.Default.WallpaperModeSnapshot)!.Parameters
        .Deserialize(WallpaperModeSnapshotContext.Default.WallpaperLoopResumeState)!;
}
