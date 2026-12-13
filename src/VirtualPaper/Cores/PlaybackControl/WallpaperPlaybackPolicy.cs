using System.Diagnostics;
using Microsoft.Win32;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils;
using VirtualPaper.Common.Utils.Hardware;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services.Interfaces;
using VirtualPaper.Utils.Interfcaes;

namespace VirtualPaper.Cores.PlaybackControl {
    /// <summary>
    /// 根据系统环境和用户规则计算状态，不持有或操作播放器
    /// </summary>
    public partial class WallpaperPlaybackPolicy : IWallpaperPlaybackPolicy {
        public event EventHandler<PlaybackStatus>? PlaybackStatusChanged;

        private PlaybackStatus _wallpaperPlaybackStatus;
        public PlaybackStatus WallpaperPlaybackStatus {
            get => _wallpaperPlaybackStatus;
            set { _wallpaperPlaybackStatus = value; PlaybackStatusChanged?.Invoke(this, _wallpaperPlaybackStatus); }
        }

        public WallpaperPlaybackPolicy(
            IUserSettingsService userSettings,
            IMonitorManager monitoeManger,
            IPowerService powerService) {
            _userSettings = userSettings;
            _monitorManger = monitoeManger;
            _powerService = powerService;

            Initialize();
        }

        private void Initialize() {
            WallpaperPlaybackStatus = PlaybackStatus.Play;

            _isLockScreen = IsSystemLocked();
            if (_isLockScreen) {
                ArcLog.GetLogger<WallpaperPlaybackPolicy>().Info("Lockscreen Session already started!");
            }
            SystemEvents.SessionSwitch += SystemEvents_SessionSwitch;
        }

        #region utils
        private void SystemEvents_SessionSwitch(object sender, SessionSwitchEventArgs e) {
            if (e.Reason == SessionSwitchReason.RemoteConnect) {
                _isRemoteSession = true;
                ArcLog.GetLogger<WallpaperPlaybackPolicy>().Info("Remote Desktop Session started!");
            }
            else if (e.Reason == SessionSwitchReason.RemoteDisconnect) {
                _isRemoteSession = false;
                ArcLog.GetLogger<WallpaperPlaybackPolicy>().Info("Remote Desktop Session ended!");
            }
            else if (e.Reason == SessionSwitchReason.SessionLock) {
                _isLockScreen = true;
                ArcLog.GetLogger<WallpaperPlaybackPolicy>().Info("Lockscreen Session started!");
            }
            else if (e.Reason == SessionSwitchReason.SessionUnlock) {
                _isLockScreen = false;
                ArcLog.GetLogger<WallpaperPlaybackPolicy>().Info("Lockscreen Session ended!");
            }
        }

        public IReadOnlyList<WallpaperPlaybackState> Evaluate(bool isScreenSaverRunning) {
            List<WallpaperPlaybackState> states = [];
            if (isScreenSaverRunning) {
                AddWallpaperState(states, AppWpRunRulesEnum.Pause);
            }
            else if (WallpaperPlaybackStatus == PlaybackStatus.Paused || _isLockScreen ||
                (_isRemoteSession && _userSettings.Settings.RemoteDesktop == AppWpRunRulesEnum.Pause)) {
                AddWallpaperState(states, AppWpRunRulesEnum.Pause);
            }
            else if (WallpaperPlaybackStatus == PlaybackStatus.Silence ||
                (_isRemoteSession && _userSettings.Settings.RemoteDesktop == AppWpRunRulesEnum.Silence)) {
                AddWallpaperState(states, AppWpRunRulesEnum.Silence);
            }
            else if (_powerService.GetACPowerStatus() == PowerUtil.ACLineStatus.Offline &&
                _userSettings.Settings.BatteryPoweredn == AppWpRunRulesEnum.Pause) {
                AddWallpaperState(states, AppWpRunRulesEnum.Pause);
            }
            else if (_powerService.GetACPowerStatus() == PowerUtil.ACLineStatus.Offline &&
                _userSettings.Settings.BatteryPoweredn == AppWpRunRulesEnum.Silence) {
                AddWallpaperState(states, AppWpRunRulesEnum.Silence);
            }
            else if (_powerService.GetBatterySaverStatus() == PowerUtil.SystemStatusFlag.On &&
                _userSettings.Settings.PowerSaving == AppWpRunRulesEnum.Pause) {
                AddWallpaperState(states, AppWpRunRulesEnum.Pause);
            }
            else if (_powerService.GetBatterySaverStatus() == PowerUtil.SystemStatusFlag.On &&
                _userSettings.Settings.PowerSaving == AppWpRunRulesEnum.Silence) {
                AddWallpaperState(states, AppWpRunRulesEnum.Silence);
            }
            else {
                AdjustWpBehaviourBaseOnForegroundApp(states);
            }
            return states;
        }

