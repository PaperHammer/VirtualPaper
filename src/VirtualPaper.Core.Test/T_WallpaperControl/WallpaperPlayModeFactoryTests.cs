using Microsoft.Extensions.DependencyInjection;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores;
using VirtualPaper.Services;
using VirtualPaper.Services.Interfaces;
using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

[TestClass]
[TestCategory("Backend")]
public partial class WallpaperPlayModeFactoryTests {
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NormalFactory_PreservesPreparedDataAndPreviewIntent(bool preview) {
        var data = new WpPlayerData { WallpaperUid = "selected", RType = RuntimeType.RImage3D, DepthFilePath = "selected-depth.png" };
        IWallpaperPlayModeFactory<WallpaperPlayRequest> factory = new NormalModeFactory();

        using var mode = await factory.CreateAsync(new(data, preview));
        var request = await mode.GetWallpaperAsync();

        Assert.AreEqual(PlaybackMode.Normal, mode.Mode);
        Assert.AreSame(data, request.Data, "Prepared runtime and effect data must not be rebuilt with loop defaults.");
        Assert.AreEqual(preview, request.IsFromPreview);
    }

    [TestMethod]
    public async Task NormalFactory_CancellationDoesNotAffectLaterModes_AndEachModeHasItsOwnLifetime() {
        IWallpaperPlayModeFactory<WallpaperPlayRequest> factory = new NormalModeFactory();
        var data = new WpPlayerData { WallpaperUid = "selected" };
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => factory.CreateAsync(new(data), cancellation.Token));

        using var first = await factory.CreateAsync(new(data));
        using var second = await factory.CreateAsync(new(data));
        first.Stop();

