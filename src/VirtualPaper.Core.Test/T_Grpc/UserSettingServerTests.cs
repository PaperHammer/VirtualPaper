using System.Collections.ObjectModel;
using System.Drawing;
using Google.Protobuf.WellKnownTypes;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Grpc.Service.UserSettings;
using VirtualPaper.GrpcServers;
using VirtualPaper.Models;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Models.EditPanel;
using VirtualPaper.Services.Interfaces;
using Monitor = VirtualPaper.Models.Cores.Monitor;

namespace VirtualPaper.Core.Test.T_Grpc;

[TestClass]
public class UserSettingServerTests {
    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    public async Task GetSettings_SharedMapper_PreservesEmptyMonitorIdAndWhitelistStatus(string? deviceId) {
        var fixture = new ServerFixture();
        fixture.Settings.SelectedMonitor.DeviceId = deviceId!;
        fixture.Settings.WhiteListScr.Add(new ProcInfo("active", "active.exe", "icon.png") { IsRunning = true });

        var response = await fixture.Server.GetSettings(new Empty(), null!);

        Assert.AreEqual(string.Empty, response.SelectedMonitor.DeviceId);
        Assert.HasCount(1, response.WhiteListScr);
        Assert.IsTrue(response.WhiteListScr[0].IsRunning);
        Assert.AreEqual("active", response.WhiteListScr[0].ProcName);
        Assert.AreEqual("active.exe", response.WhiteListScr[0].ProcPath);
        Assert.AreEqual("icon.png", response.WhiteListScr[0].IconPath);
        fixture.UserSettings.Verify(item => item.Save<ISettings>(), Times.Never);
    }

    [TestMethod]
    public async Task GetRecentUseds_MapsEveryFieldWithoutMutatingSource() {
        var fixture = new ServerFixture();
        fixture.RecentUseds.Add(new RecentUsed(
            FileType.FWebDesign,
            "site",
            @"C:\projects\site.vwpweb",
            "2026-09-03"));

        Grpc_RecentUseds response = await fixture.Server.GetRecentUseds(new Empty(), null!);

        Assert.HasCount(1, response.RecentUseds);
        Assert.AreEqual((int)FileType.FWebDesign, (int)response.RecentUseds[0].FType);
        Assert.AreEqual("site", response.RecentUseds[0].FileName);
        Assert.AreEqual(@"C:\projects\site.vwpweb", response.RecentUseds[0].FilePath);
        Assert.AreEqual("2026-09-03", response.RecentUseds[0].DateTime);
        Assert.HasCount(1, fixture.RecentUseds);
    }

    [TestMethod]
    public async Task SetRecentUseds_ReplacesCollectionAndPersistsIt() {
        var fixture = new ServerFixture();
        fixture.RecentUseds.Add(new RecentUsed(FileType.FImage, "old", "old", "old"));
        var request = new Grpc_RecentUseds();
        request.RecentUseds.Add(new Grpc_RecentUsed {
            FType = (Grpc_FileType)(int)FileType.FDesign,
            FileName = "new",
            FilePath = @"C:\new.vwp",
            DateTime = "now",
        });

        await fixture.Server.SetRecentUseds(request, null!);

        IRecentUsed item = AssertSingle(fixture.RecentUseds);
        Assert.AreEqual(FileType.FDesign, item.Type);
        Assert.AreEqual("new", item.FileName);
        Assert.AreEqual(@"C:\new.vwp", item.FilePath);
        fixture.UserSettings.Verify(service => service.Save<List<IRecentUsed>>(), Times.Once);
    }

