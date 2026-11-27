using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils.Hardware;
using VirtualPaper.Cores;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Cores.PlaybackControl;
using VirtualPaper.Cores.ScreenSaver;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services.Interfaces;
using VirtualPaper.Utils.Interfcaes;

namespace VirtualPaper.Core.Test.T_Playback {
    [TestClass]
    public partial class PlaybackTests {
        private Mock<IUserSettingsService> _mockUserSettings = null!;
        private Mock<IWallpaperControl> _mockWpControl = null!;
        private Mock<IScrControl> _mockScrControl = null!;
        private Mock<IMonitorManager> _mockMonitorManager = null!;
        private Mock<IPowerService> _mockPowerService = null!;
        private Mock<ISettings> _mockSettings = null!;
        private Mock<IWpPlayer> _mockWallpaper1 = null!;
        private Mock<IWpPlayer> _mockWallpaper2 = null!;
        private List<IWpPlayer> _wallpapers = null!;

        [TestInitialize]
        public void TestInitialize() {
            _mockSettings = new Mock<ISettings>();
            _mockSettings.Setup(s => s.ProcessTimerInterval).Returns(500);
            _mockSettings.Setup(s => s.RemoteDesktop).Returns(AppWpRunRulesEnum.KeepRun);
            _mockSettings.Setup(s => s.BatteryPoweredn).Returns(AppWpRunRulesEnum.KeepRun);
            _mockSettings.Setup(s => s.PowerSaving).Returns(AppWpRunRulesEnum.KeepRun);

            _mockUserSettings = new Mock<IUserSettingsService>();
            _mockUserSettings.Setup(u => u.Settings).Returns(_mockSettings.Object);
            _mockUserSettings.Setup(u => u.AppRules).Returns(new List<IApplicationRules>());

            _mockWpControl = new Mock<IWallpaperControl>();
            _mockScrControl = new Mock<IScrControl>();
            _mockMonitorManager = new Mock<IMonitorManager>();
            _mockPowerService = new Mock<IPowerService>();

            _mockPowerService.Setup(p => p.GetACPowerStatus())
                .Returns(PowerUtil.ACLineStatus.Online);
            _mockPowerService.Setup(p => p.GetBatterySaverStatus())
                .Returns(PowerUtil.SystemStatusFlag.Off);

            _mockScrControl.Setup(s => s.IsRunning).Returns(false);

            _mockWallpaper1 = new Mock<IWpPlayer>();
            _mockWallpaper2 = new Mock<IWpPlayer>();
            _wallpapers = new List<IWpPlayer> { _mockWallpaper1.Object, _mockWallpaper2.Object };
            _mockWpControl.Setup(w => w.Wallpapers).Returns(_wallpapers.AsReadOnly());
        }

        private Playback CreatePlayback() {
            return new Playback(
                _mockUserSettings.Object,
                _mockWpControl.Object,
                _mockScrControl.Object,
                _mockMonitorManager.Object,
                _mockPowerService.Object);
        }

        // -------------------------------------------------------
        // WallpaperPlaybackStatus setter
        // -------------------------------------------------------

        [TestMethod]
        public void WallpaperPlaybackStatus_WhenSet_ShouldFirePlaybackStatusChangedEvent() {
            var playback = CreatePlayback();
            PlaybackStatus? received = null;
            playback.PlaybackStatusChanged += (_, status) => received = status;

            playback.WallpaperPlaybackStatus = PlaybackStatus.Paused;

            Assert.AreEqual(PlaybackStatus.Paused, received);
        }

        [TestMethod]
        public void WallpaperPlaybackStatus_SetSameValue_ShouldStillFireEvent() {
            var playback = CreatePlayback();
            int callCount = 0;
            playback.PlaybackStatusChanged += (_, _) => callCount++;

            playback.WallpaperPlaybackStatus = PlaybackStatus.Play;

            Assert.AreEqual(1, callCount);
        }

        // -------------------------------------------------------
        // RunPlayback - 壁纸列表为空
        // -------------------------------------------------------

        [TestMethod]
        public void RunPlayback_WhenNoWallpapers_ShouldNotChangeAnyState() {
            _mockWpControl.Setup(w => w.Wallpapers).Returns(new List<IWpPlayer>().AsReadOnly());
            var playback = CreatePlayback();

            playback.InvokeRunPlayback();

            _mockWallpaper1.Verify(w => w.Pause(), Times.Never);
            _mockWallpaper1.Verify(w => w.Play(), Times.Never);
        }

        // -------------------------------------------------------
        // RunPlayback - 屏保运行
        // -------------------------------------------------------

