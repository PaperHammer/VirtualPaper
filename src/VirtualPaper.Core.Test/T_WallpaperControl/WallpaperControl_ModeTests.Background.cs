using System.Collections;
using System.Reflection;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_ModeTests {
    [TestMethod]
    public async Task BackgroundCapability_IsIndependentOfModeKind_AndReusesThePlayerPipeline() {
        using var stopping = new CancellationTokenSource();
        var mode = BackgroundMode(stopping);
        var runner = mode.As<IWallpaperPlayModeRunner>();
        IWallpaperPlayModeContext? context = null;
        int restoreNotifications = 0;
        WallpaperModeApplyResult initial = default;
        var updated = new TaskCompletionSource<WallpaperModeApplyResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = Data("from-background");
        runner.Setup(item => item.Initialize(It.IsAny<IWallpaperPlayModeContext>(), It.IsAny<WallpaperModeApplyResult>()))
            .Callback<IWallpaperPlayModeContext, WallpaperModeApplyResult>((host, result) => {
                context = host; initial = result;
                context.PlayerRestoreCompleted += (_, _) => restoreNotifications++;
            });
        runner.Setup(item => item.RunAsync()).Returns(async () => {
            try {
                updated.SetResult(await context!.ApplyNextCandidateAsync(Selection(new(second)), stopping.Token));
                await Task.Delay(Timeout.Infinite, stopping.Token);
            }
            finally { exited.TrySetResult(); }
        });
        _loopModeFactory.Setup(factory => factory.CreateAsync("background", It.IsAny<CancellationToken>())).ReturnsAsync(mode.Object);

        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("background"), Display(0))).IsFinished);
        var result = await updated.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsTrue(initial.IsFinished);
        Assert.AreEqual("initial", initial.WallpaperUid);
        Assert.IsTrue(result!.Value.IsFinished);
        Assert.AreEqual(second.WallpaperUid, result.Value.WallpaperUid);
        Assert.AreSame(second, _sut.Wallpapers.Single().Data);
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(0)), "后台能力不应依赖 Loop 枚举或轮播接口");
        Assert.HasCount(1, _players, "后台更新复用现有同类型播放器");
        await _sut.ResetWallpaperAsync();
        Assert.AreEqual(1, restoreNotifications);
        _sut.CloseAllWallpapers();
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
        runner.Verify(item => item.RunAsync(), Times.Once);
        mode.Verify(item => item.Stop(), Times.Once);
        mode.Verify(item => item.Dispose(), Times.Once);
        Assert.IsNull(_sut.GetPlayMode<IWallpaperPlayMode>(Display(0)));
        await Assert.ThrowsAsync<OperationCanceledException>(() => context!.ApplyNextCandidateAsync(
            Selection(new(second)), CancellationToken.None));
    }

    [TestMethod]
    public async Task BackgroundCapability_DoesNotStart_WhenNoPlayerWasApplied() {
        using var stopping = new CancellationTokenSource();
        var mode = BackgroundMode(stopping);
        var runner = mode.As<IWallpaperPlayModeRunner>();
        var data = (await mode.Object.GetWallpaperAsync()).Data;
        var player = TestDataBuilder.CreateWpPlayer(data, Display(0));
        player.Setup(item => item.ShowAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
        _factory.Setup(factory => factory.CreatePlayer(data, Display(0), false)).Returns(player.Object);
        _loopModeFactory.Setup(factory => factory.CreateAsync("background", It.IsAny<CancellationToken>())).ReturnsAsync(mode.Object);

        Assert.IsFalse((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("background"), Display(0))).IsFinished);

        runner.Verify(item => item.Initialize(It.IsAny<IWallpaperPlayModeContext>(), It.IsAny<WallpaperModeApplyResult>()), Times.Never);
        runner.Verify(item => item.RunAsync(), Times.Never);
        Assert.IsTrue(stopping.IsCancellationRequested);
        Assert.IsNull(_sut.GetPlayMode<IWallpaperPlayMode>(Display(0)));
    }

    [TestMethod]
    public async Task BackgroundCapability_InitializationFailure_DoesNotKeepThePlayerLock() {
        using var stopping = new CancellationTokenSource();
        var mode = BackgroundMode(stopping);
        var runner = mode.As<IWallpaperPlayModeRunner>();
        runner.Setup(item => item.Initialize(It.IsAny<IWallpaperPlayModeContext>(), It.IsAny<WallpaperModeApplyResult>()))
            .Throws(new InvalidOperationException("Initialization failed"));
        _loopModeFactory.Setup(factory => factory.CreateAsync("background", It.IsAny<CancellationToken>())).ReturnsAsync(mode.Object);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("background"), Display(0)));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(Data("replacement")), Display(0), timeout.Token)).IsFinished);
        Assert.IsTrue(stopping.IsCancellationRequested);
        runner.Verify(item => item.RunAsync(), Times.Never);
    }

    private Mock<IWallpaperPlayMode> BackgroundMode(CancellationTokenSource stopping) {
        var mode = new Mock<IWallpaperPlayMode>();
        mode.As<IWallpaperPlayModeRunner>();
        mode.SetupGet(item => item.Mode).Returns(PlaybackMode.Normal);
        mode.SetupGet(item => item.StoppingToken).Returns(stopping.Token);
        mode.Setup(item => item.GetWallpaperAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new WallpaperPlayRequest(Data("initial")));
        mode.Setup(item => item.Stop()).Callback(() => stopping.Cancel());
        mode.Setup(item => item.Dispose()).Callback(() => stopping.Cancel());
        return mode;
    }

    [TestMethod]
    public async Task BackgroundFailure_IsObserved_AndDoesNotBlockLaterWallpaperOperations() {
        using var stopping = new CancellationTokenSource();
        var mode = BackgroundMode(stopping);
        mode.As<IWallpaperPlayModeRunner>().Setup(item => item.RunAsync()).ThrowsAsync(new IOException("Background task failed"));
        _loopModeFactory.Setup(factory => factory.CreateAsync("background", It.IsAny<CancellationToken>())).ReturnsAsync(mode.Object);
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("background"), Display(0))).IsFinished);
        var background = BackgroundTaskOf(mode.Object);
        await background.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(background.IsCompletedSuccessfully, "主控应观察任务异常，而不是留下未观察的 faulted task");
        await ApplyAsync("after-background-failure", 0);
        Assert.AreEqual("after-background-failure", _sut.Wallpapers.Single().Data.WallpaperUid);
        Assert.IsTrue(stopping.IsCancellationRequested);
        mode.Verify(item => item.Dispose(), Times.Once);
    }

    [TestMethod]
    public async Task BackgroundContext_SkippedPreparationDoesNotChangePlayersOrSaveLayout_AndLaterApplyStillWorks() {
        using var stopping = new CancellationTokenSource();
        var mode = BackgroundMode(stopping);
        IWallpaperPlayModeContext? context = null;
        var runner = mode.As<IWallpaperPlayModeRunner>();
        runner.Setup(item => item.Initialize(It.IsAny<IWallpaperPlayModeContext>(), It.IsAny<WallpaperModeApplyResult>()))
            .Callback<IWallpaperPlayModeContext, WallpaperModeApplyResult>((host, _) => context = host);
        runner.Setup(item => item.RunAsync()).Returns(() => Task.Delay(Timeout.Infinite, stopping.Token));
        _loopModeFactory.Setup(factory => factory.CreateAsync("background", It.IsAny<CancellationToken>())).ReturnsAsync(mode.Object);
        Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop("background"), Display(0))).IsFinished);
        var before = _sut.Wallpapers.Single();
        int changes = 0;
        _sut.WallpaperChanged += (_, _) => changes++;
        Assert.IsNull(await context!.ApplyNextCandidateAsync(Selection(null), CancellationToken.None));
        Assert.AreSame(before, _sut.Wallpapers.Single());
        Assert.AreEqual(0, changes);
        var next = Data("after-skip");
        var result = await context.ApplyNextCandidateAsync(Selection(new(next)), CancellationToken.None);
        Assert.IsTrue(result!.Value.IsFinished);
        Assert.AreSame(before, _sut.Wallpapers.Single());
        Assert.AreSame(next, before.Data);
        Assert.AreEqual(1, changes);
        Assert.HasCount(1, _players);
        var background = BackgroundTaskOf(mode.Object);
        _sut.CloseAllWallpapers();
        await background.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static IWallpaperSelection Selection(WallpaperPlayRequest? request) {
        var selection = new Mock<IWallpaperSelection>(MockBehavior.Strict);
        selection.Setup(item => item.PrepareAsync(It.IsAny<CancellationToken>())).ReturnsAsync(request);
        return selection.Object;
    }

    private Task BackgroundTaskOf(IWallpaperPlayMode mode) {
        var sessions = (IEnumerable)typeof(WallpaperControl).GetField("_playModes", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_sut)!;
        var session = sessions.Cast<object>().Single(item => ReferenceEquals(mode,
            item.GetType().GetProperty("Mode", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(item)));
        return (Task)session.GetType().GetProperty("BackgroundTask", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
    }
}