        private void AdjustWpBehaviourBaseOnForegroundApp(List<WallpaperPlaybackState> states) {
            nint fHandle = Native.GetForegroundWindow();
            var isValidWindow = WindowUtil.IsVisibleTopLevelWindows(fHandle);

            #region 焦点是否在桌面
            bool isDesktop;
            if (isValidWindow) {
                isDesktop = WindowUtil.IsExcludedDesktopWindowClass(fHandle);
            }
            else {
                // We assume its desktop, not enough information otherwise since only foreground window is checked.
                isDesktop = fHandle == Native.GetDesktopWindow() || fHandle == Native.GetShellWindow() || WindowUtil.IsExcludedDesktopWindowClass(fHandle);
            }
            #endregion

            #region 预设内容
            try {
                _ = Native.GetWindowThreadProcessId(fHandle, out int processID);
                using Process fProcess = Process.GetProcessById(processID);

                //process with no name, possibly overlay or some other service pgm; resume playback.
                if (string.IsNullOrEmpty(fProcess.ProcessName) || fHandle.Equals(IntPtr.Zero)) {
                    AddWallpaperState(states, AppWpRunRulesEnum.KeepRun);
                    return;
                }

                //looping through custom rules for user defined..
                // 对于指定前台进程的预设置操作
                for (int i = 0; i < _userSettings.AppRules.Count; i++) {
                    var item = _userSettings.AppRules[i];
                    if (string.Equals(item.AppName, fProcess.ProcessName, StringComparison.Ordinal)) {
                        AddWallpaperState(states, item.Rule);
                        return;
                    }
                }
            }
            catch (Exception ex) {
                ArcLog.GetLogger<WallpaperPlaybackPolicy>().Error("Playback Changes for AppRules Error: ", ex);
                //failed to get process info.. maybe remote process; resume playback.
                AddWallpaperState(states, AppWpRunRulesEnum.KeepRun);
                return;
            }
            #endregion

            try {
                bool perScreen = _monitorManger.IsMultiScreen()
                    && _userSettings.Settings.StatuMechanism != StatuMechanismEnum.All;
                IMonitor? focusedMonitor = null;
                if (perScreen) {
                    Native.GetCursorPos(out var position);
                    focusedMonitor = _monitorManger.GetMonitorByPoint(position);
                    if (focusedMonitor == null) return;
                }
                bool expanded = perScreen && _userSettings.Settings.WallpaperArrangement == WallpaperArrangement.Expand;
                var foreground = new ForegroundState(isDesktop,
                    !isDesktop && !expanded && (Native.IsZoomed(fHandle) || IsZoomedCustom(fHandle)),
                    !isDesktop && expanded && IsZoomedSpan(fHandle), focusedMonitor);
                AddForegroundStates(states, foreground);
            }
            catch (Exception ex) {
                ArcLog.GetLogger<WallpaperPlaybackPolicy>().Error("Playback Changes for Focus Error: ", ex);
            }
        }

        private void AddForegroundStates(List<WallpaperPlaybackState> states, ForegroundState foreground) {
            var focusedMonitor = foreground.FocusedMonitor;
            bool expanded = _userSettings.Settings.WallpaperArrangement == WallpaperArrangement.Expand;
            if (focusedMonitor != null && !expanded) {
                foreach (var monitor in _monitorManger.Monitors) {
                    if (monitor.DeviceId != focusedMonitor.DeviceId)
                        AddWallpaperState(states, AppWpRunRulesEnum.Silence, monitor);
                }
            }

            var rule = foreground.IsDesktop ? AppWpRunRulesEnum.KeepRun
                : foreground.IsSpanned ? AppWpRunRulesEnum.Pause
                : foreground.IsFullscreen ? _userSettings.Settings.AppFullscreen
                : _userSettings.Settings.AppFocus;
            var target = foreground.IsDesktop || expanded ? null : focusedMonitor;
            bool forceMute = !foreground.IsDesktop && _userSettings.Settings.IsAudioOnlyOnDesktop;
            AddWallpaperState(states, rule, target, forceMute);
            AddParallaxState(states, foreground.IsDesktop ? AppParallaxRulesEnum.KeepRun : AppParallaxRulesEnum.Pause);
        }