    [TestMethod]
    public async Task WallpaperLayoutsAndAppRules_RoundTripGrpcFields() {
        var fixture = new ServerFixture();
        fixture.WallpaperLayouts.Add(new WallpaperLayout("folder", "monitor", "content", "RWeb"));
        fixture.AppRules.Add(new ApplicationRules("game.exe", AppWpRunRulesEnum.Pause));

        Grpc_WallpaperLayoutsSettings layouts =
            await fixture.Server.GetWallpaperLayouts(new Empty(), null!);
        Grpc_AppRulesSettings rules =
            await fixture.Server.GetAppRulesSettings(new Empty(), null!);

        Assert.HasCount(1, layouts.WallpaperLayouts);
        Assert.AreEqual("folder", layouts.WallpaperLayouts[0].FolderPath);
        Assert.AreEqual("monitor", layouts.WallpaperLayouts[0].MonitorDeviceId);
        Assert.AreEqual("content", layouts.WallpaperLayouts[0].MonitorContent);
        Assert.AreEqual("RWeb", layouts.WallpaperLayouts[0].RType);
        Assert.HasCount(1, rules.AppRules);
        Assert.AreEqual("game.exe", rules.AppRules[0].AppName);
        Assert.AreEqual((int)AppWpRunRulesEnum.Pause, (int)rules.AppRules[0].Rule);
    }

    [TestMethod]
    public async Task SetAppRules_ReplacesCollectionAndPersistsIt() {
        var fixture = new ServerFixture();
        fixture.AppRules.Add(new ApplicationRules("old.exe", AppWpRunRulesEnum.KeepRun));
        var request = new Grpc_AppRulesSettings();
        request.AppRules.Add(new Grpc_AppRulesData {
            AppName = "new.exe",
            Rule = (Grpc_AppRulesEnum)(int)AppWpRunRulesEnum.Silence,
        });

        await fixture.Server.SetAppRulesSettings(request, null!);

        IApplicationRules item = AssertSingle(fixture.AppRules);
        Assert.AreEqual("new.exe", item.AppName);
        Assert.AreEqual(AppWpRunRulesEnum.Silence, item.Rule);
        fixture.UserSettings.Verify(service => service.Save<List<IApplicationRules>>(), Times.Once);
    }

    [TestMethod]
    public async Task GetSettings_MapsMonitorGeometryAndScreenSaverProcessList() {
        var selected = new Monitor {
            DeviceId = "DISPLAY-2",
            IsPrimary = false,
            Content = "Secondary",
            Bounds = new Rectangle(100, 200, 1920, 1080),
            WorkingArea = new Rectangle(100, 200, 1920, 1040),
        };
        var fixture = new ServerFixture(selected);
        fixture.Settings.AppName = "VirtualPaper Test";
        fixture.Settings.WallpaperWaitTime = 1234;
        fixture.Settings.WhiteListScr.Add(new ProcInfo {
            ProcName = "allowed.exe",
            ProcPath = @"C:\apps\allowed.exe",
            IconPath = "icon.png",
            IsRunning = true,
        });

        Grpc_SettingsData response = await fixture.Server.GetSettings(new Empty(), null!);

        Assert.AreEqual("VirtualPaper Test", response.AppName);
        Assert.AreEqual(1234, response.WallpaperWaitTime);
        Assert.AreEqual("DISPLAY-2", response.SelectedMonitor.DeviceId);
        Assert.AreEqual(100, response.SelectedMonitor.Bounds.X);
        Assert.AreEqual(1080, response.SelectedMonitor.Bounds.Height);
        Assert.AreEqual(1040, response.SelectedMonitor.WorkingArea.Height);
        Assert.HasCount(1, response.WhiteListScr);
        Assert.AreEqual("allowed.exe", response.WhiteListScr[0].ProcName);
        Assert.AreEqual(@"C:\apps\allowed.exe", response.WhiteListScr[0].ProcPath);
        Assert.IsTrue(response.WhiteListScr[0].IsRunning);
    }

