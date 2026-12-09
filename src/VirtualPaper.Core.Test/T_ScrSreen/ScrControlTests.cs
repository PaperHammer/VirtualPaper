using System.Diagnostics;
using System.Text.Json;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Cores.ScreenSaver;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Models.Cores;
using VirtualPaper.Services.Interfaces;
using VirtualPaper.Utils.Interfcaes;
using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Views.WindowsMsg;
using VirtualPaper.Cores.AppUpdate;
using VirtualPaper.Factories.Interfaces;
using System.Collections.ObjectModel;
using CommandLine;

namespace VirtualPaper.Core.Test.T_ScrSreen {
    [TestClass]
    [TestCategory("Backend")]
    public partial class ScrControlTests {
        private ScrControl _sut = null!;
        private Mock<IUserSettingsService> _settings = null!;
        private Mock<IWallpaperControl> _wpControl = null!;
        private Mock<IRawInputMsg> _msgWindow = null!;
        private Mock<IDispatcherTimer> _timer = null!;
        private Mock<INativeService> _native = null!;
        private Mock<IProcessLauncher> _launcher = null!;
        private Mock<IJobService> _jobService = null!;
        private Mock<VirtualPaper.Cores.Monitor.IMonitorManager> _monitors = null!;

        private EventHandler? _capturedTick;
        private ManualTimeProvider _time = null!;
        private ScreenSaverEnvironment _environment = null!;

        [TestInitialize]
        public void Setup() {
            _time = new ManualTimeProvider();
            _environment = new ScreenSaverEnvironment();
            _settings = MockFactory.CreateUserSettings();
            _wpControl = new Mock<IWallpaperControl>();
            _msgWindow = new Mock<IRawInputMsg>();
            _native = new Mock<INativeService>();
            _launcher = new Mock<IProcessLauncher>();
            _jobService = new Mock<IJobService>();
            _monitors = new Mock<VirtualPaper.Cores.Monitor.IMonitorManager>();

            _timer = new Mock<IDispatcherTimer>();
            _timer.SetupProperty(timer => timer.Interval);
            _timer
                .SetupAdd(t => t.Tick += It.IsAny<EventHandler>())
                .Callback<EventHandler>(h => _capturedTick += h);
            _timer
                .SetupRemove(t => t.Tick -= It.IsAny<EventHandler>())
                .Callback<EventHandler>(h => _capturedTick -= h);

            // 默认：主壁纸存在
            _wpControl
                .Setup(w => w.GetPrimaryWpFilePathRType())
                .Returns(("C:\\wp\\valid.jpg", RuntimeType.RImage));

            // 默认：系统通知状态正常
            var normalState = Native.QUERY_USER_NOTIFICATION_STATE.QUNS_ACCEPTS_NOTIFICATIONS;
            _native
                .Setup(n => n.SHQueryUserNotificationState(out normalState))
                .Returns(0);

            // 默认：前台进程不在白名单
            _native.Setup(n => n.GetForegroundWindow()).Returns(new nint(1));
            int foregroundProcessId = 123;
            _native.Setup(n => n.GetWindowThreadProcessId(It.IsAny<nint>(), out foregroundProcessId)).Returns(1);
            _native.Setup(n => n.GetProcessNameById(It.IsAny<int>())).Returns("explorer");

            // 默认：进程未退出
            _launcher.Setup(l => l.HasExited).Returns(false);
            _launcher.Setup(l => l.Launch(It.IsAny<ProcessStartInfo>()))
                .Callback(() => _launcher.SetupGet(l => l.HasExited).Returns(false));
            _launcher.Setup(l => l.Kill())
                .Callback(() => _launcher.SetupGet(l => l.HasExited).Returns(true));
            _jobService.Setup(job => job.AddProcess(It.IsAny<int>(), PluginName.ScrSaver)).Returns(true);
            
            _settings.Setup(s => s.Settings).Returns(new Settings() {
                IsScreenSaverOn = true,
            });

            _sut = BuildSut();
        }

        private ScrControl BuildSut(IWallpaperPlayModeFactory? modes = null, IScreenSaverEnvironment? environment = null,
            VirtualPaper.Common.Runtime.Audio.ISystemAudioSource? systemAudio = null) => new(
            _settings.Object, _msgWindow.Object,
            _timer.Object, _native.Object, _launcher.Object, _jobService.Object,
            new ScreenSaverPlaybackFactory(_settings.Object, _wpControl.Object, new VirtualPaper.Services.WallpaperLibraryResolver(_settings.Object),
                modes ?? new VirtualPaper.Factories.WallpaperPlayModeFactory(new VirtualPaper.Factories.NormalModeFactory(),
                    new VirtualPaper.Factories.LoopModeFactory(new VirtualPaper.Services.WallpaperLibraryResolver(_settings.Object), new VirtualPaper.Common.Runtime.WallpaperLoop.WallpaperLoopStore())), _monitors.Object), _monitors.Object, environment ?? _environment, _time, systemAudio);