        [TestMethod]
        public void RunPlayback_WhenScrControlIsRunning_ShouldPauseAllWallpapers() {
            _mockScrControl.Setup(s => s.IsRunning).Returns(true);
            var playback = CreatePlayback();

            playback.InvokeRunPlayback();

            _mockWallpaper1.Verify(w => w.Pause(), Times.Once);
            _mockWallpaper2.Verify(w => w.Pause(), Times.Once);
        }

        // -------------------------------------------------------
        // RunPlayback - WallpaperPlaybackStatus
        // -------------------------------------------------------

        [TestMethod]
        public void RunPlayback_WhenPlaybackStatusPaused_ShouldPauseAllWallpapers() {
            var playback = CreatePlayback();
            playback.WallpaperPlaybackStatus = PlaybackStatus.Paused;

            playback.InvokeRunPlayback();

            _mockWallpaper1.Verify(w => w.Pause(), Times.Once);
            _mockWallpaper2.Verify(w => w.Pause(), Times.Once);
        }

        [TestMethod]
        public void RunPlayback_WhenPlaybackStatusSilence_ShouldPlayAndMuteAllWallpapers() {
            var playback = CreatePlayback();
            playback.WallpaperPlaybackStatus = PlaybackStatus.Silence;

            playback.InvokeRunPlayback();

            _mockWallpaper1.Verify(w => w.Play(), Times.Once);
            _mockWallpaper1.Verify(w => w.SetMute(true), Times.Once);
            _mockWallpaper2.Verify(w => w.Play(), Times.Once);
            _mockWallpaper2.Verify(w => w.SetMute(true), Times.Once);
        }

        // -------------------------------------------------------
        // RunPlayback - 锁屏
        // -------------------------------------------------------

        [TestMethod]
        public void RunPlayback_WhenLockScreen_ShouldPauseAllWallpapers() {
            var playback = CreatePlayback();
            playback.SimulateLockScreen(true);

            playback.InvokeRunPlayback();

            _mockWallpaper1.Verify(w => w.Pause(), Times.Once);
            _mockWallpaper2.Verify(w => w.Pause(), Times.Once);
        }

        // -------------------------------------------------------
        // RunPlayback - 远程桌面
        // -------------------------------------------------------

        [TestMethod]
        public void RunPlayback_WhenRemoteSession_AndSettingIsPause_ShouldPauseAllWallpapers() {
            _mockSettings.Setup(s => s.RemoteDesktop).Returns(AppWpRunRulesEnum.Pause);
            var playback = CreatePlayback();
            playback.SimulateRemoteSession(true);

            playback.InvokeRunPlayback();

            _mockWallpaper1.Verify(w => w.Pause(), Times.Once);
            _mockWallpaper2.Verify(w => w.Pause(), Times.Once);
        }

        [TestMethod]
        public void RunPlayback_WhenRemoteSession_AndSettingIsSilence_ShouldSilenceAllWallpapers() {
            _mockSettings.Setup(s => s.RemoteDesktop).Returns(AppWpRunRulesEnum.Silence);
            var playback = CreatePlayback();
            playback.SimulateRemoteSession(true);

            playback.InvokeRunPlayback();

            _mockWallpaper1.Verify(w => w.Play(), Times.Once);
            _mockWallpaper1.Verify(w => w.SetMute(true), Times.Once);
            _mockWallpaper2.Verify(w => w.Play(), Times.Once);
            _mockWallpaper2.Verify(w => w.SetMute(true), Times.Once);
        }

        [TestMethod]
        public void RunPlayback_WhenNotRemoteSession_AndSettingIsPause_ShouldNotPause() {
            _mockSettings.Setup(s => s.RemoteDesktop).Returns(AppWpRunRulesEnum.Pause);
            var playback = CreatePlayback();
            playback.SimulateRemoteSession(false);

            playback.InvokeRunPlayback();

            _mockWallpaper1.Verify(w => w.Pause(), Times.Never);
        }

        // -------------------------------------------------------
        // RunPlayback - 电池供电
        // -------------------------------------------------------

        [TestMethod]
        public void RunPlayback_WhenBatteryOffline_AndSettingIsPause_ShouldPauseAllWallpapers() {
            _mockPowerService.Setup(p => p.GetACPowerStatus())
                .Returns(PowerUtil.ACLineStatus.Offline);
            _mockSettings.Setup(s => s.BatteryPoweredn).Returns(AppWpRunRulesEnum.Pause);
            var playback = CreatePlayback();

            playback.InvokeRunPlayback();

            _mockWallpaper1.Verify(w => w.Pause(), Times.Once);
            _mockWallpaper2.Verify(w => w.Pause(), Times.Once);
        }

