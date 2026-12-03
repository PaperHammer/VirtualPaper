using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Threading.Channels;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Cores;
using VirtualPaper.Cores.PlaybackControl;
using VirtualPaper.Cores.ScreenSaver;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services.Interfaces;
using VirtualPaper.Services;
using VirtualPaper.Utils.Interfcaes;
using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;

namespace VirtualPaper.Core.Test.T_Playback;

[TestClass]
public class PlaybackCoordinatorTests {
    public TestContext TestContext { get; set; } = null!;
    private Mock<IWallpaperPlaybackPolicy> _policy = null!;
    private Mock<IWallpaperControl> _control = null!;
    private Mock<IScrControl> _screenSaver = null!;
    private Mock<IUserSettingsService> _settings = null!;

    [TestInitialize]
    public void Initialize() {
        _policy = new Mock<IWallpaperPlaybackPolicy>(MockBehavior.Strict);
        _control = new Mock<IWallpaperControl>();
        _control.SetupGet(control => control.Wallpapers).Returns(new List<IWpPlayer> { Mock.Of<IWpPlayer>() }.AsReadOnly());
        _screenSaver = new Mock<IScrControl>();
        _settings = new Mock<IUserSettingsService>();
        _settings.SetupGet(service => service.Settings).Returns(Mock.Of<ISettings>());
    }

    [TestMethod]
    [DoNotParallelize]
    public void Composition_ResolvesRealPolicyScreenSaverAndController_WithoutCircularDependencies() {
        Mock.Get(_settings.Object.Settings).SetupGet(settings => settings.WhiteListScr).Returns([]);
        using var services = new ServiceCollection()
            .AddSingleton(_settings.Object)
            .AddSingleton<IMonitorManager>(MockFactory.CreateMonitorManager().Object)
            .AddSingleton<IPowerService>(Mock.Of<IPowerService>())
            .AddSingleton<IWallpaperFactory>(Mock.Of<IWallpaperFactory>())
            .AddSingleton<INativeService>(MockFactory.CreateDesktopService(workerWValid: false).Object)
            .AddSingleton<IJobService>(Mock.Of<IJobService>())
            .AddSingleton<IRawInputMsg>(Mock.Of<IRawInputMsg>())
            .AddSingleton<IDispatcherTimer>(Mock.Of<IDispatcherTimer>())
            .AddSingleton<IProcessLauncher>(Mock.Of<IProcessLauncher>())
            .AddSingleton<IWallpaperPlaybackPolicy, WallpaperPlaybackPolicy>()
            .AddSingleton<WallpaperLoopStore>()
            .AddSingleton<WallpaperLibraryResolver>()
            .AddSingleton<IWallpaperPlayModeFactory, WallpaperPlayModeFactory>()
            .AddSingleton<IWallpaperPlayModeFactory<WallpaperPlayRequest>, NormalModeFactory>()
            .AddSingleton<IWallpaperPlayModeFactory<string>, LoopModeFactory>()
            .AddSingleton<IWallpaperControl, WallpaperControl>()
            .AddSingleton<ScreenSaverPlaybackFactory>()
            .AddSingleton<IScreenSaverEnvironment, ScreenSaverEnvironment>()
            .AddSingleton<VirtualPaper.Views.WindowsMsg.WndProcMsgWindow>()
            .AddSingleton<IScrControl, ScrControl>()
            .AddSingleton<PlaybackCoordinator>()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.IsNotNull(services.GetRequiredService<PlaybackCoordinator>());
        Assert.IsNotNull(services.GetRequiredService<IWallpaperPlayModeFactory<string>>());
        Assert.AreSame(services.GetRequiredService<IScreenSaverEnvironment>(), services.GetRequiredService<IScreenSaverEnvironment>());
    }

    [TestMethod]
    public void UpdatePlayback_NoWallpapers_SkipsEnvironmentAndPolicy() {
        _control.SetupGet(control => control.Wallpapers).Returns(new List<IWpPlayer>().AsReadOnly());

        Tick(CreateCoordinator());

        _policy.VerifyNoOtherCalls();
        _screenSaver.VerifyNoOtherCalls();
        _control.Verify(control => control.ApplyPlaybackStates(It.IsAny<IReadOnlyList<WallpaperPlaybackState>>()), Times.Never);
    }

