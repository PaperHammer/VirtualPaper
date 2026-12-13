using Moq;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.WpSettingsPanel.Utils;
using Monitor = VirtualPaper.Models.Cores.Monitor;

namespace VirtualPaper.UI.Test.T_WpSettings;

[TestClass]
public partial class WallpaperLoopControlModelTests {
    [TestInitialize]
    public async Task Initialize() {
        _root = Path.Combine(Path.GetTempPath(), "vp-loop-controls-" + Guid.NewGuid().ToString("N"));
        _store = new(Path.Combine(_root, "groups.json"));
        await _store.SaveAsync([_first, _second]);
        _client.Setup(client => client.GetWallpaperLoopStateAsync(It.IsAny<IMonitor>(), It.IsAny<CancellationToken>()))
            .Returns((IMonitor _, CancellationToken _) => Task.FromResult(_state));
        _model = new(_client.Object, _store);
    }

    [TestCleanup]
    public void Cleanup() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [TestMethod]
    public async Task LoadingReflectsTheRunningGroupAndItsInterval() {
        _state = new() { IsActive = true, GroupId = _second.Id, IsPaused = true, IntervalSeconds = 45 };
        await _model.LoadAsync(_monitor, CancellationToken.None);
        Assert.AreEqual(_second.Id, _model.SelectedGroupId);
        Assert.AreEqual(45, _model.IntervalSeconds);
        Assert.IsTrue(_model.State.IsPaused);
        Assert.HasCount(2, _model.Groups);
    }

