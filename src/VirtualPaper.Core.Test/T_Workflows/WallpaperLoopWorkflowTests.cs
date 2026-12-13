using Grpc.Core;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Models.Cores;
using Monitor = VirtualPaper.Models.Cores.Monitor;

namespace VirtualPaper.Core.Test.T_Workflows;

[TestClass]
[DoNotParallelize]
public class WallpaperLoopWorkflowTests {
    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task AllStartupPlayersFail_StopsAfterOnePass_AndCanBeStartedAgain(WallpaperArrangement arrangement) {
        using var environment = new WallpaperWorkflowEnvironment();
        environment.Environment.Settings.Settings.WallpaperArrangement = arrangement;
        var first = await environment.ImportAsync();
        var second = await environment.ImportAsync();
        var group = new WallpaperLoopGroup { Name = "Failed startup", WallpaperUids = [first.WallpaperUid, second.WallpaperUid] };
        await environment.LoopStore.SaveAsync([group]);
        environment.FailPlayerStart = true;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        Assert.IsFalse((await environment.Client.StartWallpaperLoopAsync(environment.Monitor, group.Id, 3600, timeout.Token)).IsFinished);

        Assert.HasCount(2, environment.Players);
        Assert.IsEmpty(environment.Control.Wallpapers);
        Assert.IsFalse(environment.Control.HasPlayModes);
        environment.FailPlayerStart = false;
        Assert.IsTrue((await environment.Client.StartWallpaperLoopAsync(environment.Monitor, group.Id, 3600, timeout.Token)).IsFinished);
        Assert.AreEqual(first.WallpaperUid, environment.Control.Wallpapers.Single().Data.WallpaperUid);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task StartupFailure_TriesTheNextGroupMember_ThroughTheSharedControlEntry(WallpaperArrangement arrangement) {
        using var environment = new WallpaperWorkflowEnvironment();
        environment.Environment.Settings.Settings.WallpaperArrangement = arrangement;
        var first = await environment.ImportAsync();
        var second = await environment.ImportAsync();
        var group = new WallpaperLoopGroup { Name = "Startup fallback", WallpaperUids = [first.WallpaperUid, second.WallpaperUid] };
        await environment.LoopStore.SaveAsync([group]);
        byte[] catalog = File.ReadAllBytes(Constants.CommonPaths.WallpaperLoopsPath);
        environment.FailPlayerStartForMonitor = _ => environment.Players.Last().Object.Data.WallpaperUid == first.WallpaperUid;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        Assert.IsTrue((await environment.Client.StartWallpaperLoopAsync(environment.Monitor, group.Id, 3600, timeout.Token)).IsFinished);

        var state = await environment.Client.GetWallpaperLoopStateAsync(environment.Monitor, timeout.Token);
        Assert.AreEqual(second.WallpaperUid, state.WallpaperUid);
        Assert.IsTrue(state.IsActive);
        Assert.IsFalse(state.IsPaused);
        Assert.IsFalse(state.HasError);
        Assert.HasCount(2, environment.Players);
        Assert.AreEqual(second.WallpaperUid, environment.Control.Wallpapers.Single().Data.WallpaperUid);
        CollectionAssert.AreEqual(catalog, File.ReadAllBytes(Constants.CommonPaths.WallpaperLoopsPath));
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task SavedGroupEdit_TakesEffectOnNextRpcSelection_WithoutReplacingTheMode(WallpaperArrangement arrangement) {
        using var environment = new WallpaperWorkflowEnvironment();
        environment.Environment.Settings.Settings.WallpaperArrangement = arrangement;
        var first = await environment.ImportAsync();
        var second = await environment.ImportAsync();
        var group = new WallpaperLoopGroup { Name = "Editable", WallpaperUids = [first.WallpaperUid, second.WallpaperUid] };
        await environment.LoopStore.SaveAsync([group]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var client = environment.Client;
        var monitor = environment.Monitor;
        Assert.IsTrue((await client.StartWallpaperLoopAsync(monitor, group.Id, 3600, timeout.Token)).IsFinished);
        Assert.IsTrue((await client.SetWallpaperLoopPausedAsync(monitor, true, timeout.Token)).IsFinished);
        var mode = environment.Control.GetPlayMode<VirtualPaper.Factories.Interfaces.IWallpaperLoopMode>(monitor);
        var players = environment.Control.Wallpapers.ToArray();
        var added = await environment.ImportAsync();
        await new WallpaperLoopStore(Constants.CommonPaths.WallpaperLoopsPath)
            .SaveAsync([group with { WallpaperUids = [first.WallpaperUid, added.WallpaperUid] }]);
        await client.RefreshWallpaperLoopGroupsAsync(timeout.Token);
        byte[] catalog = File.ReadAllBytes(Constants.CommonPaths.WallpaperLoopsPath);
        CollectionAssert.AreEqual(players, environment.Control.Wallpapers.ToArray());
        Assert.AreEqual(first.WallpaperUid, (await client.GetWallpaperLoopStateAsync(monitor, timeout.Token)).WallpaperUid);

        Assert.IsTrue((await client.NextWallpaperLoopAsync(monitor, timeout.Token)).IsFinished);

        var state = await client.GetWallpaperLoopStateAsync(monitor, timeout.Token);
        Assert.AreEqual(added.WallpaperUid, state.WallpaperUid);
        Assert.AreSame(mode, environment.Control.GetPlayMode<VirtualPaper.Factories.Interfaces.IWallpaperLoopMode>(monitor));
        Assert.IsTrue(state.IsPaused);
        Assert.AreEqual(3600, state.IntervalSeconds);
        CollectionAssert.AreEqual(catalog, File.ReadAllBytes(Constants.CommonPaths.WallpaperLoopsPath));
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task NamedPipe_RandomStartPreviousAndOrderChanges_PreservePauseAndGroupFiles(WallpaperArrangement arrangement) {
        using var environment = new WallpaperWorkflowEnvironment();
        environment.Environment.Settings.Settings.WallpaperArrangement = arrangement;
        var first = await environment.ImportAsync();
        var second = await environment.ImportAsync();
        var group = new WallpaperLoopGroup { Name = "Random pipe playlist", WallpaperUids = [first.WallpaperUid, second.WallpaperUid] };
        await environment.LoopStore.SaveAsync([group]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var client = environment.Client;
        var monitor = environment.Monitor;
        Assert.IsTrue((await client.StartWallpaperLoopAsync(monitor, group.Id, 3600, true, timeout.Token)).IsFinished);
        var started = await client.GetWallpaperLoopStateAsync(monitor, timeout.Token);
        Assert.IsTrue(started.IsRandom);
        Assert.IsFalse(started.CanGoPrevious);
        Assert.IsTrue((await client.SetWallpaperLoopPausedAsync(monitor, true, timeout.Token)).IsFinished);
        Assert.IsTrue((await client.NextWallpaperLoopAsync(monitor, timeout.Token)).IsFinished);
        var next = await client.GetWallpaperLoopStateAsync(monitor, timeout.Token);
        Assert.AreNotEqual(started.WallpaperUid, next.WallpaperUid);
        Assert.IsTrue(next.CanGoPrevious);
        Assert.IsTrue((await client.PreviousWallpaperLoopAsync(monitor, timeout.Token)).IsFinished);
        var previous = await client.GetWallpaperLoopStateAsync(monitor, timeout.Token);
        Assert.AreEqual(started.WallpaperUid, previous.WallpaperUid);
        Assert.IsTrue(previous.IsPaused);
        Assert.IsFalse(previous.CanGoPrevious);
        Assert.IsTrue((await client.NextWallpaperLoopAsync(monitor, timeout.Token)).IsFinished);
        Assert.AreEqual(next.WallpaperUid, (await client.GetWallpaperLoopStateAsync(monitor, timeout.Token)).WallpaperUid);
        var players = environment.Control.Wallpapers.ToArray();
        Assert.IsTrue((await client.SetWallpaperLoopRandomAsync(monitor, false, timeout.Token)).IsFinished);
        var sequential = await client.GetWallpaperLoopStateAsync(monitor, timeout.Token);
        Assert.IsFalse(sequential.IsRandom);
        Assert.IsTrue(sequential.IsPaused);
        CollectionAssert.AreEqual(players, environment.Control.Wallpapers.ToArray());
        var stored = (await environment.LoopStore.LoadAsync()).Single();
        CollectionAssert.AreEqual(group.WallpaperUids, stored.WallpaperUids);
        Assert.AreEqual(group.Id, stored.Id);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task NamedPipe_StartPauseNextResumeAndStop_PreserveGroupsAndCurrentPlayers(WallpaperArrangement arrangement) {
        using var environment = new WallpaperWorkflowEnvironment();
        environment.Environment.Settings.Settings.WallpaperArrangement = arrangement;
        var first = await environment.ImportAsync();
        var second = await environment.ImportAsync();
        var group = new WallpaperLoopGroup { Name = "Pipe playlist", WallpaperUids = [first.WallpaperUid, second.WallpaperUid] };
        await environment.LoopStore.SaveAsync([group]);
        var client = environment.Client;
        var monitor = environment.Monitor;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        Assert.IsTrue((await client.StartWallpaperLoopAsync(monitor, group.Id, 3600, timeout.Token)).IsFinished);
        var started = await client.GetWallpaperLoopStateAsync(monitor, timeout.Token);
        Assert.IsTrue(started.IsActive);
        Assert.AreEqual(group.Id, started.GroupId);
        Assert.AreEqual(3600, started.IntervalSeconds);
        Assert.AreEqual(first.WallpaperUid, started.WallpaperUid);
        Assert.IsTrue((await client.SetWallpaperLoopPausedAsync(monitor, true, timeout.Token)).IsFinished);
        Assert.IsTrue((await client.GetWallpaperLoopStateAsync(monitor, timeout.Token)).IsPaused);
        Assert.IsTrue((await client.NextWallpaperLoopAsync(monitor, timeout.Token)).IsFinished);
        var next = await client.GetWallpaperLoopStateAsync(monitor, timeout.Token);
        Assert.AreEqual(second.WallpaperUid, next.WallpaperUid);
        Assert.IsTrue(next.IsPaused);
        Assert.IsTrue((await client.SetWallpaperLoopPausedAsync(monitor, false, timeout.Token)).IsFinished);
        Assert.IsFalse((await client.GetWallpaperLoopStateAsync(monitor, timeout.Token)).IsPaused);
        var players = environment.Control.Wallpapers.ToArray();

        Assert.IsTrue((await client.StopWallpaperLoopAsync(monitor, timeout.Token)).IsFinished);

        Assert.IsFalse((await client.GetWallpaperLoopStateAsync(monitor, timeout.Token)).IsActive);
        Assert.AreEqual(PlaybackMode.Normal, environment.Control.GetPlayMode(monitor));
        CollectionAssert.AreEqual(players, environment.Control.Wallpapers.ToArray());
        var stored = (await environment.LoopStore.LoadAsync()).Single();
        CollectionAssert.AreEqual(group.WallpaperUids, stored.WallpaperUids);
        Assert.AreEqual(group.Id, stored.Id);
    }

    [TestMethod]
    public async Task NamedPipe_UnavailableMembersReportPausedError_AndManualNextCanRecover() {
        using var environment = new WallpaperWorkflowEnvironment();
        var data = await environment.ImportAsync();
        var group = new WallpaperLoopGroup { Name = "Recoverable", WallpaperUids = [data.WallpaperUid] };
        await environment.LoopStore.SaveAsync([group]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var client = environment.Client;
        Assert.IsTrue((await client.StartWallpaperLoopAsync(environment.Monitor, group.Id, 3600, timeout.Token)).IsFinished);
        var player = environment.Control.Wallpapers.Single();
        byte[] bytes = await File.ReadAllBytesAsync(data.FilePath);
        File.Delete(data.FilePath);

        Assert.IsFalse((await client.NextWallpaperLoopAsync(environment.Monitor, timeout.Token)).IsFinished);
        var failed = await client.GetWallpaperLoopStateAsync(environment.Monitor, timeout.Token);
        Assert.IsTrue(failed.IsActive);
        Assert.IsTrue(failed.IsPaused);
        Assert.IsTrue(failed.HasError);
        Assert.AreSame(player, environment.Control.Wallpapers.Single());
        await File.WriteAllBytesAsync(data.FilePath, bytes);

        Assert.IsTrue((await client.NextWallpaperLoopAsync(environment.Monitor, timeout.Token)).IsFinished);
        var recovered = await client.GetWallpaperLoopStateAsync(environment.Monitor, timeout.Token);
        Assert.IsFalse(recovered.HasError);
        Assert.IsTrue(recovered.IsPaused);
        Assert.AreEqual(data.WallpaperUid, recovered.WallpaperUid);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(86401)]
    public async Task InvalidInterval_IsRejectedByTheServer_WithoutChangingTheDesktop(int seconds) {
        using var environment = new WallpaperWorkflowEnvironment();
        var error = await Assert.ThrowsExactlyAsync<RpcException>(() =>
            environment.Client.StartWallpaperLoopAsync(environment.Monitor, "group", seconds, CancellationToken.None));
        Assert.AreEqual(StatusCode.InvalidArgument, error.StatusCode);
        Assert.IsEmpty(environment.Control.Wallpapers);
    }

    [TestMethod]
    public async Task MissingTarget_DoesNotFallBackToChangingThePrimaryDisplay() {
        using var environment = new WallpaperWorkflowEnvironment();
        var target = new Monitor { DeviceId = "removed-display" };
        var error = await Assert.ThrowsExactlyAsync<RpcException>(() =>
            environment.Client.StartWallpaperLoopAsync(target, "group", 10, CancellationToken.None));
        Assert.AreEqual(StatusCode.NotFound, error.StatusCode);
        Assert.IsEmpty(environment.Control.Wallpapers);
    }
}