    [TestMethod]
    public void UpdatePlayback_AnActiveModeWithoutPlayers_StillReceivesPolicyChanges() {
        _control.SetupGet(control => control.Wallpapers).Returns(new List<IWpPlayer>().AsReadOnly());
        _control.SetupGet(control => control.HasPlayModes).Returns(true);
        WallpaperPlaybackState[] states = [new(null, IsPaused: false)];
        _policy.Setup(policy => policy.Evaluate(false)).Returns(states);

        Tick(CreateCoordinator());

        _policy.Verify(policy => policy.Evaluate(false), Times.Once);
        _control.Verify(control => control.ApplyPlaybackStates(states), Times.Once);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void UpdatePlayback_ForwardsScreenSaverContextAndTheWholeOrderedResult(bool screenSaverRunning) {
        _screenSaver.SetupGet(service => service.IsRunning).Returns(screenSaverRunning);
        WallpaperPlaybackState[] states = [new("other", false, true), new("focused", true, true), new(null, IsParallaxPaused: true)];
        _policy.Setup(policy => policy.Evaluate(screenSaverRunning)).Returns(states);

        Tick(CreateCoordinator());

        _policy.Verify(policy => policy.Evaluate(screenSaverRunning), Times.Once);
        _control.Verify(control => control.ApplyPlaybackStates(states), Times.Once);
    }

    [TestMethod]
    public async Task RunAsync_CancelledBeforeStart_DoesNotEvaluateOrApply() {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await CreateCoordinator().RunAsync(cancellation.Token);

        _policy.VerifyNoOtherCalls();
        _control.Verify(control => control.ApplyPlaybackStates(It.IsAny<IReadOnlyList<WallpaperPlaybackState>>()), Times.Never);
    }

    [TestMethod]
    public async Task RunAsync_CancellationAfterTick_CompletesBeforeDependenciesAreDisposed() {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(5));
        WallpaperPlaybackState[] states = [new(null, true, true)];
        _policy.Setup(policy => policy.Evaluate(false)).Returns(states);
        _control.Setup(control => control.ApplyPlaybackStates(states)).Callback(() => cancellation.Cancel());

        await CreateCoordinator().RunAsync(cancellation.Token);

        _policy.Verify(policy => policy.Evaluate(false), Times.Once);
        _control.Verify(control => control.ApplyPlaybackStates(states), Times.Once);
    }

