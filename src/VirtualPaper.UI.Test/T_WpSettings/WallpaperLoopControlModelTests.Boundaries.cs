using Moq;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using Monitor = VirtualPaper.Models.Cores.Monitor;

namespace VirtualPaper.UI.Test.T_WpSettings;

public partial class WallpaperLoopControlModelTests {
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EmptyGroupsOrAnUnknownSelection_DoNotDispatchPlayback(bool empty) {
        if (empty) await _store.SaveAsync([]);
        await _model.LoadAsync(_monitor, CancellationToken.None);
        if (!empty) _model.SelectedGroupId = "deleted-group";
        Assert.IsFalse(await _model.PlayAsync(CancellationToken.None));
        Assert.IsFalse(await _model.NextAsync(CancellationToken.None));
        Assert.IsFalse(await _model.StopAsync(CancellationToken.None));
        Assert.IsFalse(_model.IsBusy);
        _client.Verify(client => client.StartWallpaperLoopAsync(It.IsAny<IMonitor>(), It.IsAny<string>(), It.IsAny<int>(), false, It.IsAny<CancellationToken>()), Times.Never);
        _client.Verify(client => client.NextWallpaperLoopAsync(It.IsAny<IMonitor>(), It.IsAny<CancellationToken>()), Times.Never);
        _client.Verify(client => client.StopWallpaperLoopAsync(It.IsAny<IMonitor>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SelectingAnotherGroup_StartsItInsteadOfPausingTheCurrentGroup() {
        _state = new() { IsActive = true, GroupId = _first.Id, IntervalSeconds = 10 };
        await _model.LoadAsync(_monitor, CancellationToken.None);
        _model.SelectedGroupId = _second.Id;
        _model.IntervalSeconds = 17;
        _client.Setup(client => client.StartWallpaperLoopAsync(_monitor, _second.Id, 17, false, It.IsAny<CancellationToken>()))
            .Returns(() => { _state = new() { IsActive = true, GroupId = _second.Id, IntervalSeconds = 17 }; return Success(); });
        Assert.IsTrue(await _model.PlayAsync(CancellationToken.None));
        Assert.AreEqual(_second.Id, _model.State.GroupId);
        Assert.AreEqual(17, _model.State.IntervalSeconds);
        _client.Verify(client => client.SetWallpaperLoopPausedAsync(It.IsAny<IMonitor>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task TargetChangedDuringACommand_CannotBeOverwrittenByItsOldTargetRefresh() {
        await _model.LoadAsync(_monitor, CancellationToken.None);
        var pending = new TaskCompletionSource<Grpc_SetWallpaperResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _client.Setup(client => client.StartWallpaperLoopAsync(_monitor, _first.Id, 300, false, It.IsAny<CancellationToken>())).Returns(pending.Task);
        var starting = _model.PlayAsync(CancellationToken.None);
        var other = new Monitor { DeviceId = "other" };
        var latest = new WallpaperLoopState { IsActive = true, GroupId = _second.Id, IntervalSeconds = 90 };
        _client.Setup(client => client.GetWallpaperLoopStateAsync(other, It.IsAny<CancellationToken>())).ReturnsAsync(latest);
        await _model.SetTargetAsync(other, CancellationToken.None);
        pending.SetResult(new() { IsFinished = true });
        Assert.IsTrue(await starting);
        Assert.AreSame(other, _model.Target);
        Assert.AreEqual(latest, _model.State);
        Assert.AreEqual(_second.Id, _model.SelectedGroupId);
        Assert.AreEqual(90, _model.IntervalSeconds);
        Assert.IsFalse(_model.IsBusy);
        _client.Verify(client => client.GetWallpaperLoopStateAsync(_monitor, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task ClearingTheTarget_InvalidatesAnOlderRefreshWithoutRestoringItsState() {
        await _model.LoadAsync(_monitor, CancellationToken.None);
        var pending = new TaskCompletionSource<WallpaperLoopState>(TaskCreationOptions.RunContinuationsAsynchronously);
        _client.Setup(client => client.GetWallpaperLoopStateAsync(_monitor, It.IsAny<CancellationToken>())).Returns(pending.Task);
        var refresh = _model.RefreshAsync(CancellationToken.None);
        await _model.SetTargetAsync(null, CancellationToken.None);
        pending.SetResult(new() { IsActive = true, GroupId = _second.Id });
        await refresh;
        Assert.IsNull(_model.Target);
        Assert.IsFalse(_model.State.IsActive);
        Assert.IsFalse(await _model.NextAsync(CancellationToken.None));
    }

    [TestMethod]
    public async Task ConcurrentRefreshes_OnTheSameTarget_KeepOnlyTheLatestStateAndPreserveAnotherGroupsDraft() {
        _state = new() { IsActive = true, GroupId = _first.Id };
        await _model.LoadAsync(_monitor, CancellationToken.None);
        _model.SelectedGroupId = _second.Id;
        _model.IntervalSeconds = 23;
        var first = new TaskCompletionSource<WallpaperLoopState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<WallpaperLoopState>(TaskCreationOptions.RunContinuationsAsynchronously);
        _client.SetupSequence(client => client.GetWallpaperLoopStateAsync(_monitor, It.IsAny<CancellationToken>())).Returns(first.Task).Returns(second.Task);
        var earlier = _model.RefreshAsync(CancellationToken.None);
        var later = _model.RefreshAsync(CancellationToken.None);
        var latest = new WallpaperLoopState { IsActive = true, GroupId = _first.Id, IsPaused = true, WallpaperUid = "latest" };
        second.SetResult(latest);
        await later;
        first.SetResult(new() { IsActive = true, GroupId = _first.Id, WallpaperUid = "old" });
        await earlier;
        Assert.AreEqual(latest, _model.State);
        Assert.AreEqual(_second.Id, _model.SelectedGroupId);
        Assert.AreEqual(23, _model.IntervalSeconds);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RefreshSynchronizesTheActiveInterval_ButPreservesAnotherGroupsDraft(bool editingAnotherGroup) {
        _state = new() { IsActive = true, GroupId = _first.Id, IntervalSeconds = 10 };
        await _model.LoadAsync(_monitor, CancellationToken.None);
        if (editingAnotherGroup) { _model.SelectedGroupId = _second.Id; _model.IntervalSeconds = 23; }
        _state = _state with { IntervalSeconds = 90 };
        await _model.RefreshAsync(CancellationToken.None);
        Assert.AreEqual(editingAnotherGroup ? 23 : 90, _model.IntervalSeconds);
        Assert.AreEqual(editingAnotherGroup ? _second.Id : _first.Id, _model.SelectedGroupId);
    }

    [TestMethod]
    public async Task CancelledCommand_ReleasesTheBusyGate_AndAllowsRetry() {
        await _model.LoadAsync(_monitor, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        _client.Setup(client => client.StartWallpaperLoopAsync(_monitor, _first.Id, 300, false, cancellation.Token))
            .Returns(Task.FromCanceled<Grpc_SetWallpaperResponse>(cancellation.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => _model.PlayAsync(cancellation.Token));
        Assert.IsFalse(_model.IsBusy);
        Assert.IsFalse(_model.State.IsActive);
        _client.Setup(client => client.StartWallpaperLoopAsync(_monitor, _first.Id, 300, false, CancellationToken.None)).Returns(Success());
        Assert.IsTrue(await _model.PlayAsync(CancellationToken.None));
    }

    [TestMethod]
    public async Task AFailedRefreshAfterSuccessfulStart_ReleasesTheGate_AndCanRefreshWithoutStartingAgain() {
        await _model.LoadAsync(_monitor, CancellationToken.None);
        _client.Setup(client => client.StartWallpaperLoopAsync(_monitor, _first.Id, 300, false, It.IsAny<CancellationToken>()))
            .Returns(() => { _state = new() { IsActive = true, GroupId = _first.Id }; return Success(); });
        _client.Setup(client => client.GetWallpaperLoopStateAsync(_monitor, It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("Disconnected"));
        await Assert.ThrowsExactlyAsync<IOException>(() => _model.PlayAsync(CancellationToken.None));
        Assert.IsFalse(_model.IsBusy);
        _client.Setup(client => client.GetWallpaperLoopStateAsync(_monitor, It.IsAny<CancellationToken>())).ReturnsAsync(() => _state);
        await _model.RefreshAsync(CancellationToken.None);
        Assert.IsTrue(_model.State.IsActive);
        Assert.AreEqual(_first.Id, _model.State.GroupId);
        _client.Verify(client => client.StartWallpaperLoopAsync(_monitor, _first.Id, 300, false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task CancelledLoading_DoesNotContactCoreOrChangeTheStoredGroups() {
        byte[] bytes = await File.ReadAllBytesAsync(Path.Combine(_root, "groups.json"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => _model.LoadAsync(_monitor, cancellation.Token));
        _client.VerifyNoOtherCalls();
        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(Path.Combine(_root, "groups.json")));
    }
}