        [TestCleanup]
        public void Cleanup() { _sut.Dispose(); _environment.Dispose(); }

        private void FireTick() {
            var tick = _capturedTick;
            if (tick == null) return;
            _time.Advance(_timer.Object.Interval);
            tick(_timer.Object, EventArgs.Empty);
        }

        private void ReportActivity() => _msgWindow.Raise(item => item.UserActivity += null, EventArgs.Empty);

        /// <summary>
        /// 模拟屏保进程通过 OutputDataReceived 发出 WpLoaded 信号
        /// </summary>
        private void SimulateWpLoaded(bool success = true) {
            var msg = new VirtualPaperMessageWallpaperLoaded() { Success = success };
            var json = JsonSerializer.Serialize(msg, IpcMessageContext.Default.IpcMessage);
            _launcher.Raise(
                l => l.OutputDataReceived += null,
                new ProcessOutputEventArgs(json));
        }

        /// <summary>
        /// 模拟屏保进程退出
        /// </summary>
        private void SimulateProcessExited() {
            _launcher.Setup(l => l.HasExited).Returns(true);
            _launcher.Raise(l => l.Exited += null, EventArgs.Empty);
        }

        // ----------------------------------------------------------------
        // StartAsync / Stop 生命周期
        // ----------------------------------------------------------------

        [TestMethod]
        [Description("StartAsync should configure timer interval from settings and start it")]
        public void Start_ShouldConfigureAndStartTimer() {
            _settings.Object.Settings.WaitingTime = 5;

            _sut.StartAsync();

            _timer.VerifySet(t => t.Interval = TimeSpan.FromMinutes(5), Times.Once);
            _timer.Verify(t => t.Start(), Times.Once);
        }

        [TestMethod]
        [Description("StartAsync should not start the timer if it is already timing")]
        public void Start_WhenAlreadyTiming_ShouldNotStartAgain() {
            _sut.StartAsync();
            _sut.StartAsync();

            _timer.Verify(t => t.Start(), Times.Once,
                "Timer should only be started once");
        }

        [TestMethod]
        [Description("StartAsync should not start the timer if screensaver is already running")]
        public void Start_WhenAlreadyRunning_ShouldNotStartTimer() {
            _sut.StartAsync();
            FireTick();
            SimulateWpLoaded(); // IsRunning = true

            _sut.StartAsync();

            _timer.Verify(t => t.Start(), Times.Once);
        }

        [TestMethod]
        [Description("Stop should stop the timer")]
        public void Stop_ShouldStopTimer() {
            _sut.StartAsync();

            _sut.Stop();

            _timer.Verify(t => t.Stop(), Times.AtLeastOnce);
        }

        // ----------------------------------------------------------------
        // Timer Tick 触发逻辑
        // ----------------------------------------------------------------

        [TestMethod]
        [Description("Tick should stop the timer before evaluating launch conditions")]
        public void Tick_ShouldStopTimerFirst() {
            _sut.StartAsync();

            FireTick();

            _timer.Verify(t => t.Stop(), Times.AtLeastOnce);
        }