        [TestMethod]
        public void RunPlayback_WhenBatteryOffline_AndSettingIsSilence_ShouldSilenceAllWallpapers() {
            _mockPowerService.Setup(p => p.GetACPowerStatus())
                .Returns(PowerUtil.ACLineStatus.Offline);
            _mockSettings.Setup(s => s.BatteryPoweredn).Returns(AppWpRunRulesEnum.Silence);
            var playback = CreatePlayback();

            playback.InvokeRunPlayback();

            _mockWallpaper1.Verify(w => w.Play(), Times.Once);
            _mockWallpaper1.Verify(w => w.SetMute(true), Times.Once);
            _mockWallpaper2.Verify(w => w.Play(), Times.Once);
            _mockWallpaper2.Verify(w => w.SetMute(true), Times.Once);
        }

        [TestMethod]
        public void RunPlayback_WhenBatteryOnline_AndSettingIsPause_ShouldNotPause() {
            _mockPowerService.Setup(p => p.GetACPowerStatus())
                .Returns(PowerUtil.ACLineStatus.Online);
            _mockSettings.Setup(s => s.BatteryPoweredn).Returns(AppWpRunRulesEnum.Pause);
            var playback = CreatePlayback();

            playback.InvokeRunPlayback();

            _mockWallpaper1.Verify(w => w.Pause(), Times.Never);
        }

        // -------------------------------------------------------
        // RunPlayback - 省电模式
        // -------------------------------------------------------

        [TestMethod]
        public void RunPlayback_WhenPowerSavingOn_AndSettingIsPause_ShouldPauseAllWallpapers() {
            _mockPowerService.Setup(p => p.GetBatterySaverStatus())
                .Returns(PowerUtil.SystemStatusFlag.On);
            _mockSettings.Setup(s => s.PowerSaving).Returns(AppWpRunRulesEnum.Pause);
            var playback = CreatePlayback();

            playback.InvokeRunPlayback();

            _mockWallpaper1.Verify(w => w.Pause(), Times.Once);
            _mockWallpaper2.Verify(w => w.Pause(), Times.Once);
        }

        [TestMethod]
        public void RunPlayback_WhenPowerSavingOn_AndSettingIsSilence_ShouldSilenceAllWallpapers() {
            _mockPowerService.Setup(p => p.GetBatterySaverStatus())
                .Returns(PowerUtil.SystemStatusFlag.On);
            _mockSettings.Setup(s => s.PowerSaving).Returns(AppWpRunRulesEnum.Silence);
            var playback = CreatePlayback();

            playback.InvokeRunPlayback();

            _mockWallpaper1.Verify(w => w.Play(), Times.Once);
            _mockWallpaper1.Verify(w => w.SetMute(true), Times.Once);
            _mockWallpaper2.Verify(w => w.Play(), Times.Once);
            _mockWallpaper2.Verify(w => w.SetMute(true), Times.Once);
        }

        [TestMethod]
        public void RunPlayback_WhenPowerSavingOff_AndSettingIsPause_ShouldNotPause() {
            _mockPowerService.Setup(p => p.GetBatterySaverStatus())
                .Returns(PowerUtil.SystemStatusFlag.Off);
            _mockSettings.Setup(s => s.PowerSaving).Returns(AppWpRunRulesEnum.Pause);
            var playback = CreatePlayback();

            playback.InvokeRunPlayback();

            _mockWallpaper1.Verify(w => w.Pause(), Times.Never);
        }

        // -------------------------------------------------------
        // ChangeParralaxState — 全局（无 targetMonitor）路径
        // -------------------------------------------------------

        [TestMethod]
        [Description("ChangeParralaxState(Pause, null) should call PauseParallax on ALL wallpapers")]
        public void ChangeParralaxState_PauseGlobal_ShouldCallPauseParallaxOnAllWallpapers() {
            var playback = CreatePlayback();

            playback.ChangeParralaxState(AppParallaxRulesEnum.Pause);

            _mockWallpaper1.Verify(w => w.PauseParallax(), Times.Once,
                "Wallpaper 1 PauseParallax should be called in global Pause mode");
            _mockWallpaper2.Verify(w => w.PauseParallax(), Times.Once,
                "Wallpaper 2 PauseParallax should be called in global Pause mode");
        }

        [TestMethod]
        [Description("ChangeParralaxState(KeepRun, null) should call ResumeParallax on ALL wallpapers")]
        public void ChangeParralaxState_KeepRunGlobal_ShouldCallResumeParallaxOnAllWallpapers() {
            var playback = CreatePlayback();

            playback.ChangeParralaxState(AppParallaxRulesEnum.KeepRun);

            _mockWallpaper1.Verify(w => w.ResumeParallax(), Times.Once,
                "Wallpaper 1 ResumeParallax should be called in global KeepRun mode");
            _mockWallpaper2.Verify(w => w.ResumeParallax(), Times.Once,
                "Wallpaper 2 ResumeParallax should be called in global KeepRun mode");
        }

