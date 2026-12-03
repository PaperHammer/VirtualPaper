using System.Text.Json.Nodes;
using Google.Protobuf.WellKnownTypes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.DataAssistor;
using VirtualPaper.Grpc.Client;
using VirtualPaper.Grpc.Service.UserSettings;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_Workflows;

[TestClass]
[DoNotParallelize]
[TestCategory("Workflow")]
public class ScreenSaverSettingsWorkflowTests {
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [Timeout(30000, CooperativeCancellation = true)]
    public async Task ScreenSaverOptions_PersistThroughProductionRpcRestartAndLegacyClient() {
        using var environment = new WorkflowEnvironment();
        var token = TestContext.CancellationTokenSource.Token;
        environment.StartSettingsServer();
        var overlay = new ScreenSaverOverlayOptions { ShowClock = true, ShowDate = true, ShowTitle = true, Drift = true,
            Position = ScreenSaverOverlayPosition.TopRight, TitlePosition = ScreenSaverOverlayPosition.BottomRight,
            TimeStyle = ScreenSaverTimeStyle.Hour12, DateStyle = ScreenSaverDateStyle.Iso, Size = ScreenSaverOverlaySize.Large, Opacity = 0.45 };
        var display = new ScreenSaverDisplayOptions { Mode = ScreenSaverDisplayMode.Selected, MonitorDeviceId = "disconnected-side" };
        var source = new ScreenSaverSourceOptions { Source = ScreenSaverSource.Group, GroupId = "test-group", IntervalSeconds = 120, Random = true };
        using (var client = new UserSettingsClient(environment.CreateChannel())) {
            Assert.IsFalse(client.Settings.ScreenSaverOverlay.IsEnabled);
            client.Settings.ScreenSaverOverlay = overlay;
            client.Settings.ScreenSaverDisplay = display;
            client.Settings.ScreenSaverSource = source;
            client.Settings.ScreenSaverEffect = ScrEffect.Meteors;
            await client.SaveAsync<ISettings>().WaitAsync(token);
        }
        var saved = JsonNode.Parse(await File.ReadAllTextAsync(Constants.CommonPaths.UserSettingsPath, token))!;
        Assert.IsTrue(saved["ScreenSaverOverlay"]!["ShowClock"]!.GetValue<bool>());
        Assert.IsTrue(saved["ScreenSaverOverlay"]!["ShowDate"]!.GetValue<bool>());
        Assert.IsTrue(saved["ScreenSaverOverlay"]!["ShowTitle"]!.GetValue<bool>());
        Assert.AreEqual(0.45, saved["ScreenSaverOverlay"]!["Opacity"]!.GetValue<double>());
        Assert.AreEqual("test-group", saved["ScreenSaverSource"]!["GroupId"]!.GetValue<string>());
        Assert.AreEqual("disconnected-side", saved["ScreenSaverDisplay"]!["MonitorDeviceId"]!.GetValue<string>());

        environment.StartSettingsServer();
        using var reloaded = new UserSettingsClient(environment.CreateChannel());
        Assert.AreEqual(overlay, reloaded.Settings.ScreenSaverOverlay);
        Assert.AreEqual(display, reloaded.Settings.ScreenSaverDisplay);
        Assert.AreEqual(source, reloaded.Settings.ScreenSaverSource);
        Assert.AreEqual(ScrEffect.Meteors, reloaded.Settings.ScreenSaverEffect);
        var legacy = DataAssist.SettingsToGrpc(reloaded.Settings);
        legacy.ScreenSaverOverlay = null;
        legacy.ScreenSaverDisplay = null;
        legacy.ScreenSaverSource = null;
        await new Grpc_UserSettingsService.Grpc_UserSettingsServiceClient(environment.CreateChannel()).SetSettingsAsync(legacy, cancellationToken: token);
        var current = await new Grpc_UserSettingsService.Grpc_UserSettingsServiceClient(environment.CreateChannel()).GetSettingsAsync(new Empty(), cancellationToken: token);
        var actual = DataAssist.GrpcToSettings(current);
        Assert.AreEqual(overlay, actual.ScreenSaverOverlay);
        Assert.AreEqual(display, actual.ScreenSaverDisplay);
        Assert.AreEqual(source, actual.ScreenSaverSource);

        // 更早的客户端仍会发送时间/日期消息，但不知道新增的样式字段
        legacy.ScreenSaverOverlay = new() { ShowClock = false, ShowDate = true };
        await new Grpc_UserSettingsService.Grpc_UserSettingsServiceClient(environment.CreateChannel()).SetSettingsAsync(legacy, cancellationToken: token);
        current = await new Grpc_UserSettingsService.Grpc_UserSettingsServiceClient(environment.CreateChannel()).GetSettingsAsync(new Empty(), cancellationToken: token);
        Assert.AreEqual(overlay with { ShowClock = false }, DataAssist.GrpcToSettings(current).ScreenSaverOverlay);

        reloaded.Settings.ScreenSaverOverlay = new();
        await reloaded.SaveAsync<ISettings>().WaitAsync(token);
        Assert.IsFalse(environment.Settings.Settings.ScreenSaverOverlay.IsEnabled);
        Assert.AreEqual(source, environment.Settings.Settings.ScreenSaverSource);
        Assert.AreEqual(display, environment.Settings.Settings.ScreenSaverDisplay);
    }
}