    [TestMethod]
    public async Task RunAsync_ScreenSaverChanges_WakeBeforePollingAndUnsubscribeOnExit() {
        Mock.Get(_settings.Object.Settings).SetupGet(settings => settings.ProcessTimerInterval).Returns(60000);
        bool screenSaverRunning = false;
        _screenSaver.SetupGet(service => service.IsRunning).Returns(() => screenSaverRunning);
        _policy.Setup(policy => policy.Evaluate(It.IsAny<bool>()))
            .Returns((bool running) => new WallpaperPlaybackState[] { new(null, IsPaused: running) });
        var applied = Channel.CreateUnbounded<IReadOnlyList<WallpaperPlaybackState>>();
        _control.Setup(control => control.ApplyPlaybackStates(It.IsAny<IReadOnlyList<WallpaperPlaybackState>>()))
            .Callback<IReadOnlyList<WallpaperPlaybackState>>(states => applied.Writer.TryWrite(states));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(5));
        Task running = CreateCoordinator().RunAsync(cancellation.Token);
        try {
            Assert.IsFalse((await applied.Reader.ReadAsync(cancellation.Token))[0].IsPaused);
            screenSaverRunning = true;
            _screenSaver.Raise(service => service.RunningChanged += null, EventArgs.Empty);
            Assert.IsTrue((await applied.Reader.ReadAsync(cancellation.Token))[0].IsPaused);
            screenSaverRunning = false;
            _screenSaver.Raise(service => service.RunningChanged += null, EventArgs.Empty);
            Assert.IsFalse((await applied.Reader.ReadAsync(cancellation.Token))[0].IsPaused);
        }
        finally { cancellation.Cancel(); await running.WaitAsync(TimeSpan.FromSeconds(3)); }
        _screenSaver.VerifyRemove(service => service.RunningChanged -= It.IsAny<EventHandler>(), Times.Once);
        _policy.VerifyRemove(policy => policy.PlaybackStatusChanged -= It.IsAny<EventHandler<PlaybackStatus>>(), Times.Once);
        _screenSaver.Raise(service => service.RunningChanged += null, EventArgs.Empty);
        _control.Verify(control => control.ApplyPlaybackStates(It.IsAny<IReadOnlyList<WallpaperPlaybackState>>()), Times.Exactly(3));
    }

    [TestMethod]
    public async Task RunAsync_BurstNotifications_AreCoalescedWithoutReentrantPlayback() {
        Mock.Get(_settings.Object.Settings).SetupGet(settings => settings.ProcessTimerInterval).Returns(60000);
        _policy.Setup(policy => policy.Evaluate(false)).Returns(new[] { new WallpaperPlaybackState(null, IsPaused: false) });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(5));
        int applied = 0;
        _control.Setup(control => control.ApplyPlaybackStates(It.IsAny<IReadOnlyList<WallpaperPlaybackState>>())).Callback(() => {
            applied++;
            if (applied == 1) {
                for (int index = 0; index < 20; index++) _screenSaver.Raise(service => service.RunningChanged += null, EventArgs.Empty);
                Assert.AreEqual(1, applied, "Notifications must not execute playback inside the publisher.");
            }
            else cancellation.Cancel();
        });
        await CreateCoordinator().RunAsync(cancellation.Token);
        Assert.AreEqual(2, applied);
    }

    [TestMethod]
    public async Task RunAsync_TransientPlaybackFailure_DoesNotStopLaterRefreshes() {
        Mock.Get(_settings.Object.Settings).SetupGet(settings => settings.ProcessTimerInterval).Returns(60000);
        _policy.Setup(policy => policy.Evaluate(false)).Returns(new[] { new WallpaperPlaybackState(null, IsPaused: false) });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(5));
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int applied = 0;
        _control.Setup(control => control.ApplyPlaybackStates(It.IsAny<IReadOnlyList<WallpaperPlaybackState>>())).Callback(() => {
            if (++applied == 1) { failed.TrySetResult(); throw new IOException("A desktop player exited during refresh."); }
            cancellation.Cancel();
        });
        Task running = CreateCoordinator().RunAsync(cancellation.Token);
        try {
            await failed.Task.WaitAsync(cancellation.Token);
            _screenSaver.Raise(service => service.RunningChanged += null, EventArgs.Empty);
            await running.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.AreEqual(2, applied);
        }
        finally { cancellation.Cancel(); await running.WaitAsync(TimeSpan.FromSeconds(3)); }
    }

    [TestMethod]
    public async Task RunAsync_ManualStatusChange_UsesCurrentPolicyWhileScreenSaverIsRunning() {
        Mock.Get(_settings.Object.Settings).SetupGet(settings => settings.ProcessTimerInterval).Returns(60000);
        _screenSaver.SetupGet(service => service.IsRunning).Returns(true);
        _policy.Setup(policy => policy.Evaluate(true)).Returns(new[] { new WallpaperPlaybackState(null, IsPaused: true) });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(5));
        var initial = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int applied = 0;
        _control.Setup(control => control.ApplyPlaybackStates(It.IsAny<IReadOnlyList<WallpaperPlaybackState>>())).Callback(() => {
            if (++applied == 1) initial.TrySetResult();
            else cancellation.Cancel();
        });
        Task running = CreateCoordinator().RunAsync(cancellation.Token);
        try {
            await initial.Task.WaitAsync(cancellation.Token);
            _policy.Raise(policy => policy.PlaybackStatusChanged += null, _policy.Object, PlaybackStatus.Silence);
            await running.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.AreEqual(2, applied);
            _policy.Verify(policy => policy.Evaluate(false), Times.Never);
        }
        finally { cancellation.Cancel(); await running.WaitAsync(TimeSpan.FromSeconds(3)); }
    }

    [TestMethod]
    public async Task RunAsync_WithoutStateEvents_StillRefreshesTheEnvironmentPeriodically() {
        _policy.Setup(policy => policy.Evaluate(false)).Returns(new[] { new WallpaperPlaybackState(null, IsPaused: false) });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(5));
        int applied = 0;
        _control.Setup(control => control.ApplyPlaybackStates(It.IsAny<IReadOnlyList<WallpaperPlaybackState>>())).Callback(() => {
            if (++applied == 2) cancellation.Cancel();
        });
        await CreateCoordinator().RunAsync(cancellation.Token);
        Assert.AreEqual(2, applied, "An initial refresh must be followed by a periodic environment check without any state events.");
    }

    private PlaybackCoordinator CreateCoordinator() => new(_policy.Object, _control.Object, _screenSaver.Object, _settings.Object);

    private static void Tick(PlaybackCoordinator coordinator) => typeof(PlaybackCoordinator)
        .GetMethod("UpdatePlayback", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(coordinator, null);
}
