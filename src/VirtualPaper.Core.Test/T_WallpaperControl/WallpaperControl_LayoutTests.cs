using Moq;
using VirtualPaper.Common;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Models.Cores;
using VirtualPaper.Services.Interfaces;
using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;

namespace VirtualPaper.Core.Test.T_WallpaperControl {
    [TestClass]
    [TestCategory("Backend")]
    [DoNotParallelize]
    public partial class WallpaperControl_LayoutTests {
        private WallpaperControl _sut = null!;
        private Mock<IUserSettingsService> _settings = null!;
        private Mock<IMonitorManager> _monitorMgr = null!;
        private Mock<IJobService> _jobService = null!;
        private Mock<IWallpaperFactory> _factory = null!;
        private List<IWallpaperLayout> _capturedLayouts = [];
        private readonly List<string> _tempFiles = [];

        [TestInitialize]
        public void Setup() {
            _capturedLayouts = [];
            _settings = MockFactory.CreateUserSettings();
            _jobService = new Mock<IJobService>();
            _settings.Setup(s => s.WallpaperLayouts).Returns(_capturedLayouts);
            _monitorMgr = MockFactory.CreateMonitorManager(2);
            _factory = new Mock<IWallpaperFactory>();

            _sut = new WallpaperControl(MockFactory.CreatePlayModeFactory(),
                _settings.Object, _monitorMgr.Object,
                _factory.Object, MockFactory.CreateDesktopService().Object, _jobService.Object);
        }

        [TestCleanup]
        public void Cleanup() {
            TestDataBuilder.CleanupTempFiles(_tempFiles);
        }

        [TestMethod]
        [Description("Layout information should be saved correctly after a wallpaper is set successfully")]
        public async Task WallpaperChanged_ShouldSaveLayoutWithCorrectMonitorId() {
            // Arrange
            var monitor = _monitorMgr.Object.PrimaryMonitor;
            var data = TestDataBuilder.CreateValidPlayerData(_tempFiles).Object;
            var player = TestDataBuilder.CreateWpPlayer(data, monitor);
            _factory.Setup(f => f.CreatePlayer(data, monitor, false)).Returns(player.Object);

            // Act
            await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), monitor);