    [TestMethod]
    public async Task PlayStartsThenPausesAndResumes_UsingTheCurrentTarget() {
        await _model.LoadAsync(_monitor, CancellationToken.None);
        _model.IntervalSeconds = 30;
        _client.Setup(client => client.StartWallpaperLoopAsync(_monitor, _first.Id, 30, false, It.IsAny<CancellationToken>()))
            .Returns(() => { _state = new() { IsActive = true, GroupId = _first.Id, IntervalSeconds = 30 }; return Success(); });
        _client.Setup(client => client.SetWallpaperLoopPausedAsync(_monitor, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns((IMonitor _, bool paused, CancellationToken _) => { _state = _state with { IsPaused = paused }; return Success(); });

        Assert.IsTrue(await _model.PlayAsync(CancellationToken.None));
        Assert.IsTrue(_model.State.IsActive);
        Assert.IsTrue(await _model.PlayAsync(CancellationToken.None));
        Assert.IsTrue(_model.State.IsPaused);
        Assert.IsTrue(await _model.PlayAsync(CancellationToken.None));
        Assert.IsFalse(_model.State.IsPaused);
        _client.Verify(client => client.StartWallpaperLoopAsync(_monitor, _first.Id, 30, false, It.IsAny<CancellationToken>()), Times.Once);
        _client.Verify(client => client.SetWallpaperLoopPausedAsync(_monitor, true, It.IsAny<CancellationToken>()), Times.Once);
        _client.Verify(client => client.SetWallpaperLoopPausedAsync(_monitor, false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task NextAndStopReflectTheCoreState_WithoutEditingTheGroupFile() {
        _state = new() { IsActive = true, GroupId = _first.Id, IsPaused = true, WallpaperUid = "first" };
        await _model.LoadAsync(_monitor, CancellationToken.None);
        byte[] original = await File.ReadAllBytesAsync(Path.Combine(_root, "groups.json"));
        _client.Setup(client => client.NextWallpaperLoopAsync(_monitor, It.IsAny<CancellationToken>()))
            .Returns(() => { _state = _state with { WallpaperUid = "next" }; return Success(); });
        _client.Setup(client => client.StopWallpaperLoopAsync(_monitor, It.IsAny<CancellationToken>()))
            .Returns(() => { _state = new(); return Success(); });

        Assert.IsTrue(await _model.NextAsync(CancellationToken.None));
        Assert.AreEqual("next", _model.State.WallpaperUid);
        Assert.IsTrue(_model.State.IsPaused);
        Assert.IsTrue(await _model.StopAsync(CancellationToken.None));
        Assert.IsFalse(_model.State.IsActive);
        CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(Path.Combine(_root, "groups.json")));
    }

    [TestMethod]
    public async Task AStaleRefreshCannotOverwriteTheNewlySelectedMonitor() {
        await _model.LoadAsync(_monitor, CancellationToken.None);
        var pending = new TaskCompletionSource<WallpaperLoopState>(TaskCreationOptions.RunContinuationsAsynchronously);
        _client.Setup(client => client.GetWallpaperLoopStateAsync(_monitor, It.IsAny<CancellationToken>())).Returns(pending.Task);
        var earlier = _model.RefreshAsync(CancellationToken.None);
        var other = new Monitor { DeviceId = "other" };
        var latest = new WallpaperLoopState { IsActive = true, GroupId = _second.Id, IntervalSeconds = 90 };
        _client.Setup(client => client.GetWallpaperLoopStateAsync(other, It.IsAny<CancellationToken>())).ReturnsAsync(latest);

        await _model.SetTargetAsync(other, CancellationToken.None);
        pending.SetResult(new() { IsActive = true, GroupId = _first.Id });
        await earlier;

        Assert.AreSame(other, _model.Target);
        Assert.AreEqual(latest, _model.State);
        Assert.AreEqual(_second.Id, _model.SelectedGroupId);
        Assert.AreEqual(90, _model.IntervalSeconds);
    }

    [TestMethod]
    public async Task AFailedOrBusyCommandDoesNotPreventRetrying() {
        await _model.LoadAsync(_monitor, CancellationToken.None);
        var pending = new TaskCompletionSource<Grpc_SetWallpaperResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _client.Setup(client => client.StartWallpaperLoopAsync(_monitor, _first.Id, It.IsAny<int>(), false, It.IsAny<CancellationToken>())).Returns(pending.Task);
        var first = _model.PlayAsync(CancellationToken.None);
        Assert.IsTrue(_model.IsBusy);
        Assert.IsFalse(await _model.PlayAsync(CancellationToken.None));
        pending.SetResult(new() { IsFinished = false });
        Assert.IsFalse(await first);
        Assert.IsFalse(_model.IsBusy);
        _client.Setup(client => client.StartWallpaperLoopAsync(_monitor, _first.Id, It.IsAny<int>(), false, It.IsAny<CancellationToken>()))
            .Returns(() => { _state = new() { IsActive = true, GroupId = _first.Id }; return Success(); });
        Assert.IsTrue(await _model.PlayAsync(CancellationToken.None));
        Assert.IsTrue(_model.State.IsActive);
        _client.Verify(client => client.StartWallpaperLoopAsync(_monitor, _first.Id, It.IsAny<int>(), false, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [TestMethod]
    public async Task NoTargetOrInvalidIntervalCannotDispatchPlayback() {
        await _model.LoadAsync(null, CancellationToken.None);
        Assert.IsFalse(await _model.PlayAsync(CancellationToken.None));
        Assert.IsFalse(await _model.NextAsync(CancellationToken.None));
        Assert.IsFalse(await _model.StopAsync(CancellationToken.None));
        await _model.SetTargetAsync(_monitor, CancellationToken.None);
        _model.IntervalSeconds = 0;
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => _model.PlayAsync(CancellationToken.None));
        Assert.IsFalse(_model.IsBusy);
        _client.Verify(client => client.StartWallpaperLoopAsync(It.IsAny<IMonitor>(), It.IsAny<string>(), It.IsAny<int>(), false, It.IsAny<CancellationToken>()), Times.Never);
    }

    private static Task<Grpc_SetWallpaperResponse> Success() => Task.FromResult(new Grpc_SetWallpaperResponse { IsFinished = true });
    private readonly Mock<IWallpaperControlClient> _client = new();
    private readonly Monitor _monitor = new() { DeviceId = "first" };
    private readonly WallpaperLoopGroup _first = new() { Name = "First" }, _second = new() { Name = "Second" };
    private WallpaperLoopState _state = new();
    private WallpaperLoopControlModel _model = null!;
    private WallpaperLoopStore _store = null!;
    private string _root = string.Empty;
}