        Assert.AreNotSame(first, second);
        Assert.IsTrue(first.StoppingToken.IsCancellationRequested);
        Assert.IsFalse(second.StoppingToken.IsCancellationRequested);
        Assert.AreSame(data, (await second.GetWallpaperAsync()).Data);
    }

    [TestMethod]
    public async Task RegisteredFactories_CreateBothModesThroughTheSameContract() {
        string root = Path.Combine(Path.GetTempPath(), "vp-mode-factories-" + Guid.NewGuid().ToString("N"));
        try {
            var store = new WallpaperLoopStore(Path.Combine(root, "wallpaper_loops.json"));
            var group = new WallpaperLoopGroup { Name = "Test group" };
            await store.SaveAsync([group]);
            using var services = new ServiceCollection()
                .AddSingleton<IUserSettingsService>(MockFactory.CreateUserSettings().Object)
                .AddSingleton(store)
                .AddSingleton<WallpaperLibraryResolver>()
                .AddSingleton<IWallpaperPlayModeFactory, WallpaperPlayModeFactory>()
                .AddSingleton<IWallpaperPlayModeFactory<WallpaperPlayRequest>, NormalModeFactory>()
                .AddSingleton<IWallpaperPlayModeFactory<string>, LoopModeFactory>()
                .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
            var factory = services.GetRequiredService<IWallpaperPlayModeFactory>();

            using var normal = await factory.CreateAsync(new WallpaperModeRequest.Normal(new WpPlayerData()));
            using var loop = await factory.CreateAsync(new WallpaperModeRequest.Loop(group.Id));

            Assert.AreEqual(PlaybackMode.Normal, normal.Mode);
            Assert.AreEqual(PlaybackMode.Loop, loop.Mode);
            Assert.AreSame(services.GetRequiredService<WallpaperLibraryResolver>(), services.GetRequiredService<WallpaperLibraryResolver>());
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnifiedFactory_DispatchesOnlyToTheRequestedProvider_AndForwardsInputAndCancellation(bool loop) {
        var normalFactory = new Mock<IWallpaperPlayModeFactory<WallpaperPlayRequest>>(MockBehavior.Strict);
        var loopFactory = new Mock<IWallpaperPlayModeFactory<string>>(MockBehavior.Strict);
        var expected = Mock.Of<IWallpaperPlayMode>();
        var data = new WpPlayerData { RType = RuntimeType.RImage3D };
        using var cancellation = new CancellationTokenSource();
        WallpaperModeRequest request;
        if (loop) {
            loopFactory.Setup(factory => factory.CreateAsync("group-id", cancellation.Token)).ReturnsAsync(expected);
            request = new WallpaperModeRequest.Loop("group-id");
        }
        else {
            normalFactory.Setup(factory => factory.CreateAsync(new(data, true), cancellation.Token)).ReturnsAsync(expected);
            request = new WallpaperModeRequest.Normal(data, true);
        }
        IWallpaperPlayModeFactory factory = new WallpaperPlayModeFactory(normalFactory.Object, loopFactory.Object);

        using var mode = await factory.CreateAsync(request, cancellation.Token);

        Assert.AreSame(expected, mode);
        if (loop) {
            loopFactory.Verify(provider => provider.CreateAsync("group-id", cancellation.Token), Times.Once);
            normalFactory.VerifyNoOtherCalls();
        }
        else {
            normalFactory.Verify(provider => provider.CreateAsync(new(data, true), cancellation.Token), Times.Once);
            loopFactory.VerifyNoOtherCalls();
        }
    }

    [TestMethod]
    public async Task UnifiedFactory_RejectsNullUnsupportedAndCancelledRequests_BeforeCallingProviders() {
        var normalFactory = new Mock<IWallpaperPlayModeFactory<WallpaperPlayRequest>>(MockBehavior.Strict);
        var loopFactory = new Mock<IWallpaperPlayModeFactory<string>>(MockBehavior.Strict);
        IWallpaperPlayModeFactory factory = new WallpaperPlayModeFactory(normalFactory.Object, loopFactory.Object);
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => factory.CreateAsync(null!));
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => factory.CreateAsync(new UnsupportedRequest()));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => factory.CreateAsync(new WallpaperModeRequest.Normal(new WpPlayerData()), cancellation.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => factory.CreateAsync(new WallpaperModeRequest.Loop("group-id"), cancellation.Token));
        normalFactory.VerifyNoOtherCalls();
        loopFactory.VerifyNoOtherCalls();
    }

    private sealed record UnsupportedRequest : WallpaperModeRequest;

    [TestMethod]
    [DataRow(1, false)]
    [DataRow(300, false)]
    [DataRow(86400, false)]
    [DataRow(300, true)]
    public async Task UnifiedFactory_ConfiguresTheRequestedLoopsRuntimeOptions(int seconds, bool random) {
        var normal = new Mock<IWallpaperPlayModeFactory<WallpaperPlayRequest>>(MockBehavior.Strict);
        var loops = new Mock<IWallpaperPlayModeFactory<string>>(MockBehavior.Strict);
        var mode = new Mock<IWallpaperLoopMode>(MockBehavior.Strict);
        using var cancellation = new CancellationTokenSource();
        mode.Setup(item => item.SetInterval(seconds));
        mode.Setup(item => item.SetRandomAsync(random, cancellation.Token)).ReturnsAsync(true);
        loops.Setup(item => item.CreateAsync("group", cancellation.Token)).ReturnsAsync(mode.Object);
        var factory = new WallpaperPlayModeFactory(normal.Object, loops.Object);

        Assert.AreSame(mode.Object, await factory.CreateAsync(new WallpaperModeRequest.Loop("group", seconds, random), cancellation.Token));

        mode.Verify(item => item.SetInterval(seconds), Times.Once);
        mode.Verify(item => item.SetRandomAsync(random, cancellation.Token), Times.Once);
        mode.VerifyNoOtherCalls();
        loops.Verify(item => item.CreateAsync("group", cancellation.Token), Times.Once);
        loops.VerifyNoOtherCalls();
        normal.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task UnifiedFactory_RuntimeOptionFailure_ReleasesTheUnclaimedMode() {
        var normal = new Mock<IWallpaperPlayModeFactory<WallpaperPlayRequest>>(MockBehavior.Strict);
        var loops = new Mock<IWallpaperPlayModeFactory<string>>(MockBehavior.Strict);
        var mode = new Mock<IWallpaperLoopMode>(MockBehavior.Strict);
        mode.Setup(item => item.SetInterval(300));
        mode.Setup(item => item.SetRandomAsync(true, CancellationToken.None)).ThrowsAsync(new OperationCanceledException());
        mode.Setup(item => item.Stop());
        mode.Setup(item => item.Dispose());
        loops.Setup(item => item.CreateAsync("group", CancellationToken.None)).ReturnsAsync(mode.Object);
        var factory = new WallpaperPlayModeFactory(normal.Object, loops.Object);
        await Assert.ThrowsAsync<OperationCanceledException>(() => factory.CreateAsync(new WallpaperModeRequest.Loop("group", 300, true)));
        mode.Verify(item => item.Stop(), Times.Once);
        mode.Verify(item => item.Dispose(), Times.Once);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(0)]
    [DataRow(86401)]
    public async Task UnifiedFactory_RejectsInvalidIntervalsBeforeCreatingAMode(int seconds) {
        var normal = new Mock<IWallpaperPlayModeFactory<WallpaperPlayRequest>>(MockBehavior.Strict);
        var loops = new Mock<IWallpaperPlayModeFactory<string>>(MockBehavior.Strict);
        var factory = new WallpaperPlayModeFactory(normal.Object, loops.Object);
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => factory.CreateAsync(new WallpaperModeRequest.Loop("group", seconds)));
        normal.VerifyNoOtherCalls();
        loops.VerifyNoOtherCalls();
    }
}
