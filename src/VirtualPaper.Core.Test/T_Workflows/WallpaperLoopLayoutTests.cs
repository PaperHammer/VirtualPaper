using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using Monitor = VirtualPaper.Models.Cores.Monitor;

namespace VirtualPaper.Core.Test.T_Workflows;

[TestClass]
[DoNotParallelize]
public class WallpaperLoopLayoutTests {
    [TestMethod]
    [DataRow(WallpaperArrangement.Per, WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Per, WallpaperArrangement.Expand)]
    [DataRow(WallpaperArrangement.Duplicate, WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate, WallpaperArrangement.Expand)]
    [DataRow(WallpaperArrangement.Expand, WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Expand, WallpaperArrangement.Duplicate)]
    public async Task LayoutChange_PreservesTheChosenLoop_AndConvertsItsTargets(WallpaperArrangement source, WallpaperArrangement target) {
        using var environment = new WallpaperWorkflowEnvironment();
        var secondary = AddSecondMonitor(environment);
        SetArrangement(environment, source);
        var groups = await CreateGroupsAsync(environment);
        var first = await StartLoopAsync(environment, groups[0].Id, environment.Monitor, 3600, true);
        Assert.IsTrue(await first.NextAsync());
        Assert.IsTrue(first.SetPaused(true));
        var saved = first.State;
        IWallpaperLoopMode? other = null;
        if (source == WallpaperArrangement.Per) other = await StartLoopAsync(environment, groups[1].Id, secondary, 7200, false);
        byte[] catalog = File.ReadAllBytes(Path.Combine(environment.Environment.Root, "wallpaper_loops.json"));

        SetArrangement(environment, target);
        Assert.IsTrue((await environment.Control.RestoreWallpaperAsync()).IsFinished);

        var primary = environment.Control.GetPlayMode<IWallpaperLoopMode>(environment.Monitor)!;
        Assert.IsNotNull(primary);
        AssertState(saved, primary.State);
        Assert.IsTrue(first.StoppingToken.IsCancellationRequested);
        if (other != null) Assert.IsTrue(other.StoppingToken.IsCancellationRequested);
        int expectedPlayers = target == WallpaperArrangement.Duplicate || (target == WallpaperArrangement.Per && source == WallpaperArrangement.Duplicate) ? 2 : 1;
        Assert.HasCount(expectedPlayers, environment.Control.Wallpapers);
        Assert.IsTrue(environment.Control.Wallpapers.All(player => player.Data.Arrangement == target));
        var second = environment.Control.GetPlayMode<IWallpaperLoopMode>(secondary);
        if (target != WallpaperArrangement.Per) Assert.AreSame(primary, second);
        else if (source == WallpaperArrangement.Duplicate) {
            Assert.IsNotNull(second);
            Assert.AreNotSame(primary, second);
            AssertState(saved, second.State);
        }
        else Assert.IsNull(second);
        CollectionAssert.AreEqual(catalog, File.ReadAllBytes(Path.Combine(environment.Environment.Root, "wallpaper_loops.json")));
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    public async Task NewerRestore_WinsWithoutAnOlderNormalFallbackReplacingItsLoop(WallpaperArrangement target) {
        using var environment = new WallpaperWorkflowEnvironment();
        var groups = await CreateGroupsAsync(environment);
        await StartLoopAsync(environment, groups[0].Id, environment.Monitor, 3600, true);
        environment.RestartCore();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        environment.BeforeCreateMode = (request, _) => {
            if (request is WallpaperModeRequest.Restore { UseSavedMode: true } && Interlocked.Increment(ref attempts) == 1) {
                entered.TrySetResult();
                return release.Task;
            }
            return Task.CompletedTask;
        };
        var first = environment.Control.RestoreWallpaperAsync();
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            SetArrangement(environment, target);
            Assert.IsTrue((await environment.Control.RestoreWallpaperAsync().WaitAsync(TimeSpan.FromSeconds(5))).IsFinished);
            var current = environment.Control.GetPlayMode<IWallpaperLoopMode>(environment.Monitor);
            Assert.IsNotNull(current);
            release.SetResult();
            Assert.IsFalse((await first.WaitAsync(TimeSpan.FromSeconds(5))).IsFinished);
            Assert.AreSame(current, environment.Control.GetPlayMode<IWallpaperLoopMode>(environment.Monitor));
            Assert.AreEqual(groups[0].Id, current.State.GroupId);
            Assert.IsTrue(environment.Control.Wallpapers.All(player => player.Data.Arrangement == target));
        }
        finally { release.TrySetResult(); await first.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task SharedLayout_UsesTheFirstAvailableTarget_WhenThePrimaryHasNoWallpaper(WallpaperArrangement target) {
        using var environment = new WallpaperWorkflowEnvironment();
        var secondary = AddSecondMonitor(environment);
        var groups = await CreateGroupsAsync(environment);
        var loop = await StartLoopAsync(environment, groups[1].Id, secondary, 7200, true);
        Assert.IsTrue(loop.SetPaused(true));
        var saved = loop.State;
        SetArrangement(environment, target);

        Assert.IsTrue((await environment.Control.RestoreWallpaperAsync()).IsFinished);

        AssertState(saved, environment.Control.GetPlayMode<IWallpaperLoopMode>(environment.Monitor)!.State);
        Assert.IsTrue(loop.StoppingToken.IsCancellationRequested);
    }

    [TestMethod]
    public async Task PartiallyFailedSharedChange_RestoresBothTheNormalAndLoopTargets() {
        using var environment = new WallpaperWorkflowEnvironment();
        var secondary = AddSecondMonitor(environment);
        var groups = await CreateGroupsAsync(environment);
        var basic = await environment.ImportAsync();
        Assert.IsTrue((await environment.Control.SetWallpaperAsync(new WallpaperModeRequest.Normal(new WpPlayerData {
            WallpaperUid = basic.WallpaperUid, FilePath = basic.FilePath, FolderPath = basic.FolderPath, RType = RuntimeType.RImage
        }), environment.Monitor)).IsFinished);
        var loop = await StartLoopAsync(environment, groups[1].Id, secondary, 7200, true);
        Assert.IsTrue(loop.SetPaused(true));
        var saved = loop.State;
        environment.FailPlayerStartForMonitor = monitor => environment.Environment.Settings.Settings.WallpaperArrangement == WallpaperArrangement.Duplicate
            && monitor.DeviceId == environment.Monitor.DeviceId;
        SetArrangement(environment, WallpaperArrangement.Duplicate);

        Assert.IsFalse((await environment.Control.RestoreWallpaperAsync()).IsFinished);

        environment.Environment.Settings.Load<ISettings>();
        Assert.AreEqual(WallpaperArrangement.Per, environment.Environment.Settings.Settings.WallpaperArrangement);
        Assert.HasCount(2, environment.Control.Wallpapers);
        Assert.AreEqual(PlaybackMode.Normal, environment.Control.GetPlayMode(environment.Monitor));
        AssertState(saved, environment.Control.GetPlayMode<IWallpaperLoopMode>(secondary)!.State);
        Assert.IsTrue(environment.Control.Wallpapers.All(player => player.Data.Arrangement == WallpaperArrangement.Per));
        Assert.IsTrue(File.Exists(basic.FilePath));
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task FailedIndependentChange_RestoresTheSharedLoop(WallpaperArrangement source) {
        using var environment = new WallpaperWorkflowEnvironment();
        var secondary = AddSecondMonitor(environment);
        SetArrangement(environment, source);
        var groups = await CreateGroupsAsync(environment);
        var loop = await StartLoopAsync(environment, groups[0].Id, environment.Monitor, 3600, true);
        Assert.IsTrue(loop.SetPaused(true));
        var saved = loop.State;
        string failedMonitor = source == WallpaperArrangement.Duplicate ? secondary.DeviceId : environment.Monitor.DeviceId;
        environment.FailPlayerStartForMonitor = monitor => environment.Environment.Settings.Settings.WallpaperArrangement == WallpaperArrangement.Per
            && monitor.DeviceId == failedMonitor;
        SetArrangement(environment, WallpaperArrangement.Per);

        Assert.IsFalse((await environment.Control.RestoreWallpaperAsync()).IsFinished);

        environment.Environment.Settings.Load<ISettings>();
        Assert.AreEqual(source, environment.Environment.Settings.Settings.WallpaperArrangement);
        var restored = environment.Control.GetPlayMode<IWallpaperLoopMode>(environment.Monitor)!;
        Assert.IsNotNull(restored);
        AssertState(saved, restored.State);
        Assert.AreSame(restored, environment.Control.GetPlayMode<IWallpaperLoopMode>(secondary));
        Assert.HasCount(source == WallpaperArrangement.Duplicate ? 2 : 1, environment.Control.Wallpapers);
        Assert.IsTrue(environment.Control.Wallpapers.All(player => player.Data.Arrangement == source));
    }

    [TestMethod]
    public async Task FailedChangeAndRollback_RetainSavedStateForARepairedStartup() {
        using var environment = new WallpaperWorkflowEnvironment();
        AddSecondMonitor(environment);
        SetArrangement(environment, WallpaperArrangement.Duplicate);
        var groups = await CreateGroupsAsync(environment);
        var loop = await StartLoopAsync(environment, groups[0].Id, environment.Monitor, 3600, true);
        Assert.IsTrue(loop.SetPaused(true));
        var saved = loop.State;
        byte[] layout = File.ReadAllBytes(Constants.CommonPaths.WallpaperLayoutPath);
        byte[] catalog = File.ReadAllBytes(Path.Combine(environment.Environment.Root, "wallpaper_loops.json"));
        environment.FailPlayerStart = true;
        SetArrangement(environment, WallpaperArrangement.Per);

        Assert.IsFalse((await environment.Control.RestoreWallpaperAsync().WaitAsync(TimeSpan.FromSeconds(5))).IsFinished);

        environment.Environment.Settings.Load<ISettings>();
        Assert.AreEqual(WallpaperArrangement.Duplicate, environment.Environment.Settings.Settings.WallpaperArrangement);
        CollectionAssert.AreEqual(layout, File.ReadAllBytes(Constants.CommonPaths.WallpaperLayoutPath));
        CollectionAssert.AreEqual(catalog, File.ReadAllBytes(Path.Combine(environment.Environment.Root, "wallpaper_loops.json")));
        environment.FailPlayerStart = false;
        environment.RestartCore();
        Assert.IsTrue((await environment.Control.RestoreWallpaperAsync()).IsFinished);
        AssertState(saved, environment.Control.GetPlayMode<IWallpaperLoopMode>(environment.Monitor)!.State);
        Assert.HasCount(2, environment.Control.Wallpapers);
        Assert.IsTrue(environment.Control.Wallpapers.All(player => player.Data.Arrangement == WallpaperArrangement.Duplicate));
    }

    private static Monitor AddSecondMonitor(WallpaperWorkflowEnvironment environment) {
        var monitor = new Monitor { DeviceId = "WORKFLOW-DISPLAY-2", Content = "Second display", Bounds = new System.Drawing.Rectangle(1920, 0, 1920, 1080) };
        environment.Environment.Monitors.Object.Monitors.Add(monitor);
        return monitor;
    }

    private static async Task<WallpaperLoopGroup[]> CreateGroupsAsync(WallpaperWorkflowEnvironment environment) {
        var first = await environment.ImportAsync();
        var second = await environment.ImportAsync();
        WallpaperLoopGroup[] groups = [new() { Name = "First screen", WallpaperUids = [first.WallpaperUid, second.WallpaperUid] },
            new() { Name = "Second screen", WallpaperUids = [second.WallpaperUid, first.WallpaperUid] }];
        await environment.LoopStore.SaveAsync(groups);
        return groups;
    }

    private static async Task<IWallpaperLoopMode> StartLoopAsync(WallpaperWorkflowEnvironment environment, string group, IMonitor monitor, int interval, bool random) {
        Assert.IsTrue((await environment.Control.SetWallpaperAsync(new WallpaperModeRequest.Loop(group, interval, random), monitor)).IsFinished);
        return environment.Control.GetPlayMode<IWallpaperLoopMode>(monitor)!;
    }

    private static void SetArrangement(WallpaperWorkflowEnvironment environment, WallpaperArrangement arrangement) {
        environment.Environment.Settings.Settings.WallpaperArrangement = arrangement;
        environment.Environment.Settings.Save<ISettings>();
    }

    private static void AssertState(WallpaperLoopState expected, WallpaperLoopState actual) {
        Assert.AreEqual(expected.GroupId, actual.GroupId);
        Assert.AreEqual(expected.WallpaperUid, actual.WallpaperUid);
        Assert.AreEqual(expected.IntervalSeconds, actual.IntervalSeconds);
        Assert.AreEqual(expected.IsRandom, actual.IsRandom);
        Assert.AreEqual(expected.IsPaused, actual.IsPaused);
    }
}