            // Assert
            _settings.Verify(s => s.Save<List<IWallpaperLayout>>(), Times.AtLeastOnce);
            Assert.IsTrue(_capturedLayouts.Any(l => l.MonitorDeviceId == monitor.DeviceId),
                "Layout for the corresponding monitor should be saved");
        }

        [TestMethod]
        [Description("The saved layout list should be empty after all wallpapers are closed")]
        public async Task CloseAllWallpapers_ShouldSaveEmptyLayout() {
            // Arrange: add a wallpaper first
            var monitor = _monitorMgr.Object.PrimaryMonitor;
            var data = TestDataBuilder.CreateValidPlayerData(_tempFiles).Object;
            _factory.Setup(f => f.CreatePlayer(data, monitor, false))
                    .Returns(TestDataBuilder.CreateWpPlayer(data, monitor).Object);
            await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), monitor);

            // Act
            _sut.CloseAllWallpapers();

            // Assert
            Assert.HasCount(0, _capturedLayouts, "Layout should be empty after closing all wallpapers");
        }

        [TestMethod]
        public void GetRunMonitor_SavedLayoutWithoutPlayer_ReturnsEmptyResponse() {
            _capturedLayouts.Add(new WallpaperLayout(@"C:\Wallpapers\saved", "saved-display", "1", "RImage"));

            Assert.AreEqual("", _sut.GetRunMonitorByWallpaper("saved-wallpaper").DeviceId);
        }

        [TestMethod]
        public async Task GetRunMonitor_UsesLivePlayerAndIgnoresExitedInstances() {
            var monitor = _monitorMgr.Object.PrimaryMonitor;
            var data = TestDataBuilder.CreateValidPlayerData(_tempFiles).Object;
            var player = TestDataBuilder.CreateWpPlayer(data, monitor);
            _factory.Setup(f => f.CreatePlayer(data, monitor, false)).Returns(player.Object);
            await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), monitor);
            _capturedLayouts.Clear();

            Assert.AreEqual(monitor.DeviceId, _sut.GetRunMonitorByWallpaper(data.WallpaperUid).DeviceId);
            player.Setup(p => p.IsExited).Returns(true);
            Assert.AreEqual("", _sut.GetRunMonitorByWallpaper(data.WallpaperUid).DeviceId);
            Assert.AreEqual("", _sut.GetRunMonitorByWallpaper("different-wallpaper").DeviceId);
        }

        [TestMethod]
        [DataRow(WallpaperArrangement.Duplicate, false, false)]
        [DataRow(WallpaperArrangement.Expand, false, false)]
        [DataRow(WallpaperArrangement.Duplicate, true, false)]
        [DataRow(WallpaperArrangement.Expand, true, false)]
        [DataRow(WallpaperArrangement.Duplicate, true, true)]
        [DataRow(WallpaperArrangement.Expand, true, true)]
        public async Task RestoreSharedLayout_UsesSavedContextAndFallsBackToSecondaryWallpaper(
            WallpaperArrangement arrangement, bool hasPrimaryWallpaper, bool legacySharedRecord) {
            string root = Path.Combine(Path.GetTempPath(), "VirtualPaper-layout-" + Guid.NewGuid().ToString("N"));
            try {
                var secondary = await AddStoredWallpaperAsync(root, "secondary", _monitorMgr.Object.Monitors[1]);
                var chosen = hasPrimaryWallpaper ? await AddStoredWallpaperAsync(root, "primary", _monitorMgr.Object.PrimaryMonitor) : secondary;
                if (legacySharedRecord) {
                    for (int i = 0; i < _capturedLayouts.Count; i++) {
                        var saved = _capturedLayouts[i];
                        _capturedLayouts[i] = new WallpaperLayout(saved.FolderPath, saved.MonitorDeviceId, arrangement.ToString(), saved.RType);
                    }
                }
                Mock.Get(_settings.Object.Settings).SetupGet(settings => settings.WallpaperArrangement).Returns(arrangement);
                _factory.Setup(factory => factory.CreatePlayer(It.IsAny<IWpPlayerData>(), It.IsAny<IMonitor>(), false))
                    .Returns((IWpPlayerData data, IMonitor monitor, bool _) => TestDataBuilder.CreateWpPlayer(data, monitor).Object);

                Assert.IsTrue((await _sut.RestoreWallpaperAsync()).IsFinished);
                Assert.HasCount(arrangement == WallpaperArrangement.Duplicate ? 2 : 1, _sut.Wallpapers);
                Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(_monitorMgr.Object.PrimaryMonitor));
                Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(_monitorMgr.Object.Monitors[1]));
                Assert.IsTrue(_sut.Wallpapers.All(player => player.Data.WallpaperUid == chosen.WallpaperUid));
                string runtimePath = Path.Combine(chosen.FolderPath, arrangement.ToString(), RuntimeType.RImage.ToString(), Constants.Field.WpRuntimeDataFileName);
                var runtime = WpRuntimeData.Load(runtimePath);
                Assert.AreEqual(arrangement.ToString(), runtime.MonitorContent);
                Assert.AreEqual("{\"Saturation\":0.37}", await File.ReadAllTextAsync(runtime.WpEffectFilePathUsing));
                Assert.IsTrue((await _sut.RestoreWallpaperAsync()).IsFinished, "The saved shared-layout runtime could not be reopened.");

                Mock.Get(_settings.Object.Settings).SetupGet(settings => settings.WallpaperArrangement).Returns(WallpaperArrangement.Per);
                Assert.IsTrue((await _sut.RestoreWallpaperAsync()).IsFinished, "The shared runtime could not be restored to per-display mode.");
                Assert.IsTrue(_sut.Wallpapers.All(player => player.Data.Arrangement == WallpaperArrangement.Per));
                foreach (var player in _sut.Wallpapers)
                    Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(player.Monitor));
                string perPath = Path.Combine(chosen.FolderPath, _monitorMgr.Object.PrimaryMonitor.Content, RuntimeType.RImage.ToString(), Constants.Field.WpRuntimeDataFileName);
                Assert.AreEqual("{\"Saturation\":0.37}", await File.ReadAllTextAsync(WpRuntimeData.Load(perPath).WpEffectFilePathUsing));
                Assert.AreEqual("media", await File.ReadAllTextAsync(chosen.FilePath));
            }
            finally { _sut.Dispose(); if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        [TestMethod]
        [DataRow(WallpaperArrangement.Duplicate, false, false)]
        [DataRow(WallpaperArrangement.Expand, false, false)]
        [DataRow(WallpaperArrangement.Duplicate, true, false)]
        [DataRow(WallpaperArrangement.Expand, true, false)]
        [DataRow(WallpaperArrangement.Duplicate, false, true)]
        [DataRow(WallpaperArrangement.Expand, false, true)]
        public async Task InvalidOrBlockedLayoutRuntime_FailsWithoutStartingPlayersOrRemovingWallpaperData(
            WallpaperArrangement arrangement, bool blockDestination, bool corruptDestination) {
            string root = Path.Combine(Path.GetTempPath(), "VirtualPaper-layout-failure-" + Guid.NewGuid().ToString("N"));
            try {
                var monitor = _monitorMgr.Object.PrimaryMonitor;
                var basic = await AddStoredWallpaperAsync(root, "wallpaper", monitor);
                string originalRuntime = Path.Combine(basic.FolderPath, monitor.Content, RuntimeType.RImage.ToString(), Constants.Field.WpRuntimeDataFileName);
                string target = Path.Combine(basic.FolderPath, arrangement.ToString(), RuntimeType.RImage.ToString(), Constants.Field.WpRuntimeDataFileName);
                if (corruptDestination) {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await File.WriteAllTextAsync(target, "{}");
                }
                else if (blockDestination) await File.WriteAllTextAsync(Path.Combine(basic.FolderPath, arrangement.ToString()), "user-file");
                else File.Delete(originalRuntime);
                Mock.Get(_settings.Object.Settings).SetupGet(settings => settings.WallpaperArrangement).Returns(arrangement);

                Assert.IsFalse((await _sut.RestoreWallpaperAsync()).IsFinished);
                _factory.Verify(factory => factory.CreatePlayer(It.IsAny<IWpPlayerData>(), It.IsAny<IMonitor>(), false), Times.Never);
                Assert.AreEqual("media", await File.ReadAllTextAsync(basic.FilePath));
                Assert.AreEqual("{\"Saturation\":0.37}", await File.ReadAllTextAsync(Path.Combine(basic.FolderPath, monitor.Content, RuntimeType.RImage.ToString(), Constants.Field.WpEffectFilePathUsing)));
                if (corruptDestination) Assert.AreEqual("{}", await File.ReadAllTextAsync(target));
            }
            finally { _sut.Dispose(); if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        [TestMethod]
        [DataRow("missing-basic")]
        [DataRow("missing-runtime")]
        [DataRow("malformed-json")]
        public async Task RestorePerLayout_UnavailableMetadataClosesOnlyItsMonitor_AndReadErrorsKeepPlayers(string fault) {
            string root = Path.Combine(Path.GetTempPath(), "VirtualPaper-layout-invalid-" + Guid.NewGuid().ToString("N"));
            try {
                Mock.Get(_settings.Object.Settings).SetupGet(settings => settings.WallpaperArrangement).Returns(WallpaperArrangement.Per);
                var monitor = _monitorMgr.Object.PrimaryMonitor;
                var otherMonitor = _monitorMgr.Object.Monitors[1];
                var currentData = TestDataBuilder.CreateValidPlayerData(_tempFiles).Object;
                var otherData = TestDataBuilder.CreateValidPlayerData(_tempFiles).Object;
                var currentPlayer = TestDataBuilder.CreateWpPlayer(currentData, monitor);
                var otherPlayer = TestDataBuilder.CreateWpPlayer(otherData, otherMonitor);
                _factory.Setup(factory => factory.CreatePlayer(currentData, monitor, false)).Returns(currentPlayer.Object);
                _factory.Setup(factory => factory.CreatePlayer(otherData, otherMonitor, false)).Returns(otherPlayer.Object);
                Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(currentData), monitor)).IsFinished);
                Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(otherData), otherMonitor)).IsFinished);
                _capturedLayouts.Clear();

                var basic = await AddStoredWallpaperAsync(root, "invalid", monitor);
                string metadata = Path.Combine(basic.FolderPath, Constants.Field.WpBasicDataFileName);
                if (fault == "missing-runtime")
                    File.Delete(Path.Combine(basic.FolderPath, monitor.Content, RuntimeType.RImage.ToString(), Constants.Field.WpRuntimeDataFileName));
                else if (fault == "missing-basic") File.Delete(metadata);
                else await File.WriteAllTextAsync(metadata, "{");

                Assert.IsFalse((await _sut.RestoreWallpaperAsync()).IsFinished);
                bool unavailable = fault != "malformed-json";
                currentPlayer.Verify(player => player.Close(), unavailable ? Times.Once() : Times.Never());
                otherPlayer.Verify(player => player.Close(), Times.Never());
                Assert.HasCount(unavailable ? 1 : 2, _sut.Wallpapers);
                Assert.IsTrue(_sut.Wallpapers.Any(player => ReferenceEquals(player, otherPlayer.Object)));
                Assert.AreEqual("media", await File.ReadAllTextAsync(basic.FilePath));
            }
            finally { _sut.Dispose(); if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        private async Task<WpBasicData> AddStoredWallpaperAsync(string root, string uid, IMonitor monitor, RuntimeType type = RuntimeType.RImage) {
            string folder = Path.Combine(root, uid);
            Directory.CreateDirectory(folder);
            string media = Path.Combine(folder, "media.bin");
            await File.WriteAllTextAsync(media, "media");
            var basic = new WpBasicData { WallpaperUid = uid, FolderPath = folder, FilePath = media,
                FType = FileType.FImage, AppInfo = new() { AppVersion = "0.6.2.0" } };
            await basic.SaveMetadataAsync();
            string runtimeFolder = Path.Combine(folder, monitor.Content, type.ToString());
            Directory.CreateDirectory(runtimeFolder);
            string effect = Path.Combine(runtimeFolder, Constants.Field.WpEffectFilePathUsing);
            await File.WriteAllTextAsync(effect, "{\"Saturation\":0.37}");
            new WpRuntimeData { FolderPath = folder, MonitorContent = monitor.Content, RType = type,
                WpEffectFilePathUsing = effect, WpEffectFilePathTemplate = effect, WpEffectFilePathTemporary = effect,
                AppInfo = new() { AppVersion = "0.6.2.0" } }.Save();
            _capturedLayouts.Add(new WallpaperLayout(folder, monitor.DeviceId, monitor.Content, type.ToString()));
            return basic;
        }

        [TestMethod]
        [Description("In Expand mode, the MonitorContent of the layout should be 'Expand'")]
        public async Task SaveLayout_ExpandMode_ShouldUseExpandAsMonitorContent() {
            // Arrange
            _settings = MockFactory.CreateUserSettings(WallpaperArrangement.Expand);
            _settings.Setup(s => s.WallpaperLayouts).Returns(_capturedLayouts);
            var desktop = MockFactory.CreateDesktopService();
            _sut = new WallpaperControl(MockFactory.CreatePlayModeFactory(),
                _settings.Object, _monitorMgr.Object, _factory.Object, desktop.Object, _jobService.Object);

            var monitor = _monitorMgr.Object.PrimaryMonitor;
            var data = TestDataBuilder.CreateValidPlayerData(_tempFiles).Object;
            _factory.Setup(f => f.CreatePlayer(data, monitor, false))
                    .Returns(TestDataBuilder.CreateWpPlayer(data, monitor).Object);

            // Act
            await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(data), monitor);

            // Assert
            Assert.IsTrue(
                _capturedLayouts.All(l => l.MonitorContent == "Expand"),
                "In Expand mode, MonitorContent of all layouts should be 'Expand'");
        }
    }
}