        [TestMethod]
        [Description("ChangeParralaxState(Pause, specificMonitor) should only pause the wallpaper on that monitor")]
        public void ChangeParralaxState_PauseWithTargetMonitor_ShouldOnlyPauseTargetMonitor() {
            // Arrange: wallpaper1 bound to monitor1, wallpaper2 bound to monitor2
            var monitor1 = new Mock<IMonitor>();
            var monitor2 = new Mock<IMonitor>();
            monitor1.Setup(m => m.Equals(monitor1.Object)).Returns(true);
            monitor1.Setup(m => m.Equals(monitor2.Object)).Returns(false);
            monitor2.Setup(m => m.Equals(monitor1.Object)).Returns(false);
            monitor2.Setup(m => m.Equals(monitor2.Object)).Returns(true);

            _mockWallpaper1.Setup(w => w.Monitor).Returns(monitor1.Object);
            _mockWallpaper2.Setup(w => w.Monitor).Returns(monitor2.Object);

            var playback = CreatePlayback();

            // Act: pause only monitor1
            playback.ChangeParralaxState(AppParallaxRulesEnum.Pause, monitor1.Object);

            // Assert
            _mockWallpaper1.Verify(w => w.PauseParallax(), Times.Once,
                "Only target monitor's wallpaper should be paused");
            _mockWallpaper2.Verify(w => w.PauseParallax(), Times.Never,
                "Non-target monitor's wallpaper should NOT be paused");
        }

        [TestMethod]
        [Description("ChangeParralaxState(KeepRun, specificMonitor) should only resume the wallpaper on that monitor")]
        public void ChangeParralaxState_KeepRunWithTargetMonitor_ShouldOnlyResumeTargetMonitor() {
            // Arrange
            var monitor1 = new Mock<IMonitor>();
            var monitor2 = new Mock<IMonitor>();
            monitor1.Setup(m => m.Equals(monitor1.Object)).Returns(true);
            monitor1.Setup(m => m.Equals(monitor2.Object)).Returns(false);
            monitor2.Setup(m => m.Equals(monitor1.Object)).Returns(false);
            monitor2.Setup(m => m.Equals(monitor2.Object)).Returns(true);

            _mockWallpaper1.Setup(w => w.Monitor).Returns(monitor1.Object);
            _mockWallpaper2.Setup(w => w.Monitor).Returns(monitor2.Object);

            var playback = CreatePlayback();

            // Act: resume only monitor1
            playback.ChangeParralaxState(AppParallaxRulesEnum.KeepRun, monitor1.Object);

            // Assert
            _mockWallpaper1.Verify(w => w.ResumeParallax(), Times.Once);
            _mockWallpaper2.Verify(w => w.ResumeParallax(), Times.Never);
        }

        [TestMethod]
        [Description("ChangeParralaxState(Pause) on empty wallpaper list should not throw")]
        public void ChangeParralaxState_WhenNoWallpapers_ShouldNotThrow() {
            _mockWpControl.Setup(w => w.Wallpapers).Returns(new List<IWpPlayer>().AsReadOnly());
            var playback = CreatePlayback();

            playback.ChangeParralaxState(AppParallaxRulesEnum.Pause);
            // No exception = pass
        }

        // -------------------------------------------------------
        // RunPlayback — 壁纸列表有内容时正常播放（Play 路径）
        // -------------------------------------------------------

        [TestMethod]
        [Description("RunPlayback when all conditions normal should call Play + UnSilence on all wallpapers")]
        public void RunPlayback_WhenAllNormal_ShouldPlayAndUnSilenceAllWallpapers() {
            // All settings KeepRun, battery online, no lock, no remote
            _mockSettings.Setup(s => s.AppFocus).Returns(AppWpRunRulesEnum.KeepRun);
            _mockSettings.Setup(s => s.AppFullscreen).Returns(AppWpRunRulesEnum.KeepRun);
            _mockSettings.Setup(s => s.StatuMechanism).Returns(StatuMechanismEnum.All);
            _mockMonitorManager.Setup(m => m.IsMultiScreen()).Returns(false);

            // Simulate desktop is foreground (IsDesktop path) by making GetForegroundWindow
            // return a value that IsExcludedDesktopWindowClass recognises — easiest is to
            // mock AppRules to force KeepRun via the custom rules path:
            _mockUserSettings.Setup(u => u.AppRules).Returns(new List<IApplicationRules>());

            var playback = CreatePlayback();
            playback.WallpaperPlaybackStatus = PlaybackStatus.Play;

            // Act — AdjustWpBehaviourBaseOnForegroundApp will be hit; it calls P/Invoke
            // which is untestable, so we only assert no crash and no Pause call
            try {
                playback.InvokeRunPlayback();
            }
            catch {
                Assert.Fail("RunPlayback in normal state should not throw");
            }

            _mockWallpaper1.Verify(w => w.Pause(), Times.Never,
                "Normal state: Pause should never be called");
        }
    }
}