        private readonly record struct ForegroundState(
            bool IsDesktop, bool IsFullscreen, bool IsSpanned, IMonitor? FocusedMonitor);

        private static void AddParallaxState(List<WallpaperPlaybackState> states, AppParallaxRulesEnum nextState, IMonitor? targetMonitor = null) {
            string? deviceId = targetMonitor?.DeviceId;
            if (targetMonitor != null && string.IsNullOrWhiteSpace(deviceId)) return;

            switch (nextState) {
                case AppParallaxRulesEnum.KeepRun:
                    states.Add(new(deviceId, IsParallaxPaused: false));
                    break;
                case AppParallaxRulesEnum.Pause:
                    states.Add(new(deviceId, IsParallaxPaused: true));
                    break;
            }
        }

        private static void AddWallpaperState(List<WallpaperPlaybackState> states, AppWpRunRulesEnum nextState, IMonitor? targetMonitor = null, bool forceMute = false) {
            string? deviceId = targetMonitor?.DeviceId;
            if (targetMonitor != null && string.IsNullOrWhiteSpace(deviceId)) return;

            // 静音只影响音频，不能覆盖暂停；恢复播放时重新按规则设置音频
            switch (nextState) {
                case AppWpRunRulesEnum.KeepRun:
                case AppWpRunRulesEnum.Silence:
                    states.Add(new(deviceId, IsPaused: false,
                        IsMuted: forceMute || nextState == AppWpRunRulesEnum.Silence));
                    break;
                case AppWpRunRulesEnum.Pause:
                    states.Add(new(deviceId, IsPaused: true, IsMuted: true));
                    break;
            }
        }

        /// <summary>
        /// Checks if hWnd window size is >95% for its running screen.
        /// </summary>
        /// <returns>True if window dimensions are greater.</returns>
        private bool IsZoomedCustom(IntPtr hWnd) {
            try {
                Rectangle screenBounds;
                _ = Native.GetWindowRect(hWnd, out Native.RECT appBounds);
                screenBounds = _monitorManger.GetMonitorByHWnd(hWnd).Bounds;
                //If foreground app 95% working-area( -taskbar of _monitor)
                if ((appBounds.Bottom - appBounds.Top) >= screenBounds.Height * .95f && (appBounds.Right - appBounds.Left) >= screenBounds.Width * .95f)
                    return true;
                else
                    return false;
            }
            catch {
                return false;
            }
        }

        /// <summary>
        /// Checks if the hWnd dimension is spanned across All displays.
        /// </summary>
        /// <param name="hWnd"></param>
        /// <returns></returns>
        private bool IsZoomedSpan(IntPtr hWnd) {
            _ = Native.GetWindowRect(hWnd, out Native.RECT appBounds);
            var screenArea = _monitorManger.VirtualScreenBounds;
            // If foreground app 95% working-area( - taskbar of _monitor)
            return ((appBounds.Bottom - appBounds.Top) >= screenArea.Height * .95f &&
               (appBounds.Right - appBounds.Left) >= screenArea.Width * .95f);
        }

        /// <summary>
        /// Checks if LockApp is foreground program.
        /// <para>Could not find a better way to do this quickly,
        /// Lockscreen class is "Windows.UI.Core.CoreWindow" which is used by other windows UI elements.</para>
        /// This should be enough for just checking before subscribing to the Lock/Unlocked windows event.
        /// </summary>
        /// <returns>True if lockscreen is active.</returns>
        private bool IsSystemLocked() {
            bool result = false;
            var fHandle = Native.GetForegroundWindow();
            try {
                _ = Native.GetWindowThreadProcessId(fHandle, out int processID);
                using (Process fProcess = Process.GetProcessById(processID)) {
                    result = fProcess.ProcessName.Equals("LockApp", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { }
            return result;
        }
        #endregion

        #region dispoae
        private bool _isDisposed;
        protected virtual void Dispose(bool disposing) {
            if (!_isDisposed) {
                if (disposing) {
                    SystemEvents.SessionSwitch -= SystemEvents_SessionSwitch;
                }
                _isDisposed = true;
            }
        }

        public void Dispose() {
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }
        #endregion

        private bool _isLockScreen, _isRemoteSession;
        private readonly IUserSettingsService _userSettings;
        private readonly IMonitorManager _monitorManger;
        private readonly IPowerService _powerService;

        public void SimulateLockScreen(bool value) => _isLockScreen = value;
        public void SimulateRemoteSession(bool value) => _isRemoteSession = value;
    }
}