        [TestMethod]
        [Description("Tick should not launch screensaver when primary wallpaper is null")]
        public void Tick_WhenNoPrimaryWallpaper_ShouldNotLaunch() {
            _wpControl
                .Setup(w => w.GetPrimaryWpFilePathRType())
                .Returns((null, RuntimeType.RUnknown));
            _settings.Object.Settings.IsScreenSaverOn = true;
            _sut.StartAsync();

            FireTick();

            _launcher.Verify(l => l.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        }

        [TestMethod]
        [Description("Tick should not launch when system notification state is busy")]
        public void Tick_WhenSystemIsBusy_ShouldNotLaunch() {
            var busyState = Native.QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY;
            _native
                .Setup(n => n.SHQueryUserNotificationState(out busyState))
                .Returns(0);
            _settings.Object.Settings.IsScreenSaverOn = true;
            _sut.StartAsync();

            FireTick();

            _launcher.Verify(l => l.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        }

        [TestMethod]
        [Description("Tick should not launch when foreground process is in the whitelist")]
        public void Tick_WhenForegroundProcInWhitelist_ShouldNotLaunch() {
            _native.Setup(n => n.GetProcessNameById(It.IsAny<int>())).Returns("chrome");
            _sut.AddToWhiteList("chrome");
            _settings.Object.Settings.IsScreenSaverOn = true;
            _sut.StartAsync();

            FireTick();

            _launcher.Verify(l => l.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        }

        [TestMethod]
        [Description("Tick should launch screensaver when all conditions are met")]
        public void Tick_WhenAllConditionsMet_ShouldLaunchProcess() {
            _sut.StartAsync();

            FireTick();

            _launcher.Verify(l => l.Launch(It.IsAny<ProcessStartInfo>()), Times.Once);
        }

        [TestMethod]
        [Description("Tick should call BeginOutputReadLine after launch to start reading stdout")]
        public void Tick_AfterLaunch_ShouldBeginOutputReadLine() {
            _sut.StartAsync();

            FireTick();

            _launcher.Verify(l => l.BeginOutputReadLine(), Times.Once,
                "BeginOutputReadLine must be called so OutputDataReceived events fire");
        }

        [TestMethod]
        [Description("Tick should pass correct file path and rtype as process arguments")]
        public void Tick_ShouldPassCorrectArgsToProcess() {
            _wpControl
                .Setup(w => w.GetPrimaryWpFilePathRType())
                .Returns(("C:\\wp\\test.mp4", RuntimeType.RVideo));

            ProcessStartInfo? capturedInfo = null;
            _launcher
                .Setup(l => l.Launch(It.IsAny<ProcessStartInfo>()))
                .Callback<ProcessStartInfo>(info => capturedInfo = info);

            _sut.StartAsync();
            FireTick();

            Assert.IsNotNull(capturedInfo);
            Assert.AreEqual("C:\\wp\\test.mp4", capturedInfo.ArgumentList[1]);
            Assert.AreEqual(RuntimeType.RVideo.ToString(), capturedInfo.ArgumentList[3]);
        }

        [TestMethod]
        [Description("Launcher should be called with a valid .exe path")]
        public void Tick_ShouldLaunchCorrectExecutable() {
            ProcessStartInfo? captured = null;
            _launcher
                .Setup(l => l.Launch(It.IsAny<ProcessStartInfo>()))
                .Callback<ProcessStartInfo>(psi => captured = psi);
            _sut.StartAsync();

            FireTick();

            Assert.IsNotNull(captured);
            Assert.EndsWith(".exe", captured.FileName,
                "Launcher should point to a valid executable");
        }

        // ----------------------------------------------------------------
        // Launch 失败处理
        // ----------------------------------------------------------------

        [TestMethod]
        [Description("When launcher throws, should not propagate exception and should restart timer")]
        public void Tick_WhenLaunchThrows_ShouldNotCrashAndRestartTimer() {
            _launcher
                .Setup(l => l.Launch(It.IsAny<ProcessStartInfo>()))
                .Throws(new InvalidOperationException("Process start failed"));
            _sut.StartAsync();

            try {
                FireTick();
            }
            catch {
                Assert.Fail("Exception should be handled internally, not propagated to caller");
            }

            // 计时器应被重新启动，恢复等待状态
            _timer.Verify(t => t.Start(), Times.AtLeast(2),
                "Timer should be restarted after launch failure");
        }

        [TestMethod]
        [Description("When launcher throws, IsRunning should remain false")]
        public void Tick_WhenLaunchThrows_IsRunningShouldRemainFalse() {
            _launcher
                .Setup(l => l.Launch(It.IsAny<ProcessStartInfo>()))
                .Throws(new InvalidOperationException("Process start failed"));
            _sut.StartAsync();

            try { FireTick(); } catch { /* ignored */ }

            Assert.IsFalse(_sut.IsRunning);
        }

        // ----------------------------------------------------------------
        // OutputDataReceived → WpLoaded → 状态变化
        // ----------------------------------------------------------------

        [TestMethod]
        [Description("After WpLoaded signal received, IsRunning should become true")]
        public void OutputDataReceived_WpLoaded_IsRunningShouldBecomeTrue() {
            _sut.StartAsync();
            
            Assert.IsNotNull(_capturedTick, "Tick未被注册");

            FireTick();

            _launcher.Verify(l => l.Launch(It.IsAny<ProcessStartInfo>()), Times.Once, "Launch未被调用，Tick内部提前return");

            SimulateWpLoaded();

            Assert.IsTrue(_sut.IsRunning,
                "IsRunning should be true after process signals WpLoaded");
        }

        [TestMethod]
        [Description("After WpLoaded, timer should not restart (screensaver is active)")]
        public void OutputDataReceived_WpLoaded_TimerShouldNotRestart() {
            _sut.StartAsync();
            FireTick();
            int startCountAfterTick = _timer.Invocations
                .Count(i => i.Method.Name == nameof(IDispatcherTimer.Start));

            SimulateWpLoaded();

            int startCountAfterLoaded = _timer.Invocations
                .Count(i => i.Method.Name == nameof(IDispatcherTimer.Start));

            Assert.AreEqual(startCountAfterTick, startCountAfterLoaded,
                "Timer should not restart while screensaver is actively running");
        }

        [TestMethod]
        [Description("OutputDataReceived with null data should not throw")]
        public void OutputDataReceived_NullData_ShouldNotThrow() {
            _sut.StartAsync();
            FireTick();

            try {
                _launcher.Raise(
                    l => l.OutputDataReceived += null,
                    new ProcessOutputEventArgs(null));
            }
            catch {
                Assert.Fail("Null OutputData should be handled gracefully");
            }
        }

        [TestMethod]
        [Description("OutputDataReceived with unrecognized data should not affect IsRunning")]
        public void OutputDataReceived_UnrecognizedData_IsRunningShouldRemainFalse() {
            _sut.StartAsync();
            FireTick();

            _launcher.Raise(
                l => l.OutputDataReceived += null,
                new ProcessOutputEventArgs("some_random_unrecognized_output"));

            Assert.IsFalse(_sut.IsRunning);
        }

        // ----------------------------------------------------------------
        // 进程退出处理
        // ----------------------------------------------------------------

        [TestMethod]
        [Description("When process exits normally, IsRunning should become false")]
        public void ProcessExited_Normal_IsRunningShouldBecomeFalse() {
            _sut.StartAsync();
            FireTick();
            SimulateWpLoaded(); // IsRunning = true

            SimulateProcessExited();

            Assert.IsFalse(_sut.IsRunning,
                "IsRunning should be false after process exits");
        }

        [TestMethod]
        [Description("When process exits normally, timer should restart to allow re-trigger")]
        public void ProcessExited_Normal_TimerShouldRestart() {
            _sut.StartAsync();
            FireTick();
            SimulateWpLoaded();

            SimulateProcessExited();

            _timer.Verify(t => t.Start(), Times.AtLeast(2),
                "Timer should restart after process exits to allow next trigger");
        }

        [TestMethod]
        [Description("When process exits unexpectedly (before WpLoaded), state should still reset")]
        public void ProcessExited_BeforeWpLoaded_ShouldResetState() {
            _sut.StartAsync();
            FireTick();
            // 不调用 SimulateWpLoaded，直接退出

            SimulateProcessExited();

            Assert.IsFalse(_sut.IsRunning);
            _timer.Verify(t => t.Start(), Times.AtLeast(2));
        }

        [TestMethod]
        [Description("Process exit must not permanently dispose the launcher needed for the next idle cycle")]
        public void ProcessExited_KeepsLauncherReusableUntilServiceDisposes() {
            _sut.StartAsync();
            FireTick();
            SimulateWpLoaded();

            SimulateProcessExited();

            _launcher.Verify(l => l.Dispose(), Times.Never);
            FireTick();
            _launcher.Verify(l => l.Launch(It.IsAny<ProcessStartInfo>()), Times.Exactly(2));
            _sut.Dispose();
            _launcher.Verify(l => l.Dispose(), Times.Once);
        }

        [TestMethod]
        public async Task StartupArguments_PreserveUnicodePathsAndLiveDepthEffects() {
            string folder = @"C:\wallpaper library\湖泊 #1";
            var data = new WpPlayerData {
                FilePath = Path.Combine(folder, "wall paper.png"), FolderPath = folder,
                RType = RuntimeType.RImage3D, DepthFilePath = Path.Combine(folder, "depth.png"),
                WpEffectFilePathUsing = Path.Combine(folder, "effect.json"),
            };
            var player = new Mock<IWpPlayer>();
            var monitor = new Mock<IMonitor>();
            monitor.SetupGet(item => item.IsPrimary).Returns(true);
            player.SetupGet(item => item.Monitor).Returns(monitor.Object);
            player.SetupGet(item => item.Data).Returns(data);
            _wpControl.SetupGet(item => item.Wallpapers).Returns(new ReadOnlyCollection<IWpPlayer>([player.Object]));
            _wpControl.Setup(item => item.GetPrimaryWpFilePathRType()).Returns((data.FilePath, data.RType));
            ProcessStartInfo? info = null;
            _launcher.Setup(item => item.Launch(It.IsAny<ProcessStartInfo>())).Callback<ProcessStartInfo>(value => info = value);

            await _sut.StartAsync();
            FireTick();

            Assert.IsNotNull(info);
            Assert.IsEmpty(info.Arguments);
            var parsed = CommandLine.Parser.Default.ParseArguments<VirtualPaper.ScreenSaver.StartArgs>(info.ArgumentList)
                .MapResult(value => value, _ => throw new AssertFailedException("Arguments could not be parsed."));
            Assert.AreEqual(data.FilePath, parsed.FilePath);
            var playback = parsed.GetPlaybackData();
            Assert.AreEqual(data.DepthFilePath, playback.DepthFilePath);
            Assert.AreEqual(data.WpEffectFilePathUsing, playback.WpEffectFilePathUsing);
            Assert.AreEqual(Path.Combine(folder, Constants.Field.WpBasicDataFileName), playback.WpBasicDataFilePath);
            Assert.IsFalse(playback.IsPreview);
        }

        [TestMethod]
        public async Task FailedContentReceipt_DoesNotActivateOrLock_AndIgnoresLateSuccess() {
            _settings.Object.Settings.IsRunningLock = true;
            await _sut.StartAsync();
            FireTick();
            SimulateWpLoaded(success: false);
            SimulateWpLoaded();

            Assert.IsFalse(_sut.IsRunning);
            _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Once);
            _native.Verify(item => item.LockWorkStation(), Times.Never);
            SimulateProcessExited();
            Assert.AreEqual(0, _time.ActiveTimers);
            _timer.Verify(item => item.Start(), Times.Exactly(2));
        }

        [TestMethod]
        public async Task InputDuringStartup_CancelsWithoutLocking_AndDoesNotAcceptLateReceipt() {
            _settings.Object.Settings.IsRunningLock = true;
            await _sut.StartAsync();
            FireTick();
            ReportActivity();
            SimulateWpLoaded();

            Assert.IsFalse(_sut.IsRunning);
            _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Once);
            _native.Verify(item => item.LockWorkStation(), Times.Never);
        }

        [TestMethod]
        public async Task InputAfterReady_RequestsCloseAndLocksOnlyOnce() {
            _settings.Object.Settings.IsRunningLock = true;
            await _sut.StartAsync();
            FireTick();
            SimulateWpLoaded();
            ReportActivity();
            ReportActivity();

            _native.Verify(item => item.LockWorkStation(), Times.Once);
            _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Once);
            Assert.IsTrue(_sut.IsRunning, "Playback remains paused until the visible screen saver actually exits.");
            SimulateProcessExited();
            Assert.IsFalse(_sut.IsRunning);
        }

