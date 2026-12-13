using System.Diagnostics;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Common.Utils.Storage;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using Monitor = VirtualPaper.Models.Cores.Monitor;

namespace VirtualPaper.Core.Test.T_Workflows;

[TestClass]
[DoNotParallelize]
public class WallpaperLoopReconnectTests {
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task IndependentReconnect_RestoresOnlyTheReconnectedTarget(bool normal) {
        using var environment = new WallpaperWorkflowEnvironment();
        var primary = environment.Monitor;
        var secondary = AddSecondMonitor(environment);
        var group = await CreateGroupAsync(environment);
        var first = await StartLoopAsync(environment, group.Id, primary);
        var retained = environment.Control.Wallpapers.Single();
        if (normal) await StartNormalAsync(environment, secondary);
        else await StartLoopAsync(environment, group.Id, secondary);
        var original = environment.Control.GetPlayMode<IWallpaperPlayMode>(secondary)!;
        var saved = (original as IWallpaperLoopMode)?.State;
        string uid = environment.Control.Wallpapers.Single(player => player.Monitor!.DeviceId == secondary.DeviceId).Data.WallpaperUid;

        environment.Environment.Monitors.Object.Monitors.Remove(secondary);
        NotifyMonitorChange(environment);
        Assert.IsTrue(original.StoppingToken.IsCancellationRequested);
        Assert.AreSame(retained, environment.Control.Wallpapers.Single());
        Assert.IsTrue(LoadLayouts().Any(layout => layout.MonitorDeviceId == secondary.DeviceId));
        var reconnected = new Monitor { DeviceId = secondary.DeviceId, Content = secondary.Content, Bounds = secondary.Bounds };
        environment.Environment.Monitors.Object.Monitors.Add(reconnected);
        NotifyMonitorChange(environment);
        await WaitAsync(() => environment.Control.Wallpapers.Count == 2 && environment.Control.GetPlayMode(reconnected) != null);

        Assert.AreSame(first, environment.Control.GetPlayMode<IWallpaperLoopMode>(primary));
        Assert.IsTrue(environment.Control.Wallpapers.Any(player => ReferenceEquals(player, retained)));
        Assert.AreEqual(uid, environment.Control.Wallpapers.Single(player => player.Monitor!.DeviceId == reconnected.DeviceId).Data.WallpaperUid);
        if (saved != null) AssertState(saved, environment.Control.GetPlayMode<IWallpaperLoopMode>(reconnected)!.State);
        int created = environment.Players.Count;
        NotifyMonitorChange(environment);
        NotifyMonitorChange(environment);
        Assert.HasCount(created, environment.Players);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Duplicate, false)]
    [DataRow(WallpaperArrangement.Expand, false)]
    [DataRow(WallpaperArrangement.Duplicate, true)]
    [DataRow(WallpaperArrangement.Expand, true)]
    public async Task SharedReconnect_PreservesTheModeAndExistingPlayer(WallpaperArrangement arrangement, bool normal) {
        using var environment = new WallpaperWorkflowEnvironment();
        var secondary = AddSecondMonitor(environment);
        environment.Environment.Settings.Settings.WallpaperArrangement = arrangement;
        var group = await CreateGroupAsync(environment);
        if (normal) await StartNormalAsync(environment, environment.Monitor);
        else await StartLoopAsync(environment, group.Id, environment.Monitor);
        var mode = environment.Control.GetPlayMode<IWallpaperPlayMode>(environment.Monitor)!;
        var saved = (mode as IWallpaperLoopMode)?.State;
        var retained = environment.Control.Wallpapers.First();
        string uid = retained.Data.WallpaperUid;
        byte[] catalog = File.ReadAllBytes(Constants.CommonPaths.WallpaperLoopsPath);

        environment.Environment.Monitors.Object.Monitors.Remove(secondary);
        NotifyMonitorChange(environment);
        Assert.AreSame(mode, environment.Control.GetPlayMode<IWallpaperPlayMode>(environment.Monitor));
        if (arrangement == WallpaperArrangement.Expand) {
            environment.Environment.Monitors.SetupGet(manager => manager.PrimaryMonitor).Returns(secondary);
            environment.Environment.Monitors.SetupGet(manager => manager.VirtualScreenBounds).Returns(new System.Drawing.Rectangle(0, 0, 3200, 1440));
            environment.Native.Invocations.Clear();
        }
        environment.Environment.Monitors.Object.Monitors.Add(secondary);
        NotifyMonitorChange(environment);
        await WaitAsync(() => environment.Control.Wallpapers.Count == (arrangement == WallpaperArrangement.Duplicate ? 2 : 1));
        await WaitForMonitorUpdateAsync(environment);

        Assert.AreSame(mode, environment.Control.GetPlayMode<IWallpaperPlayMode>(secondary));
        Assert.IsTrue(environment.Control.Wallpapers.All(player => player.Data.WallpaperUid == uid));
        if (saved != null) {
            var state = ((IWallpaperLoopMode)mode).State;
            AssertState(saved, state);
            Assert.AreEqual(saved.CanGoPrevious, state.CanGoPrevious);
        }
        Assert.IsTrue(environment.Control.Wallpapers.Any(player => ReferenceEquals(player, retained)));
        if (arrangement == WallpaperArrangement.Expand) {
            Assert.AreSame(secondary, retained.Monitor);
            environment.Native.Verify(native => native.SetWindowPos(retained.RealPlayerWindowHandle, 1, 0, 0, 3200, 1440, It.IsAny<int>()), Times.Once);
        }
        CollectionAssert.AreEqual(catalog, File.ReadAllBytes(Constants.CommonPaths.WallpaperLoopsPath));
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per, false)]
    [DataRow(WallpaperArrangement.Duplicate, false)]
    [DataRow(WallpaperArrangement.Expand, false)]
    [DataRow(WallpaperArrangement.Per, true)]
    [DataRow(WallpaperArrangement.Duplicate, true)]
    [DataRow(WallpaperArrangement.Expand, true)]
    public async Task AllDisplaysDisconnected_ReconnectRestoresTheSavedMode(WallpaperArrangement arrangement, bool normal) {
        using var environment = new WallpaperWorkflowEnvironment();
        var monitor = environment.Environment.Monitors.Object.Monitors[0];
        environment.Environment.Monitors.SetupGet(item => item.PrimaryMonitor)
            .Returns(() => environment.Environment.Monitors.Object.Monitors.FirstOrDefault()!);
        environment.Environment.Settings.Settings.WallpaperArrangement = arrangement;
        var group = await CreateGroupAsync(environment);
        if (normal) await StartNormalAsync(environment, monitor);
        else await StartLoopAsync(environment, group.Id, monitor);
        var original = environment.Control.GetPlayMode<IWallpaperPlayMode>(monitor)!;
        var saved = (original as IWallpaperLoopMode)?.State;
        string uid = environment.Control.Wallpapers.Single().Data.WallpaperUid;
        var selected = environment.Environment.Settings.Settings.SelectedMonitor;

        environment.Environment.Monitors.Object.Monitors.Clear();
        NotifyMonitorChange(environment);
        Assert.IsTrue(original.StoppingToken.IsCancellationRequested);
        Assert.HasCount(1, LoadLayouts());
        Assert.AreEqual(!normal, LoadLayouts().Single().PlayMode != null);
        Assert.AreSame(selected, environment.Environment.Settings.Settings.SelectedMonitor);
        environment.Environment.Monitors.Object.Monitors.Add(monitor);
        NotifyMonitorChange(environment);
        await WaitAsync(() => environment.Control.Wallpapers.Count == 1 && environment.Control.GetPlayMode(monitor) != null);
        await WaitForMonitorUpdateAsync(environment);

        Assert.AreEqual(normal ? PlaybackMode.Normal : PlaybackMode.Loop, environment.Control.GetPlayMode(monitor));
        Assert.AreEqual(uid, environment.Control.Wallpapers.Single().Data.WallpaperUid);
        if (saved != null) AssertState(saved, environment.Control.GetPlayMode<IWallpaperLoopMode>(monitor)!.State);
        Assert.HasCount(1, environment.Control.Wallpapers);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExplicitCloseWhileDisconnected_PreventsAutomaticRestore(bool normal) {
        using var environment = new WallpaperWorkflowEnvironment();
        var monitor = environment.Environment.Monitors.Object.Monitors[0];
        var group = await CreateGroupAsync(environment);
        if (normal) await StartNormalAsync(environment, monitor);
        else await StartLoopAsync(environment, group.Id, monitor);
        environment.Environment.Monitors.Object.Monitors.Clear();
        NotifyMonitorChange(environment);
        environment.Control.CloseAllWallpapers();
        int created = environment.Players.Count;

        environment.Environment.Monitors.Object.Monitors.Add(monitor);
        NotifyMonitorChange(environment);
        await WaitForMonitorUpdateAsync(environment);

        Assert.IsEmpty(LoadLayouts());
        Assert.IsFalse(environment.Control.HasPlayModes);
        Assert.IsEmpty(environment.Control.Wallpapers);
        Assert.HasCount(created, environment.Players);
    }

    [TestMethod]
    public async Task FailedNormalReconnect_KeepsTheRecordAndCanRetryWithoutRestartingOtherTargets() {
        using var environment = new WallpaperWorkflowEnvironment();
        var secondary = AddSecondMonitor(environment);
        var group = await CreateGroupAsync(environment);
        var retained = await StartLoopAsync(environment, group.Id, environment.Monitor);
        var basic = await StartNormalAsync(environment, secondary);
        environment.Environment.Monitors.Object.Monitors.Remove(secondary);
        NotifyMonitorChange(environment);
        environment.FailPlayerStartForMonitor = monitor => monitor.DeviceId == secondary.DeviceId;
        environment.Environment.Monitors.Object.Monitors.Add(secondary);

        int created = environment.Players.Count;
        NotifyMonitorChange(environment);
        await WaitForMonitorUpdateAsync(environment);

        Assert.HasCount(created + 1, environment.Players);
        environment.Players.Last().Verify(player => player.Close(), Times.Once);
        Assert.IsFalse(environment.Control.Wallpapers.Any(player => player.Monitor?.DeviceId == secondary.DeviceId));
        Assert.IsTrue(LoadLayouts().Any(layout => layout.MonitorDeviceId == secondary.DeviceId && layout.FolderPath == basic.FolderPath));
        Assert.AreSame(retained, environment.Control.GetPlayMode<IWallpaperLoopMode>(environment.Monitor));
        environment.FailPlayerStartForMonitor = null;
        environment.Environment.Monitors.Object.Monitors.Remove(secondary);
        NotifyMonitorChange(environment);
        environment.Environment.Monitors.Object.Monitors.Add(secondary);
        NotifyMonitorChange(environment);
        await WaitAsync(() => environment.Control.Wallpapers.Any(player => player.Monitor?.DeviceId == secondary.DeviceId));
        Assert.AreEqual(basic.WallpaperUid, environment.Control.Wallpapers.Single(player => player.Monitor!.DeviceId == secondary.DeviceId).Data.WallpaperUid);
        Assert.AreSame(retained, environment.Control.GetPlayMode<IWallpaperLoopMode>(environment.Monitor));
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task RapidReconnect_CancelsAnOlderRestoreWithoutReplacingTheNewLoopWithNormal(WallpaperArrangement arrangement) {
        using var environment = new WallpaperWorkflowEnvironment();
        environment.Environment.Settings.Settings.WallpaperArrangement = arrangement;
        var monitor = environment.Environment.Monitors.Object.Monitors[0];
        var group = await CreateGroupAsync(environment);
        var saved = (await StartLoopAsync(environment, group.Id, monitor)).State;
        environment.Environment.Monitors.Object.Monitors.Clear();
        NotifyMonitorChange(environment);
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
        try {
            environment.Environment.Monitors.Object.Monitors.Add(monitor);
            NotifyMonitorChange(environment);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            environment.Environment.Monitors.Object.Monitors.Clear();
            NotifyMonitorChange(environment);
            environment.Environment.Monitors.Object.Monitors.Add(monitor);
            NotifyMonitorChange(environment);
            release.SetResult();
            await WaitAsync(() => environment.Control.GetPlayMode<IWallpaperLoopMode>(monitor)?.State.IsActive == true);
            AssertState(saved, environment.Control.GetPlayMode<IWallpaperLoopMode>(monitor)!.State);
            Assert.HasCount(1, environment.Control.Wallpapers);
            Assert.AreEqual(PlaybackMode.Loop, environment.Control.GetPlayMode(monitor));
        }
        finally { release.TrySetResult(); }
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task ManualGroupSelection_DuringReconnectCreation_IsNotCancelledByAnOlderNormalFallback(WallpaperArrangement arrangement) {
        using var environment = new WallpaperWorkflowEnvironment();
        environment.Environment.Settings.Settings.WallpaperArrangement = arrangement;
        var monitor = environment.Environment.Monitors.Object.Monitors[0];
        var group = await CreateGroupAsync(environment);
        var selected = new WallpaperLoopGroup { Name = "User selection", WallpaperUids = group.WallpaperUids };
        await environment.LoopStore.SaveAsync([group, selected]);
        await StartLoopAsync(environment, group.Id, monitor);
        environment.Environment.Monitors.Object.Monitors.Clear();
        NotifyMonitorChange(environment);
        var autoEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var userEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseAuto = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseUser = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken userToken = default;
        environment.BeforeCreateMode = (request, token) => {
            if (request is WallpaperModeRequest.Restore { UseSavedMode: true }) {
                autoEntered.TrySetResult();
                return releaseAuto.Task;
            }
            if (request is WallpaperModeRequest.Loop user && user.GroupId == selected.Id) {
                userToken = token;
                userEntered.TrySetResult();
                return releaseUser.Task;
            }
            return Task.CompletedTask;
        };
        Task? selecting = null;
        try {
            environment.Environment.Monitors.Object.Monitors.Add(monitor);
            NotifyMonitorChange(environment);
            await autoEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var operation = environment.Control.SetWallpaperAsync(new WallpaperModeRequest.Loop(selected.Id, 3600), monitor);
            selecting = operation;
            await userEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // 等旧自动恢复收尾，保留用户创建中的窗口，验证它没有被普通回退抢占
            await WaitForMonitorUpdateAsync(environment);
            Assert.IsFalse(userToken.IsCancellationRequested);
            releaseUser.SetResult();
            Assert.IsTrue((await operation.WaitAsync(TimeSpan.FromSeconds(5))).IsFinished);
            Assert.AreEqual(selected.Id, environment.Control.GetPlayMode<IWallpaperLoopMode>(monitor)!.State.GroupId);
            Assert.HasCount(1, environment.Control.Wallpapers);
        }
        finally {
            releaseAuto.TrySetResult();
            releaseUser.TrySetResult();
            if (selecting != null) await selecting.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DuplicateReconnect_FailedNewPlayerPreservesExistingPlayback_AndCanRetry(bool normal) {
        using var environment = new WallpaperWorkflowEnvironment();
        environment.Environment.Settings.Settings.WallpaperArrangement = WallpaperArrangement.Duplicate;
        var group = await CreateGroupAsync(environment);
        if (normal) await StartNormalAsync(environment, environment.Monitor);
        else await StartLoopAsync(environment, group.Id, environment.Monitor);
        var mode = environment.Control.GetPlayMode<IWallpaperPlayMode>(environment.Monitor)!;
        var saved = (mode as IWallpaperLoopMode)?.State;
        var retained = environment.Control.Wallpapers.Single();
        string uid = retained.Data.WallpaperUid;
        int created = environment.Players.Count;
        var secondary = AddSecondMonitor(environment);
        environment.FailPlayerStartForMonitor = monitor => monitor.DeviceId == secondary.DeviceId;

        NotifyMonitorChange(environment);
        await WaitForMonitorUpdateAsync(environment);

        Assert.HasCount(created + 1, environment.Players);
        var failed = environment.Players.Last();
        failed.Verify(player => player.ShowAsync(It.IsAny<CancellationToken>()), Times.Once);
        failed.Verify(player => player.Close(), Times.Once);
        Assert.AreSame(retained, environment.Control.Wallpapers.Single());
        Assert.AreSame(mode, environment.Control.GetPlayMode<IWallpaperPlayMode>(environment.Monitor));
        Assert.IsFalse(mode.StoppingToken.IsCancellationRequested);
        Assert.HasCount(1, LoadLayouts());
        if (saved != null) AssertState(saved, ((IWallpaperLoopMode)mode).State);
        // 同一连接集合的通知不重复创建失败的播放器，实际重连后才再次补屏
        NotifyMonitorChange(environment);
        await WaitForMonitorUpdateAsync(environment);
        Assert.HasCount(created + 1, environment.Players);

        environment.FailPlayerStartForMonitor = null;
        environment.Environment.Monitors.Object.Monitors.Remove(secondary);
        NotifyMonitorChange(environment);
        await WaitForMonitorUpdateAsync(environment);
        environment.Environment.Monitors.Object.Monitors.Add(secondary);
        NotifyMonitorChange(environment);
        await WaitForMonitorUpdateAsync(environment);

        Assert.HasCount(2, environment.Control.Wallpapers);
        Assert.IsTrue(environment.Control.Wallpapers.Any(player => ReferenceEquals(player, retained)));
        Assert.IsTrue(environment.Control.Wallpapers.All(player => player.Data.WallpaperUid == uid));
        Assert.AreSame(mode, environment.Control.GetPlayMode<IWallpaperPlayMode>(secondary));
        Assert.IsFalse(environment.Control.Wallpapers.Any(player => ReferenceEquals(player, failed.Object)));
        Assert.HasCount(2, LoadLayouts());
        if (saved != null) AssertState(saved, ((IWallpaperLoopMode)mode).State);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task ResolutionChange_UpdatesWindowsWithoutRecreatingPlayersOrModes(WallpaperArrangement arrangement) {
        using var environment = new WallpaperWorkflowEnvironment();
        var primary = environment.Monitor;
        var secondary = AddSecondMonitor(environment);
        NotifyMonitorChange(environment);
        await WaitForMonitorUpdateAsync(environment);
        environment.Environment.Settings.Settings.WallpaperArrangement = arrangement;
        var group = await CreateGroupAsync(environment);
        var first = await StartLoopAsync(environment, group.Id, primary);
        var second = arrangement == WallpaperArrangement.Per
            ? await StartLoopAsync(environment, group.Id, secondary) : first;
        var saved = first.State;
        var secondSaved = second.State;
        var players = environment.Control.Wallpapers.ToArray();
        int created = environment.Players.Count;
        byte[] layouts = File.ReadAllBytes(Constants.CommonPaths.WallpaperLayoutPath);
        byte[] catalog = File.ReadAllBytes(Constants.CommonPaths.WallpaperLoopsPath);
        primary.Bounds = new(0, 0, 1600, 900);
        secondary.Bounds = new(-1280, 0, 1280, 1024);
        environment.Environment.Monitors.SetupGet(manager => manager.VirtualScreenBounds).Returns(new System.Drawing.Rectangle(-1280, 0, 2880, 1024));
        environment.Native.Invocations.Clear();

        NotifyMonitorChange(environment);
        await WaitForMonitorUpdateAsync(environment);

        Assert.HasCount(created, environment.Players);
        Assert.HasCount(players.Length, environment.Control.Wallpapers);
        Assert.IsTrue(players.All(player => environment.Control.Wallpapers.Any(current => ReferenceEquals(current, player))));
        Assert.AreSame(first, environment.Control.GetPlayMode<IWallpaperLoopMode>(primary));
        Assert.AreSame(second, environment.Control.GetPlayMode<IWallpaperLoopMode>(secondary));
        AssertState(saved, first.State);
        AssertState(secondSaved, second.State);
        if (arrangement == WallpaperArrangement.Expand) {
            environment.Native.Verify(native => native.SetWindowPos(players[0].RealPlayerWindowHandle, 1, 0, 0, 2880, 1024, It.IsAny<int>()), Times.Once);
        }
        else {
            var primaryPlayer = players.Single(player => player.Monitor!.DeviceId == primary.DeviceId);
            var secondaryPlayer = players.Single(player => player.Monitor!.DeviceId == secondary.DeviceId);
            environment.Native.Verify(native => native.SetWindowPos(primaryPlayer.RealPlayerWindowHandle, 1, 1280, 0, 1600, 900, It.IsAny<int>()), Times.Once);
            environment.Native.Verify(native => native.SetWindowPos(secondaryPlayer.RealPlayerWindowHandle, 1, 0, 0, 1280, 1024, It.IsAny<int>()), Times.Once);
        }
        CollectionAssert.AreEqual(layouts, File.ReadAllBytes(Constants.CommonPaths.WallpaperLayoutPath));
        CollectionAssert.AreEqual(catalog, File.ReadAllBytes(Constants.CommonPaths.WallpaperLoopsPath));
    }

    private static Monitor AddSecondMonitor(WallpaperWorkflowEnvironment environment) {
        var monitor = new Monitor { DeviceId = "WORKFLOW-DISPLAY-2", Content = "Second display", Bounds = new(1920, 0, 1920, 1080) };
        environment.Environment.Monitors.Object.Monitors.Add(monitor);
        return monitor;
    }

    private static async Task<WallpaperLoopGroup> CreateGroupAsync(WallpaperWorkflowEnvironment environment) {
        var first = await environment.ImportAsync();
        var second = await environment.ImportAsync();
        var group = new WallpaperLoopGroup { Name = "Reconnect", WallpaperUids = [first.WallpaperUid, second.WallpaperUid] };
        await environment.LoopStore.SaveAsync([group]);
        return group;
    }

    private static async Task<IWallpaperLoopMode> StartLoopAsync(WallpaperWorkflowEnvironment environment, string group, IMonitor monitor) {
        Assert.IsTrue((await environment.Control.SetWallpaperAsync(new WallpaperModeRequest.Loop(group, 3600, true), monitor)).IsFinished);
        var loop = environment.Control.GetPlayMode<IWallpaperLoopMode>(monitor)!;
        Assert.IsTrue(await loop.NextAsync());
        Assert.IsTrue(loop.SetPaused(true));
        return loop;
    }

    private static async Task<IWpBasicData> StartNormalAsync(WallpaperWorkflowEnvironment environment, IMonitor monitor) {
        var basic = await environment.ImportAsync();
        Assert.IsTrue((await environment.Control.SetWallpaperAsync(new WallpaperModeRequest.Normal(new WpPlayerData {
            WallpaperUid = basic.WallpaperUid, FilePath = basic.FilePath, FolderPath = basic.FolderPath, RType = RuntimeType.RImage
        }), monitor)).IsFinished);
        return basic;
    }

    private static void NotifyMonitorChange(WallpaperWorkflowEnvironment environment) =>
        environment.Environment.Monitors.Raise(manager => manager.MonitorUpdated += null, EventArgs.Empty);

    // 回调会异步读取素材，等本轮收尾后再断言失败清理及最终保存结果
    private static Task WaitForMonitorUpdateAsync(WallpaperWorkflowEnvironment environment) {
        var depth = environment.Control.GetType().GetField("_layoutRestoreDepth", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        return WaitAsync(() => (int)depth.GetValue(environment.Control)! == 0);
    }

    private static List<WallpaperLayout> LoadLayouts() =>
        JsonSaver.Load<List<WallpaperLayout>>(Constants.CommonPaths.WallpaperLayoutPath, WallpaperLayoutContext.Default)!;

    private static async Task WaitAsync(Func<bool> condition) {
        var elapsed = Stopwatch.StartNew();
        while (!condition()) {
            if (elapsed.Elapsed >= TimeSpan.FromSeconds(5)) Assert.Fail("The reconnected display did not regain its wallpaper.");
            await Task.Delay(10);
        }
    }

    private static void AssertState(WallpaperLoopState expected, WallpaperLoopState actual) {
        Assert.AreEqual(expected.GroupId, actual.GroupId);
        Assert.AreEqual(expected.WallpaperUid, actual.WallpaperUid);
        Assert.AreEqual(expected.IntervalSeconds, actual.IntervalSeconds);
        Assert.AreEqual(expected.IsRandom, actual.IsRandom);
        Assert.AreEqual(expected.IsPaused, actual.IsPaused);
    }
}
