using System.Text.Json;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperPlayModeFactoryTests {
    [TestMethod]
    [DataRow("legacy")]
    [DataRow("normal-snapshot")]
    [DataRow("fallback")]
    public async Task Restore_NormalInputsUseTheNormalRestorer_AndPreserveLayoutFieldsAndTarget(string input) {
        var normal = new Mock<IWallpaperPlayModeFactory<WallpaperPlayRequest>>(MockBehavior.Strict);
        var restorer = normal.As<IWallpaperPlayModeRestorer>();
        var loops = new Mock<IWallpaperPlayModeFactory<string>>(MockBehavior.Strict);
        var expected = Mock.Of<IWallpaperPlayMode>();
        var layout = new WallpaperLayout("wallpaper-folder", "saved-monitor", "saved-runtime", "RImage3D");
        if (input == "normal-snapshot") layout.PlayMode = JsonSerializer.SerializeToElement(new WallpaperModeSnapshot {
            Mode = PlaybackMode.Normal,
            Parameters = JsonSerializer.SerializeToElement(layout, WallpaperLayoutContext.Default.WallpaperLayout)
        }, WallpaperModeSnapshotContext.Default.WallpaperModeSnapshot);
        if (input == "fallback") layout.PlayMode = JsonSerializer.SerializeToElement("invalid-saved-state");
        var target = new WallpaperModeRestoreContext("current-monitor", WallpaperArrangement.Expand);
        using var cancellation = new CancellationTokenSource();
        JsonElement received = default;
        restorer.Setup(factory => factory.RestoreAsync(It.IsAny<JsonElement>(), target, cancellation.Token))
            .Callback<JsonElement, WallpaperModeRestoreContext, CancellationToken>((parameters, _, _) => received = parameters)
            .ReturnsAsync(expected);
        var factory = new WallpaperPlayModeFactory(normal.Object, loops.Object);

        using var restored = await factory.CreateAsync(new WallpaperModeRequest.Restore(layout, target, input != "fallback"), cancellation.Token);

        Assert.AreSame(expected, restored);
        var saved = received.Deserialize(WallpaperLayoutContext.Default.WallpaperLayout)!;
        Assert.AreEqual(layout.FolderPath, saved.FolderPath);
        Assert.AreEqual(layout.MonitorDeviceId, saved.MonitorDeviceId);
        Assert.AreEqual(layout.MonitorContent, saved.MonitorContent);
        Assert.AreEqual(layout.RType, saved.RType);
        Assert.IsNull(saved.PlayMode, "Normal parameters must not embed another mode snapshot.");
        restorer.Verify(factory => factory.RestoreAsync(It.IsAny<JsonElement>(), target, cancellation.Token), Times.Once);
        normal.Verify(factory => factory.CreateAsync(It.IsAny<WallpaperPlayRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        loops.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task Restore_LoopSnapshotUsesTheLoopRestorer_AndForwardsTargetAndCancellation() {
        var normal = new Mock<IWallpaperPlayModeFactory<WallpaperPlayRequest>>(MockBehavior.Strict);
        var loops = new Mock<IWallpaperPlayModeFactory<string>>(MockBehavior.Strict);
        var restorer = loops.As<IWallpaperPlayModeRestorer>();
        var expected = Mock.Of<IWallpaperPlayMode>();
        var parameters = JsonSerializer.SerializeToElement(new WallpaperLoopResumeState { GroupId = "saved-group", WallpaperUid = "saved-wallpaper", Paused = true },
            WallpaperModeSnapshotContext.Default.WallpaperLoopResumeState);
        var layout = new WallpaperLayout("folder", "saved-monitor", "saved-runtime", "RImage") {
            PlayMode = JsonSerializer.SerializeToElement(new WallpaperModeSnapshot { Mode = PlaybackMode.Loop, Parameters = parameters },
                WallpaperModeSnapshotContext.Default.WallpaperModeSnapshot)
        };
        var target = new WallpaperModeRestoreContext("current-monitor", WallpaperArrangement.Per);
        using var cancellation = new CancellationTokenSource();
        restorer.Setup(factory => factory.RestoreAsync(It.Is<JsonElement>(json => JsonElement.DeepEquals(json, parameters)), target, cancellation.Token)).ReturnsAsync(expected);
        var factory = new WallpaperPlayModeFactory(normal.Object, loops.Object);

        using var restored = await factory.CreateAsync(new WallpaperModeRequest.Restore(layout, target), cancellation.Token);

        Assert.AreSame(expected, restored);
        restorer.Verify(factory => factory.RestoreAsync(It.IsAny<JsonElement>(), target, cancellation.Token), Times.Once);
        loops.Verify(factory => factory.CreateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        normal.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task NormalRestorer_CancellationIsCheckedBeforeReadingParameters() {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            new NormalModeFactory().RestoreAsync(default, new("current-monitor", WallpaperArrangement.Per), cancellation.Token));
    }
}
