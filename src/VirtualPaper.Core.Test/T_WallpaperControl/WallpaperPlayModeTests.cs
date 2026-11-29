using Moq;
using VirtualPaper.Common;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

[TestClass]
[TestCategory("Backend")]
public class WallpaperPlayModeTests {
    [TestMethod]
    [DataRow(WallpaperArrangement.Per, false)]
    [DataRow(WallpaperArrangement.Duplicate, true)]
    [DataRow(WallpaperArrangement.Expand, true)]
    public void Target_RespectsLayoutScope(WallpaperArrangement arrangement, bool shared) {
        var first = new Models.Cores.Monitor { DeviceId = "first" };
        var second = new Models.Cores.Monitor { DeviceId = "second" };
        var target = WallpaperModeTargetScope.Create(arrangement, first);

        Assert.AreEqual(shared, target.IsShared);
        Assert.AreEqual(shared, target == WallpaperModeTargetScope.Create(arrangement, second));
        Assert.AreEqual(shared ? null : first.DeviceId, target.MonitorDeviceId);
        Assert.AreEqual(target, WallpaperModeTargetScope.Create(arrangement, first));
        Assert.AreNotEqual(WallpaperModeTargetScope.Create(WallpaperArrangement.Duplicate, first),
            WallpaperModeTargetScope.Create(WallpaperArrangement.Expand, first));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" ")]
    public void Target_RejectsMissingDisplayId(string? id) {
        var monitor = new Mock<IMonitor>();
        monitor.SetupGet(item => item.DeviceId).Returns(id!);
        Assert.ThrowsExactly<ArgumentException>(() => WallpaperModeTargetScope.Create(WallpaperArrangement.Per, monitor.Object));
    }

    [TestMethod]
    public void Target_RejectsUnknownLayoutAndNullDisplay() {
        Assert.ThrowsExactly<ArgumentNullException>(() => WallpaperModeTargetScope.Create(WallpaperArrangement.Per, null!));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => WallpaperModeTargetScope.Create(
            (WallpaperArrangement)999, new Models.Cores.Monitor { DeviceId = "first" }));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Normal_ReturnsSelectedDataAndPreviewIntent(bool preview) {
        var data = Mock.Of<IWpPlayerData>();
        using var mode = new NormalMode(data, preview);
        var request = await mode.GetWallpaperAsync();

        Assert.AreEqual(PlaybackMode.Normal, mode.Mode);
        Assert.AreSame(data, request.Data);
        Assert.AreEqual(preview, request.IsFromPreview);
        Assert.IsFalse(mode.StoppingToken.IsCancellationRequested);
    }

    [TestMethod]
    public async Task Normal_StopAndDisposeAreIdempotent_AndPreventFurtherContent() {
        var mode = new NormalMode(Mock.Of<IWpPlayerData>());
        var lifetime = mode.StoppingToken;
        mode.Stop();
        mode.Stop();
        Assert.IsTrue(lifetime.IsCancellationRequested);
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => mode.GetWallpaperAsync());
        mode.Dispose();
        mode.Dispose();
        mode.Stop();
        Assert.IsTrue(mode.StoppingToken.IsCancellationRequested);
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => mode.GetWallpaperAsync());
    }

    [TestMethod]
    public async Task Normal_CallerCancellationDoesNotStopMode() {
        using var mode = new NormalMode(Mock.Of<IWpPlayerData>());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => mode.GetWallpaperAsync(cancellation.Token));
        Assert.IsFalse(mode.StoppingToken.IsCancellationRequested);
    }
}