    [TestMethod]
    public async Task SetSettings_SelectsKnownMonitorPersistsAndRestartsForBackdropChange() {
        var primary = new Monitor { DeviceId = "DISPLAY-1", IsPrimary = true };
        var secondary = new Monitor { DeviceId = "DISPLAY-2" };
        var fixture = new ServerFixture(primary, secondary);
        fixture.Settings.Language = "zh-CN";
        fixture.Settings.ApplicationTheme = AppTheme.Auto;
        fixture.Settings.SystemBackdrop = AppSystemBackdrop.Default;
        fixture.Settings.IsAutoStart = false;
        var request = new Grpc_SettingsData {
            SelectedMonitor = new Grpc_MonitorData { DeviceId = "DISPLAY-2" },
            AppName = "updated",
            AppVersion = "2.0",
            Language = "zh-CN",
            ApplicationTheme = (Grpc_AppTheme)(int)AppTheme.Auto,
            SystemBackdrop = (Grpc_AppSystemBackdrop)(int)AppSystemBackdrop.Mica,
            WallpaperArrangement = (Grpc_WallpaperArrangement)(int)WallpaperArrangement.Expand,
            WallpaperWaitTime = 2500,
            IsAutoStart = false,
        };
        request.WhiteListScr.Add(new Grpc_ProcInfoData {
            ProcName = "player.exe",
            ProcPath = @"C:\apps\player.exe",
            IconPath = "player.png",
            IsRunning = true,
        });

        await fixture.Server.SetSettings(request, null!);

        Assert.AreSame(secondary, fixture.Settings.SelectedMonitor);
        Assert.AreEqual("updated", fixture.Settings.AppName);
        Assert.AreEqual(WallpaperArrangement.Expand, fixture.Settings.WallpaperArrangement);
        Assert.AreEqual(AppSystemBackdrop.Mica, fixture.Settings.SystemBackdrop);
        Assert.AreEqual(2500, fixture.Settings.WallpaperWaitTime);
        Assert.AreEqual("player.exe", AssertSingle(fixture.Settings.WhiteListScr).ProcName);
        Assert.AreEqual(@"C:\apps\player.exe", AssertSingle(fixture.Settings.WhiteListScr).ProcPath);
        fixture.UserSettings.Verify(service => service.Save<ISettings>(), Times.Once);
        fixture.UiRunner.Verify(service => service.RestartUIAsync(), Times.Once);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task NavigationAnimations_SetAndGet_PersistWithoutRestart(bool enabled) {
        var fixture = new ServerFixture();
        var request = await fixture.Server.GetSettings(new Empty(), null!);
        request.NavigationAnimationsEnabled = enabled;

        await fixture.Server.SetSettings(request, null!);
        var response = await fixture.Server.GetSettings(new Empty(), null!);

        Assert.IsTrue(response.HasNavigationAnimationsEnabled);
        Assert.AreEqual(enabled, response.NavigationAnimationsEnabled);
        fixture.UserSettings.Verify(service => service.Save<ISettings>(), Times.Once);
        fixture.UiRunner.Verify(service => service.RestartUIAsync(), Times.Never);
    }

    [TestMethod]
    public async Task NavigationAnimations_RequestFromOlderClient_PreservesPreference() {
        var fixture = new ServerFixture();
        fixture.Settings.NavigationAnimationsEnabled = false;
        var request = await fixture.Server.GetSettings(new Empty(), null!);
        request.ClearNavigationAnimationsEnabled();

        await fixture.Server.SetSettings(request, null!);

        Assert.IsFalse(fixture.Settings.NavigationAnimationsEnabled);
    }

    [TestMethod]
    public async Task WallpaperTransition_RoundTripsWithoutRestart_AndOlderClientsPreservePreference() {
        var fixture = new ServerFixture();
        var request = await fixture.Server.GetSettings(new Empty(), null!);
        request.WallpaperTransition = new() { Effect = 2, DurationMs = 1300, Easing = 1 };
        await fixture.Server.SetSettings(request, null!);
        var response = await fixture.Server.GetSettings(new Empty(), null!);
        Assert.AreEqual(request.WallpaperTransition, response.WallpaperTransition);
        request.WallpaperTransition = null;
        await fixture.Server.SetSettings(request, null!);
        Assert.AreEqual(response.WallpaperTransition, (await fixture.Server.GetSettings(new Empty(), null!)).WallpaperTransition);
        request.WallpaperTransition = new() { Effect = -1, DurationMs = -200, Easing = 100 };
        await fixture.Server.SetSettings(request, null!);
        var normalized = (await fixture.Server.GetSettings(new Empty(), null!)).WallpaperTransition;
        Assert.AreEqual(1, normalized.Effect);
        Assert.AreEqual(0, normalized.DurationMs);
        Assert.AreEqual(0, normalized.Easing);
        fixture.UserSettings.Verify(service => service.Save<ISettings>(), Times.Exactly(3));
        fixture.UiRunner.Verify(service => service.RestartUIAsync(), Times.Never);
    }

    private static T AssertSingle<T>(IEnumerable<T> values) {
        T[] items = values.ToArray();
        Assert.HasCount(1, items);
        return items[0];
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task UiHardwareAcceleration_SetAndGet_PersistsWithoutRestartingUi(bool enabled) {
        var fixture = new ServerFixture();
        fixture.Settings.UiHardwareAccelerationEnabled = !enabled;
        var request = await fixture.Server.GetSettings(new Empty(), null!);
        request.UiHardwareAccelerationEnabled = enabled;

        await fixture.Server.SetSettings(request, null!);
        var response = await fixture.Server.GetSettings(new Empty(), null!);

        Assert.IsTrue(response.HasUiHardwareAccelerationEnabled);
        Assert.AreEqual(enabled, response.UiHardwareAccelerationEnabled);
        Assert.AreEqual(enabled, fixture.Settings.UiHardwareAccelerationEnabled);
        fixture.UserSettings.Verify(service => service.Save<ISettings>(), Times.Once);
        fixture.UiRunner.Verify(service => service.RestartUIAsync(), Times.Never);
    }

    [TestMethod]
    public async Task AiUseNotice_OldAndStaleClientsCannotDiscardAcknowledgement() {
        var fixture = new ServerFixture();
        var request = await fixture.Server.GetSettings(new Empty(), null!);
        Assert.IsTrue(request.HasAiUseNoticeVersion);
        Assert.AreEqual(0, request.AiUseNoticeVersion);
        request.AiUseNoticeVersion = 1;
        await fixture.Server.SetSettings(request, null!);
        request.ClearAiUseNoticeVersion();
        await fixture.Server.SetSettings(request, null!);
        Assert.AreEqual(1, fixture.Settings.AiUseNoticeVersion);
        request.AiUseNoticeVersion = 0;
        await fixture.Server.SetSettings(request, null!);
        Assert.AreEqual(1, fixture.Settings.AiUseNoticeVersion);
        request.AiUseNoticeVersion = 2;
        await fixture.Server.SetSettings(request, null!);
        Assert.AreEqual(2, (await fixture.Server.GetSettings(new Empty(), null!)).AiUseNoticeVersion);
        fixture.UiRunner.Verify(service => service.RestartUIAsync(), Times.Never);
    }

    private sealed class ServerFixture {
        public Settings Settings { get; } = new();
        public List<IRecentUsed> RecentUseds { get; } = [];
        public List<IApplicationRules> AppRules { get; } = [];
        public List<IWallpaperLayout> WallpaperLayouts { get; } = [];
        public Mock<IUserSettingsService> UserSettings { get; } = new();
        public Mock<IUIRunnerService> UiRunner { get; } = new();
        public UserSettingServer Server { get; }

        public ServerFixture(params Monitor[] monitors) {
            if (monitors.Length == 0) {
                monitors = [new Monitor { DeviceId = "DISPLAY-1", IsPrimary = true }];
            }
            Settings.SelectedMonitor = monitors[0];
            UserSettings.SetupGet(service => service.Settings).Returns(Settings);
            UserSettings.SetupGet(service => service.RecentUseds).Returns(RecentUseds);
            UserSettings.SetupGet(service => service.AppRules).Returns(AppRules);
            UserSettings.SetupGet(service => service.WallpaperLayouts).Returns(WallpaperLayouts);

            var monitorManager = new Mock<IMonitorManager>();
            monitorManager.SetupGet(manager => manager.Monitors)
                .Returns(new ObservableCollection<Monitor>(monitors));
            monitorManager.SetupGet(manager => manager.PrimaryMonitor).Returns(monitors[0]);

            Server = new UserSettingServer(monitorManager.Object, UserSettings.Object, UiRunner.Object);
        }
    }
}
