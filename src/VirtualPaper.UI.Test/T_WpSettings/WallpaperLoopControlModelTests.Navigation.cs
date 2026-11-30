using Grpc.Core;
using Moq;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.UI.Test.T_WpSettings;

public partial class WallpaperLoopControlModelTests {
    [TestMethod]
    public async Task RandomDraft_IsPassedOnStart_WithoutStartingPlaybackWhileEditingIt() {
        await _model.LoadAsync(_monitor, CancellationToken.None);
        Assert.IsTrue(await _model.SetRandomAsync(true, CancellationToken.None));
        Assert.IsTrue(_model.IsRandom);
        _client.Verify(client => client.SetWallpaperLoopRandomAsync(It.IsAny<IMonitor>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
        _client.Setup(client => client.StartWallpaperLoopAsync(_monitor, _first.Id, 300, true, It.IsAny<CancellationToken>()))
            .Returns(() => { _state = new() { IsActive = true, GroupId = _first.Id, IsRandom = true }; return Success(); });
        Assert.IsTrue(await _model.PlayAsync(CancellationToken.None));
        Assert.IsTrue(_model.State.IsRandom);
        _client.Verify(client => client.StartWallpaperLoopAsync(_monitor, _first.Id, 300, true, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task PreviousAndOrderChange_PreserveThePausedStateAndStoredGroupCatalog() {
        _state = new() { IsActive = true, GroupId = _first.Id, WallpaperUid = "second", CanGoPrevious = true, IsPaused = true };
        await _model.LoadAsync(_monitor, CancellationToken.None);
        byte[] original = await File.ReadAllBytesAsync(Path.Combine(_root, "groups.json"));
        _client.Setup(client => client.SetWallpaperLoopRandomAsync(_monitor, true, It.IsAny<CancellationToken>()))
            .Returns(() => { _state = _state with { IsRandom = true }; return Success(); });
        _client.Setup(client => client.PreviousWallpaperLoopAsync(_monitor, It.IsAny<CancellationToken>()))
            .Returns(() => { _state = _state with { WallpaperUid = "first", CanGoPrevious = false }; return Success(); });
        Assert.IsTrue(await _model.SetRandomAsync(true, CancellationToken.None));
        Assert.IsTrue(_model.IsRandom);
        Assert.IsTrue(await _model.PreviousAsync(CancellationToken.None));
        Assert.AreEqual("first", _model.State.WallpaperUid);
        Assert.IsTrue(_model.State.IsPaused);
        Assert.IsFalse(await _model.PreviousAsync(CancellationToken.None));
        _client.Verify(client => client.PreviousWallpaperLoopAsync(_monitor, It.IsAny<CancellationToken>()), Times.Once);
        CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(Path.Combine(_root, "groups.json")));
    }

    [TestMethod]
    public async Task EditingAnotherGroupsRandomDraft_DoesNotChangeTheRunningGroup() {
        _state = new() { IsActive = true, GroupId = _first.Id };
        await _model.LoadAsync(_monitor, CancellationToken.None);
        _model.SelectedGroupId = _second.Id;
        Assert.IsTrue(await _model.SetRandomAsync(true, CancellationToken.None));
        await _model.RefreshAsync(CancellationToken.None);
        Assert.IsTrue(_model.IsRandom);
        Assert.IsFalse(_model.State.IsRandom);
        _client.Verify(client => client.SetWallpaperLoopRandomAsync(It.IsAny<IMonitor>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task FailedOrCancelledNavigation_ReleasesBusyStateAndPreservesStateUntilRetry(bool random, bool cancel) {
        _state = new() { IsActive = true, GroupId = _first.Id, WallpaperUid = "second", CanGoPrevious = true, IsPaused = true };
        await _model.LoadAsync(_monitor, CancellationToken.None);
        var original = _model.State;
        var pending = new TaskCompletionSource<Grpc_SetWallpaperResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        if (random)
            _client.Setup(client => client.SetWallpaperLoopRandomAsync(_monitor, true, cancellation.Token)).Returns(pending.Task);
        else
            _client.Setup(client => client.PreviousWallpaperLoopAsync(_monitor, cancellation.Token)).Returns(pending.Task);
        var operation = random ? _model.SetRandomAsync(true, cancellation.Token) : _model.PreviousAsync(cancellation.Token);
        try {
            Assert.IsTrue(_model.IsBusy);
            Assert.IsFalse(await _model.SetRandomAsync(true, CancellationToken.None));
            if (cancel) {
                cancellation.Cancel();
                pending.SetCanceled(cancellation.Token);
                await Assert.ThrowsAsync<OperationCanceledException>(() => operation.WaitAsync(timeout.Token));
            }
            else {
                var error = new RpcException(new Status(StatusCode.Unavailable, "The test connection was interrupted."));
                pending.SetException(error);
                Assert.AreSame(error, await Assert.ThrowsExactlyAsync<RpcException>(() => operation.WaitAsync(timeout.Token)));
            }
        }
        finally { pending.TrySetCanceled(); }
        Assert.IsFalse(_model.IsBusy);
        Assert.AreEqual(original, _model.State);
        Assert.IsFalse(_model.IsRandom);

        if (random) {
            _client.Setup(client => client.SetWallpaperLoopRandomAsync(_monitor, true, CancellationToken.None))
                .Returns(() => { _state = _state with { IsRandom = true }; return Success(); });
            Assert.IsTrue(await _model.SetRandomAsync(true, CancellationToken.None));
            Assert.IsTrue(_model.IsRandom);
        }
        else {
            _client.Setup(client => client.PreviousWallpaperLoopAsync(_monitor, CancellationToken.None))
                .Returns(() => { _state = _state with { WallpaperUid = "first", CanGoPrevious = false }; return Success(); });
            Assert.IsTrue(await _model.PreviousAsync(CancellationToken.None));
            Assert.AreEqual("first", _model.State.WallpaperUid);
        }
        Assert.IsTrue(_model.State.IsPaused);
        Assert.IsFalse(_model.IsBusy);
    }

    [TestMethod]
    public async Task PolicyPause_RemainsSeparateFromTheManualPauseCommand() {
        _state = new() { IsActive = true, GroupId = _first.Id, IsPolicyPaused = true };
        await _model.LoadAsync(_monitor, CancellationToken.None);
        _client.Setup(client => client.SetWallpaperLoopPausedAsync(_monitor, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns((IMonitor _, bool paused, CancellationToken _) => { _state = _state with { IsPaused = paused }; return Success(); });

        Assert.IsTrue(await _model.PlayAsync(CancellationToken.None));
        Assert.IsTrue(_model.State.IsPaused);
        Assert.IsTrue(_model.State.IsPolicyPaused);
        Assert.IsTrue(await _model.PlayAsync(CancellationToken.None));
        Assert.IsFalse(_model.State.IsPaused);
        Assert.IsTrue(_model.State.IsPolicyPaused);
        _state = _state with { IsPolicyPaused = false };
        await _model.RefreshAsync(CancellationToken.None);
        Assert.IsFalse(_model.State.IsPaused);
        Assert.IsFalse(_model.State.IsPolicyPaused);
        _client.Verify(client => client.SetWallpaperLoopPausedAsync(_monitor, true, It.IsAny<CancellationToken>()), Times.Once);
        _client.Verify(client => client.SetWallpaperLoopPausedAsync(_monitor, false, It.IsAny<CancellationToken>()), Times.Once);
        _client.Verify(client => client.StartWallpaperLoopAsync(It.IsAny<IMonitor>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task FailedRandomChange_ReflectsTheServerState_AndAllowsRetry() {
        _state = new() { IsActive = true, GroupId = _first.Id, CanGoPrevious = true };
        await _model.LoadAsync(_monitor, CancellationToken.None);
        _client.Setup(client => client.SetWallpaperLoopRandomAsync(_monitor, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Grpc_SetWallpaperResponse { IsFinished = false });
        Assert.IsFalse(await _model.SetRandomAsync(true, CancellationToken.None));
        Assert.IsFalse(_model.IsRandom);
        Assert.IsFalse(_model.IsBusy);
        _client.Setup(client => client.SetWallpaperLoopRandomAsync(_monitor, true, It.IsAny<CancellationToken>()))
            .Returns(() => { _state = _state with { IsRandom = true }; return Success(); });
        Assert.IsTrue(await _model.SetRandomAsync(true, CancellationToken.None));
        Assert.IsTrue(_model.IsRandom);
    }
}
