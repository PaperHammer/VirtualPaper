using System.Text.Json;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Common.Utils.Storage;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores;
using Monitor = VirtualPaper.Models.Cores.Monitor;

namespace VirtualPaper.Core.Test.T_Workflows;

[TestClass]
[DoNotParallelize]
public class WallpaperLoopPersistenceTests {
    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task Restart_RestoresTheSavedLoopDirectly_WithoutStartingANormalPlayer(WallpaperArrangement arrangement) {
        using var environment = new WallpaperWorkflowEnvironment();
        environment.Environment.Settings.Settings.WallpaperArrangement = arrangement;
        if (arrangement != WallpaperArrangement.Per) environment.Environment.Monitors.Object.Monitors.Add(new() {
            DeviceId = "WORKFLOW-DISPLAY-2", Content = "Second display",
            Bounds = new System.Drawing.Rectangle(1920, 0, 1920, 1080)
        });
        environment.Environment.Settings.Save<Models.Cores.Interfaces.ISettings>();
        var first = await environment.ImportAsync();
        var second = await environment.ImportAsync();
        var group = new WallpaperLoopGroup { Name = "Saved loop", WallpaperUids = [first.WallpaperUid, second.WallpaperUid] };
        await environment.LoopStore.SaveAsync([group]);
        Assert.IsTrue((await environment.Control.SetWallpaperAsync(new WallpaperModeRequest.Loop(group.Id, 86400, true), environment.Monitor)).IsFinished);
        var loop = environment.Control.GetPlayMode<IWallpaperLoopMode>(environment.Monitor)!;
        Assert.IsTrue(await loop.NextAsync());
        Assert.IsTrue(loop.SetPaused(true));
        var saved = loop.State;
        byte[] layoutBytes = File.ReadAllBytes(Constants.CommonPaths.WallpaperLayoutPath);
        byte[] groupBytes = File.ReadAllBytes(Path.Combine(environment.Environment.Root, "wallpaper_loops.json"));
        int oldPlayerCount = environment.Players.Count;

        environment.RestartCore();

        CollectionAssert.AreEqual(layoutBytes, File.ReadAllBytes(Constants.CommonPaths.WallpaperLayoutPath), "Shutdown must retain the saved mode.");
        Assert.IsEmpty(environment.Control.Wallpapers);
        Assert.IsTrue((await environment.Control.RestoreWallpaperAsync()).IsFinished);
        var restored = environment.Control.GetPlayMode<IWallpaperLoopMode>(environment.Monitor)!;
        Assert.IsNotNull(restored);
        Assert.AreEqual(saved.GroupId, restored.State.GroupId);
        Assert.AreEqual(saved.WallpaperUid, restored.State.WallpaperUid);
        Assert.AreEqual(86400, restored.State.IntervalSeconds);
        Assert.IsTrue(restored.State.IsRandom);
        Assert.IsTrue(restored.State.IsPaused);
        Assert.IsFalse(restored.State.IsPolicyPaused);
        Assert.IsFalse(restored.State.CanGoPrevious);
        Assert.AreEqual(environment.Control.Wallpapers.Count, environment.Players.Count - oldPlayerCount, "No temporary normal player should precede the loop.");
        CollectionAssert.AreEqual(groupBytes, File.ReadAllBytes(Path.Combine(environment.Environment.Root, "wallpaper_loops.json")));
        Assert.IsTrue(File.Exists(first.FilePath));
        Assert.IsTrue(File.Exists(second.FilePath));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Restart_RestoresBothIndependentTargets_AndRetainsAnUnavailableTargetUntilRepairOrClose(bool closeUnavailable) {
        using var environment = new WallpaperWorkflowEnvironment();
        var other = new Monitor {
            DeviceId = "WORKFLOW-DISPLAY-2", Content = "Second display",
            Bounds = new System.Drawing.Rectangle(1920, 0, 1920, 1080)
        };
        environment.Environment.Monitors.Object.Monitors.Add(other);
        var first = await environment.ImportAsync();
        var second = await environment.ImportAsync();
        var firstGroup = new WallpaperLoopGroup { Name = "First display", WallpaperUids = [first.WallpaperUid] };
        var secondGroup = new WallpaperLoopGroup { Name = "Second display", WallpaperUids = [second.WallpaperUid] };
        await environment.LoopStore.SaveAsync([firstGroup, secondGroup]);
        Assert.IsTrue((await environment.Control.SetWallpaperAsync(new WallpaperModeRequest.Loop(firstGroup.Id, 86400), environment.Monitor)).IsFinished);
        Assert.IsTrue((await environment.Control.SetWallpaperAsync(new WallpaperModeRequest.Loop(secondGroup.Id, 43200, true), other)).IsFinished);
        Assert.IsTrue(environment.Control.GetPlayMode<IWallpaperLoopMode>(other)!.SetPaused(true));
        environment.RestartCore();

        Assert.IsTrue((await environment.Control.RestoreWallpaperAsync()).IsFinished);

        var primary = environment.Control.GetPlayMode<IWallpaperLoopMode>(environment.Monitor)!.State;
        var secondary = environment.Control.GetPlayMode<IWallpaperLoopMode>(other)!.State;
        Assert.AreEqual(firstGroup.Id, primary.GroupId);
        Assert.AreEqual(secondGroup.Id, secondary.GroupId);
        Assert.IsFalse(primary.IsPaused);
        Assert.IsTrue(secondary.IsPaused);
        Assert.IsTrue(secondary.IsRandom);
        Assert.AreEqual(43200, secondary.IntervalSeconds);
        Assert.HasCount(2, JsonSaver.Load<List<WallpaperLayout>>(Constants.CommonPaths.WallpaperLayoutPath, WallpaperLayoutContext.Default));

        var media = File.ReadAllBytes(first.FilePath);
        File.Delete(first.FilePath);
        environment.RestartCore();
        Assert.IsFalse((await environment.Control.RestoreWallpaperAsync()).IsFinished);
        Assert.IsNull(environment.Control.GetPlayMode(environment.Monitor));
        Assert.AreEqual(PlaybackMode.Loop, environment.Control.GetPlayMode(other));
        Assert.IsTrue(environment.Control.GetPlayMode<IWallpaperLoopMode>(other)!.SetPaused(false));
        Assert.HasCount(2, JsonSaver.Load<List<WallpaperLayout>>(Constants.CommonPaths.WallpaperLayoutPath, WallpaperLayoutContext.Default));
        if (closeUnavailable) environment.Control.CloseWallpaper(environment.Monitor);
        File.WriteAllBytes(first.FilePath, media);
        environment.RestartCore();
        Assert.IsTrue((await environment.Control.RestoreWallpaperAsync()).IsFinished);
        Assert.AreEqual(closeUnavailable ? null : PlaybackMode.Loop, environment.Control.GetPlayMode(environment.Monitor));
        Assert.AreEqual(PlaybackMode.Loop, environment.Control.GetPlayMode(other));
    }

    [TestMethod]
    [DataRow("missing-member")]
    [DataRow("disabled-member")]
    [DataRow("deleted-group")]
    [DataRow("empty-group")]
    [DataRow("bad-state")]
    [DataRow("invalid-options")]
    [DataRow("missing-parameters")]
    [DataRow("future-version")]
    public async Task StaleOrInvalidState_UsesAnotherMemberOrFallsBackToTheCurrentWallpaper(string fault) {
        using var environment = new WallpaperWorkflowEnvironment();
        var first = await environment.ImportAsync();
        var second = await environment.ImportAsync();
        var group = new WallpaperLoopGroup { Name = "Recoverable loop", WallpaperUids = [first.WallpaperUid, second.WallpaperUid] };
        await environment.LoopStore.SaveAsync([group]);
        Assert.IsTrue((await environment.Control.SetWallpaperAsync(new WallpaperModeRequest.Loop(group.Id, 86400), environment.Monitor)).IsFinished);
        if (fault == "missing-member") File.Delete(first.FilePath);
        if (fault == "disabled-member") await environment.LoopStore.SaveAsync([group with { DisabledWallpaperUids = [first.WallpaperUid] }]);
        if (fault == "deleted-group") await environment.LoopStore.SaveAsync([]);
        if (fault == "empty-group") await environment.LoopStore.SaveAsync([group with { DisabledWallpaperUids = group.WallpaperUids }]);
        if (fault is "bad-state" or "future-version" or "invalid-options" or "missing-parameters") {
            var layout = environment.Environment.Settings.WallpaperLayouts.Single();
            layout.PlayMode = fault switch {
                "bad-state" => JsonSerializer.SerializeToElement("invalid"),
                "invalid-options" => JsonSerializer.SerializeToElement(new { Version = 1, Mode = "Loop", Parameters = new { GroupId = group.Id, IntervalSeconds = 0 } }),
                "missing-parameters" => JsonSerializer.SerializeToElement(new { Version = 1, Mode = "Loop", Parameters = new { } }),
                _ => JsonSerializer.SerializeToElement(new { Version = 99, Mode = "Loop", Parameters = new { GroupId = group.Id } })
            };
            environment.Environment.Settings.Save<List<Models.Cores.Interfaces.IWallpaperLayout>>();
        }
        environment.RestartCore();

        Assert.IsTrue((await environment.Control.RestoreWallpaperAsync()).IsFinished);

        bool validLoop = fault is "missing-member" or "disabled-member";
        Assert.AreEqual(validLoop ? PlaybackMode.Loop : PlaybackMode.Normal, environment.Control.GetPlayMode(environment.Monitor));
        Assert.AreEqual(validLoop ? second.WallpaperUid : first.WallpaperUid, environment.Control.Wallpapers.Single().Data.WallpaperUid);
        if (!validLoop) Assert.IsNull(environment.Environment.Settings.WallpaperLayouts.Single().PlayMode);
    }

    [TestMethod]
    [DataRow("stop")]
    [DataRow("close")]
    [DataRow("apply")]
    public async Task StopOrClose_UpdatesTheSavedMode_AndOldLayoutsRemainCompatible(string action) {
        using var environment = new WallpaperWorkflowEnvironment();
        var wallpaper = await environment.ImportAsync();
        var group = new WallpaperLoopGroup { Name = "Disposable loop", WallpaperUids = [wallpaper.WallpaperUid] };
        await environment.LoopStore.SaveAsync([group]);
        Assert.IsTrue((await environment.Control.SetWallpaperAsync(new WallpaperModeRequest.Loop(group.Id), environment.Monitor)).IsFinished);
        bool close = action == "close";
        if (close) environment.Control.CloseAllWallpapers();
        else if (action == "apply") Assert.IsTrue((await environment.Control.SetWallpaperAsync(
            new WallpaperModeRequest.Normal(environment.Control.Wallpapers.Single().Data), environment.Monitor)).IsFinished);
        else Assert.IsTrue(await environment.Control.GetPlayMode<IWallpaperLoopMode>(environment.Monitor)!.StopLoopAsync());

        var layouts = JsonSaver.Load<List<WallpaperLayout>>(Constants.CommonPaths.WallpaperLayoutPath, WallpaperLayoutContext.Default);
        if (close) Assert.IsEmpty(layouts);
        else {
            Assert.IsNull(layouts.Single().PlayMode);
            Assert.DoesNotContain("PlayMode", File.ReadAllText(Constants.CommonPaths.WallpaperLayoutPath));
        }
        environment.RestartCore();
        Assert.IsTrue((await environment.Control.RestoreWallpaperAsync()).IsFinished);
        if (close) Assert.IsEmpty(environment.Control.Wallpapers);
        else Assert.AreEqual(PlaybackMode.Normal, environment.Control.GetPlayMode(environment.Monitor));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task CloseDuringRestore_DoesNotStartAFallbackOrKeepAStartupRecord(bool loop, bool allTargets) {
        using var environment = new WallpaperWorkflowEnvironment();
        var basic = await environment.ImportAsync();
        var group = new WallpaperLoopGroup { Name = "Closing during startup", WallpaperUids = [basic.WallpaperUid] };
        await environment.LoopStore.SaveAsync([group]);
        var request = loop ? (WallpaperModeRequest)new WallpaperModeRequest.Loop(group.Id)
            : new WallpaperModeRequest.Normal(new WpPlayerData {
                WallpaperUid = basic.WallpaperUid, FolderPath = basic.FolderPath, FilePath = basic.FilePath, RType = RuntimeType.RImage
            });
        Assert.IsTrue((await environment.Control.SetWallpaperAsync(request, environment.Monitor)).IsFinished);
        environment.RestartCore();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        environment.BeforeCreateMode = (value, _) => {
            if (value is WallpaperModeRequest.Restore { UseSavedMode: var saved } && saved == loop) {
                entered.TrySetResult();
                return release.Task;
            }
            return Task.CompletedTask;
        };
        int oldPlayers = environment.Players.Count;
        var restoring = environment.Control.RestoreWallpaperAsync();
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (allTargets) environment.Control.CloseAllWallpapers(); else environment.Control.CloseWallpaper(environment.Monitor);
            Assert.IsFalse((await restoring.WaitAsync(TimeSpan.FromSeconds(5))).IsFinished);
            Assert.IsEmpty(environment.Control.Wallpapers);
            Assert.HasCount(oldPlayers, environment.Players, "Closing must not dispatch a normal fallback player.");
            Assert.IsEmpty(JsonSaver.Load<List<WallpaperLayout>>(Constants.CommonPaths.WallpaperLayoutPath, WallpaperLayoutContext.Default));
        }
        finally {
            release.TrySetResult();
            await restoring.WaitAsync(TimeSpan.FromSeconds(5));
            environment.BeforeCreateMode = null;
        }
    }

    [TestMethod]
    public async Task FailedRestoreThatReplacesAnOldMode_CanStillUseTheNormalFallback() {
        using var environment = new WallpaperWorkflowEnvironment();
        var basic = await environment.ImportAsync();
        var group = new WallpaperLoopGroup { Name = "Fallback after failed replacement", WallpaperUids = [basic.WallpaperUid] };
        await environment.LoopStore.SaveAsync([group]);
        Assert.IsTrue((await environment.Control.SetWallpaperAsync(new WallpaperModeRequest.Normal(new WpPlayerData {
            WallpaperUid = basic.WallpaperUid, FolderPath = basic.FolderPath, FilePath = basic.FilePath, RType = RuntimeType.RImage3D
        }), environment.Monitor)).IsFinished);
        var saved = environment.Environment.Settings.WallpaperLayouts.Single();
        saved.PlayMode = JsonSerializer.SerializeToElement(new WallpaperModeSnapshot {
            Mode = PlaybackMode.Loop,
            Parameters = JsonSerializer.SerializeToElement(new WallpaperLoopResumeState { GroupId = group.Id, WallpaperUid = basic.WallpaperUid },
                WallpaperModeSnapshotContext.Default.WallpaperLoopResumeState)
        }, WallpaperModeSnapshotContext.Default.WallpaperModeSnapshot);
        environment.Environment.Settings.Save<List<Models.Cores.Interfaces.IWallpaperLayout>>();
        environment.BeforeCreateMode = (value, _) => {
            environment.FailPlayerStart = value is WallpaperModeRequest.Restore { UseSavedMode: true };
            return Task.CompletedTask;
        };

        Assert.IsTrue((await environment.Control.RestoreWallpaperAsync()).IsFinished);

        Assert.AreEqual(PlaybackMode.Normal, environment.Control.GetPlayMode(environment.Monitor));
        Assert.AreEqual(RuntimeType.RImage3D, environment.Control.Wallpapers.Single().Data.RType);
        Assert.IsNull(environment.Environment.Settings.WallpaperLayouts.Single().PlayMode);
        Assert.IsNull(JsonSaver.Load<List<WallpaperLayout>>(Constants.CommonPaths.WallpaperLayoutPath, WallpaperLayoutContext.Default).Single().PlayMode);
    }

    [TestMethod]
    public async Task AllMembersUnavailable_RetainsTheSavedRecordForALaterRepair() {
        using var environment = new WallpaperWorkflowEnvironment();
        var wallpaper = await environment.ImportAsync();
        var group = new WallpaperLoopGroup { Name = "Temporarily unavailable", WallpaperUids = [wallpaper.WallpaperUid] };
        await environment.LoopStore.SaveAsync([group]);
        Assert.IsTrue((await environment.Control.SetWallpaperAsync(new WallpaperModeRequest.Loop(group.Id), environment.Monitor)).IsFinished);
        var media = File.ReadAllBytes(wallpaper.FilePath);
        File.Delete(wallpaper.FilePath);
        var layout = File.ReadAllBytes(Constants.CommonPaths.WallpaperLayoutPath);
        environment.RestartCore();

        Assert.IsFalse((await environment.Control.RestoreWallpaperAsync()).IsFinished);
        Assert.IsEmpty(environment.Control.Wallpapers);
        CollectionAssert.AreEqual(layout, File.ReadAllBytes(Constants.CommonPaths.WallpaperLayoutPath));

        File.WriteAllBytes(wallpaper.FilePath, media);
        Assert.IsTrue((await environment.Control.RestoreWallpaperAsync()).IsFinished);
        Assert.AreEqual(PlaybackMode.Loop, environment.Control.GetPlayMode(environment.Monitor));
        Assert.AreEqual(wallpaper.WallpaperUid, environment.Control.Wallpapers.Single().Data.WallpaperUid);
    }
}