        [TestMethod]
        public async Task Stop_ClosesActiveProcessWithoutLockingOrRestarting() {
            _settings.Object.Settings.IsRunningLock = true;
            await _sut.StartAsync();
            FireTick();
            SimulateWpLoaded();
            _sut.Stop();
            SimulateProcessExited();
            ReportActivity();

            _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Once);
            _native.Verify(item => item.LockWorkStation(), Times.Never);
            _timer.Verify(item => item.Start(), Times.Once);
            Assert.AreEqual(0, _time.ActiveTimers);
        }

        [TestMethod]
        public async Task StartupTimeout_RequestsClose_ThenKillsAnUnresponsiveProcess() {
            await _sut.StartAsync();
            FireTick();
            _time.Advance(TimeSpan.FromSeconds(50));
            _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Once);
            _launcher.Verify(item => item.Kill(), Times.Never);
            _time.Advance(TimeSpan.FromSeconds(5));

            _launcher.Verify(item => item.Kill(), Times.Once);
            Assert.IsFalse(_sut.IsRunning);
            _timer.Verify(item => item.Start(), Times.Exactly(2));
            Assert.AreEqual(0, _time.ActiveTimers);
            _native.Verify(item => item.LockWorkStation(), Times.Never);
        }

        [TestMethod]
        public async Task ReadyReceipt_CancelsStartupTimeout() {
            await _sut.StartAsync();
            FireTick();
            SimulateWpLoaded();
            _time.Advance(TimeSpan.FromMinutes(2));

            Assert.IsTrue(_sut.IsRunning);
            Assert.AreEqual(0, _time.ActiveTimers);
            _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Never);
            _launcher.Verify(item => item.Kill(), Times.Never);
        }

        [TestMethod]
        public async Task FailedLaunch_DetachesHandlersBeforeRetry() {
            _launcher.SetupSequence(item => item.Launch(It.IsAny<ProcessStartInfo>()))
                .Throws(new InvalidOperationException("Cannot start")).Pass();
            await _sut.StartAsync();
            FireTick();
            _launcher.VerifyRemove(item => item.Exited -= It.IsAny<EventHandler>(), Times.Once);
            _launcher.VerifyRemove(item => item.OutputDataReceived -= It.IsAny<EventHandler<ProcessOutputEventArgs>>(), Times.Once);
            FireTick();
            SimulateWpLoaded();
            Assert.IsTrue(_sut.IsRunning);
            Assert.AreEqual(0, _time.ActiveTimers);
        }

        [TestMethod]
        public async Task Dispose_RemovesTimeoutsAndInputSubscriptions() {
            await _sut.StartAsync();
            FireTick();
            _sut.Dispose();
            await _sut.StartAsync();
            _time.Advance(TimeSpan.FromMinutes(2));
            ReportActivity();
            SimulateWpLoaded();

            Assert.IsFalse(_sut.IsRunning);
            Assert.AreEqual(0, _time.ActiveTimers);
            _timer.Verify(item => item.Start(), Times.Once);
            _launcher.Verify(item => item.Dispose(), Times.Once);
            _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Never);
        }

        [TestMethod]
        public async Task LateCallbacks_FromThePreviousProcess_CannotStopTheNewSession() {
            var outputs = new List<EventHandler<ProcessOutputEventArgs>>();
            var exits = new List<EventHandler>();
            _launcher.SetupAdd(item => item.OutputDataReceived += It.IsAny<EventHandler<ProcessOutputEventArgs>>())
                .Callback<EventHandler<ProcessOutputEventArgs>>(outputs.Add);
            _launcher.SetupAdd(item => item.Exited += It.IsAny<EventHandler>()).Callback<EventHandler>(exits.Add);
            string Receipt(bool success) => JsonSerializer.Serialize(new VirtualPaperMessageWallpaperLoaded { Success = success }, IpcMessageContext.Default.IpcMessage);
            await _sut.StartAsync();
            FireTick();
            outputs[0](_launcher.Object, new ProcessOutputEventArgs(Receipt(true)));
            exits[0](_launcher.Object, EventArgs.Empty);
            FireTick();
            outputs[1](_launcher.Object, new ProcessOutputEventArgs(Receipt(true)));

            outputs[0](_launcher.Object, new ProcessOutputEventArgs(Receipt(false)));
            exits[0](_launcher.Object, EventArgs.Empty);

            Assert.IsTrue(_sut.IsRunning);
            _launcher.Verify(item => item.Kill(), Times.Never, "An exit receipt needs no termination, and late callbacks must not kill the new process.");
            _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Never);
            _timer.Verify(item => item.Start(), Times.Exactly(2));
            Assert.AreEqual(0, _time.ActiveTimers);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task CloseCommandFailure_CleansUpAndRestarts_AndLocksOnlyAfterReady(bool ready) {
            _settings.Object.Settings.IsRunningLock = true;
            await _sut.StartAsync();
            FireTick();
            if (ready) SimulateWpLoaded();
            _launcher.Setup(item => item.WriteStdin(It.IsAny<string>())).Throws(new InvalidOperationException("Pipe is closed."));

            ReportActivity();

            Assert.IsFalse(_sut.IsRunning);
            Assert.AreEqual(0, _time.ActiveTimers);
            _launcher.Verify(item => item.Kill(), Times.Once);
            _timer.Verify(item => item.Start(), Times.Exactly(2));
            _native.Verify(item => item.LockWorkStation(), ready ? Times.Once() : Times.Never());
        }

        [TestMethod]
        public async Task ExitDuringLaunch_DoesNotRegisterOrReadFromAnExpiredSession() {
            _launcher.Setup(item => item.Launch(It.IsAny<ProcessStartInfo>()))
                .Callback(() => _launcher.Raise(item => item.Exited += null, EventArgs.Empty));
            await _sut.StartAsync();

            FireTick();

            Assert.IsFalse(_sut.IsRunning);
            Assert.AreEqual(0, _time.ActiveTimers);
            _jobService.Verify(item => item.AddProcess(It.IsAny<int>(), PluginName.ScrSaver), Times.Never);
            _launcher.Verify(item => item.BeginOutputReadLine(), Times.Never);
            _timer.Verify(item => item.Start(), Times.Exactly(2));
        }

        [TestMethod]
        [DoNotParallelize]
        public async Task StopWhileWaitingForUpdates_DoesNotEnableAStaleStartRequest() {
            UpdateLock.RegisterAll();
            UpdateLock.ReleaseAll();
            UpdateLock.Lock(PluginName.ScrSaver);
            Task start = _sut.StartAsync();
            try {
                Assert.IsFalse(start.IsCompleted);
                _sut.Stop();
                await start.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally { UpdateLock.ReleaseAll(); }
            _timer.Verify(item => item.Start(), Times.Never);
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(true, false)]
        [DataRow(false, true)]
        [DataRow(true, true)]
        public async Task StopDuringModePreparation_ReleasesLateModeWithoutLaunching(bool dispose, bool isPreview) {
            _sut.Dispose();
            var creation = new TaskCompletionSource<IWallpaperPlayMode>(TaskCreationOptions.RunContinuationsAsynchronously);
            var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var mode = new Mock<IWallpaperPlayMode>();
            mode.Setup(item => item.Dispose()).Callback(() => released.TrySetResult());
            var factory = new Mock<IWallpaperPlayModeFactory>();
            factory.Setup(item => item.CreateAsync(It.IsAny<VirtualPaper.Cores.WpControl.PlayModes.WallpaperModeRequest>(), It.IsAny<CancellationToken>()))
                .Returns(creation.Task);
            _sut = BuildSut(factory.Object);
            await _sut.StartAsync();
            Task<bool>? preview = null;
            if (isPreview) preview = _sut.PreviewAsync();
            else FireTick();
            factory.Verify(item => item.CreateAsync(It.IsAny<VirtualPaper.Cores.WpControl.PlayModes.WallpaperModeRequest>(), It.IsAny<CancellationToken>()), Times.Once);

            if (dispose) _sut.Dispose();
            else _sut.Stop();
            if (preview != null) Assert.IsFalse(await preview.WaitAsync(TimeSpan.FromSeconds(5)));
            creation.SetResult(mode.Object);
            await released.Task.WaitAsync(TimeSpan.FromSeconds(3));

            mode.Verify(item => item.Stop(), Times.Once);
            mode.Verify(item => item.Dispose(), Times.Once);
            _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
            Assert.IsFalse(_sut.IsRunning);
            Assert.AreEqual(0, _time.ActiveTimers);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task RunningChanged_NotifiesFirstReadyAndActualExit_WithoutDuplicates(bool requestClose) {
            var observed = new List<bool>();
            _sut.RunningChanged += (_, _) => observed.Add(_sut.IsRunning);
            await _sut.StartAsync();
            FireTick();
            Assert.IsEmpty(observed);
            SimulateWpLoaded();
            SimulateWpLoaded();
            CollectionAssert.AreEqual(new[] { true }, observed);
            if (requestClose) {
                _sut.Stop();
                CollectionAssert.AreEqual(new[] { true }, observed, "The desktop must stay paused until the visible screen saver exits.");
            }
            SimulateProcessExited();
            CollectionAssert.AreEqual(new[] { true, false }, observed);
        }

        [TestMethod]
        public async Task RunningChanged_FailedStartup_DoesNotPublishRunningButRefreshesAfterExit() {
            var observed = new List<bool>();
            _sut.RunningChanged += (_, _) => observed.Add(_sut.IsRunning);
            await _sut.StartAsync();
            FireTick();
            SimulateWpLoaded(success: false);
            Assert.IsEmpty(observed);
            SimulateProcessExited();
            CollectionAssert.AreEqual(new[] { false }, observed);
        }

        [TestMethod]
        public async Task RunningChanged_FailedObserver_DoesNotPreventOtherObserversOrCleanup() {
            var observed = new List<bool>();
            _sut.RunningChanged += (_, _) => throw new InvalidOperationException("Observer failed.");
            _sut.RunningChanged += (_, _) => observed.Add(_sut.IsRunning);
            await _sut.StartAsync();
            FireTick();
            SimulateWpLoaded();
            SimulateProcessExited();
            CollectionAssert.AreEqual(new[] { true, false }, observed);
            _launcher.Verify(launcher => launcher.Kill(), Times.Never);
        }

        [TestMethod]
        public async Task DisplayChanges_UpdateOnlyTheLayout_WithoutRestartingPlayerOrIdleTimer() {
            var connected = new ObservableCollection<VirtualPaper.Models.Cores.Monitor> {
                new() { DeviceId = "primary", Bounds = new System.Drawing.Rectangle(0, 0, 1920, 1080), IsPrimary = true },
            };
            _monitors.SetupGet(item => item.Monitors).Returns(connected);
            await _sut.StartAsync();
            FireTick();
            SimulateWpLoaded();
            _timer.Invocations.Clear();
            _launcher.Invocations.Clear();
            connected.Add(new() { DeviceId = "side", Bounds = new System.Drawing.Rectangle(-2560, 0, 2560, 1440) });

            _monitors.Raise(item => item.MonitorUpdated += null, EventArgs.Empty);
            _monitors.Raise(item => item.MonitorUpdated += null, EventArgs.Empty);

            _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Once);
            string json = (string)_launcher.Invocations.Single(item => item.Method.Name == nameof(IProcessLauncher.WriteStdin)).Arguments[0];
            var command = JsonSerializer.Deserialize(json, IpcMessageContext.Default.IpcMessage) as VirtualPaperScreenSaverDisplaysCmd;
            Assert.IsNotNull(command);
            Assert.HasCount(2, command.Layout.Displays);
            Assert.IsTrue(_sut.IsRunning);
            _launcher.Verify(item => item.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
            _timer.Verify(item => item.Start(), Times.Never);
            _sut.Dispose();
            _launcher.Invocations.Clear();
            _monitors.Raise(item => item.MonitorUpdated += null, EventArgs.Empty);
            _launcher.Verify(item => item.WriteStdin(It.IsAny<string>()), Times.Never);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task DisplayChange_SendFailure_ClosesWithoutLocking_AndCleansUp(bool closeAlsoFails) {
            var connected = new ObservableCollection<VirtualPaper.Models.Cores.Monitor> {
                new() { DeviceId = "main", Bounds = new System.Drawing.Rectangle(0, 0, 1920, 1080), IsPrimary = true },
            };
            _monitors.SetupGet(item => item.Monitors).Returns(connected);
            await _sut.StartAsync();
            FireTick();
            SimulateWpLoaded();
            _launcher.Setup(item => item.WriteStdin(It.IsAny<string>())).Callback<string>(json => {
                var command = JsonSerializer.Deserialize(json, IpcMessageContext.Default.IpcMessage);
                if (command is VirtualPaperScreenSaverDisplaysCmd || closeAlsoFails && command is VirtualPaperCloseCmd)
                    throw new IOException("Screen saver pipe is unavailable.");
            });
            connected.Add(new() { DeviceId = "side", Bounds = new System.Drawing.Rectangle(1920, 0, 1920, 1080) });

            _monitors.Raise(item => item.MonitorUpdated += null, EventArgs.Empty);
            if (!closeAlsoFails) SimulateProcessExited();

            Assert.IsFalse(_sut.IsRunning);
            Assert.AreEqual(0, _time.ActiveTimers);
            _launcher.Verify(item => item.Kill(), closeAlsoFails ? Times.Once() : Times.Never());
            _timer.Verify(item => item.Start(), Times.Exactly(2));
            _native.Verify(item => item.LockWorkStation(), Times.Never);
        }

        // ----------------------------------------------------------------
        // 白名单管理
        // ----------------------------------------------------------------

        [TestMethod]
        [Description("AddToWhiteList should block launch when that process is in foreground")]
        public void AddToWhiteList_ShouldBlockLaunch() {
            _native.Setup(n => n.GetProcessNameById(It.IsAny<int>())).Returns("notepad");

            _sut.AddToWhiteList("notepad");
            _sut.StartAsync();
            FireTick();

            _launcher.Verify(l => l.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        }

        [TestMethod]
        [Description("RemoveFromWhiteList should allow launch after removal")]
        public void RemoveFromWhiteList_ShouldAllowLaunchAfterRemoval() {
            _native.Setup(n => n.GetProcessNameById(It.IsAny<int>())).Returns("notepad");
            _sut.AddToWhiteList("notepad");

            _sut.RemoveFromWhiteList("notepad");
            _sut.StartAsync();
            FireTick();

            _launcher.Verify(l => l.Launch(It.IsAny<ProcessStartInfo>()), Times.Once);
        }

        [TestMethod]
        [Description("AddToWhiteList should be case-insensitive")]
        public void AddToWhiteList_CaseInsensitive_ShouldBlockLaunch() {
            _native.Setup(n => n.GetProcessNameById(It.IsAny<int>())).Returns("Notepad");

            _sut.AddToWhiteList("notepad"); // 小写加入
            _sut.StartAsync();
            FireTick();

            _launcher.Verify(l => l.Launch(It.IsAny<ProcessStartInfo>()), Times.Never,
                "Whitelist check should be case-insensitive");
        }

        [TestMethod]
        [Description("Adding duplicate entries to whitelist should not cause issues")]
        public void AddToWhiteList_Duplicate_ShouldNotThrow() {
            try {
                _sut.AddToWhiteList("notepad");
                _sut.AddToWhiteList("notepad");
            }
            catch {
                Assert.Fail("Adding duplicate whitelist entry should not throw");
            }
        }

        // ----------------------------------------------------------------
        // IsScreenSaverOn = false 时不应启动
        // ----------------------------------------------------------------

        [TestMethod]
        [Description("Tick should not launch screensaver when IsScreenSaverOn is false")]
        public void Tick_WhenScreenSaverOff_ShouldNotLaunch() {
            _settings.Object.Settings.IsScreenSaverOn = false;
            _sut.StartAsync();

            FireTick();

            _launcher.Verify(l => l.Launch(It.IsAny<ProcessStartInfo>()), Times.Never,
                "Screensaver should not launch when IsScreenSaverOn is false");
        }

        [TestMethod]
        [Description("Disabling screensaver during countdown must stop the timer without launching or restarting it")]
        public async Task Tick_WhenDisabledDuringCountdown_ShouldStopWithoutLaunchingOrRestarting() {
            await _sut.StartAsync();
            _settings.Object.Settings.IsScreenSaverOn = false;
            _timer.Invocations.Clear();

            FireTick();

            Assert.IsNull(_capturedTick, "A disabled screen saver must not keep its idle timer subscribed.");
            _timer.Verify(t => t.Stop(), Times.Once);
            _timer.Verify(t => t.Start(), Times.Never);
            _launcher.Verify(l => l.Launch(It.IsAny<ProcessStartInfo>()), Times.Never);
        }

        // ----------------------------------------------------------------
        // 屏保已在运行时 Tick 不应再次 Launch
        // ----------------------------------------------------------------

        [TestMethod]
        [Description("Tick should not launch screensaver again if it is already running")]
        public void Tick_WhenAlreadyRunning_ShouldNotLaunchAgain() {
            _sut.StartAsync();
            FireTick();
            SimulateWpLoaded(); // IsRunning = true

            // Reset launcher invocation count
            _launcher.Invocations.Clear();

            // Act: fire another tick while screensaver is running
            FireTick();

            _launcher.Verify(l => l.Launch(It.IsAny<ProcessStartInfo>()), Times.Never,
                "Screensaver should not launch again while already running");
        }

        [TestMethod]
        [Description("After screensaver process exits, the next Tick should be allowed to launch again")]
        public void Tick_AfterProcessExited_NextTickCanLaunchAgain() {
            _sut.StartAsync();
            FireTick();
            SimulateWpLoaded();  // IsRunning = true
            SimulateProcessExited();  // IsRunning = false

            // Reset
            _launcher.Invocations.Clear();
            _launcher.Setup(l => l.HasExited).Returns(false); // fresh process

            // Act: fire another tick
            FireTick();

            _launcher.Verify(l => l.Launch(It.IsAny<ProcessStartInfo>()), Times.Once,
                "After process exits and IsRunning resets, next Tick should be able to launch");
        }
    }
}
