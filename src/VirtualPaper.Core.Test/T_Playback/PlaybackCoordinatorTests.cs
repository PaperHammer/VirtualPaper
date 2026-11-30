using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Moq;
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
            .AddSingleton<IScrControl, ScrControl>()
            .AddSingleton<PlaybackCoordinator>()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.IsNotNull(services.GetRequiredService<PlaybackCoordinator>());
        Assert.IsNotNull(services.GetRequiredService<IWallpaperPlayModeFactory<string>>());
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

    private PlaybackCoordinator CreateCoordinator() => new(_policy.Object, _control.Object, _screenSaver.Object, _settings.Object);

    private static void Tick(PlaybackCoordinator coordinator) => typeof(PlaybackCoordinator)
        .GetMethod("UpdatePlayback", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(coordinator, null);
}
