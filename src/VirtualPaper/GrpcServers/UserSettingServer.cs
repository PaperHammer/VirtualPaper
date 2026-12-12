using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.DataAssistor;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Grpc.Service.UserSettings;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Models.EditPanel;
using VirtualPaper.Services.Interfaces;
using VirtualPaper.Utils;

namespace VirtualPaper.GrpcServers {
    public class UserSettingServer(
        IMonitorManager monitorManager,
        IUserSettingsService userSetting,
        IUIRunnerService uiRunner) : Grpc_UserSettingsService.Grpc_UserSettingsServiceBase {
        public override Task<Grpc_RecentUseds> GetRecentUseds(Empty request, ServerCallContext context) {
            var resq = new Grpc_RecentUseds();
            foreach (var item in _userSetting.RecentUseds) {
                resq.RecentUseds.Add(new Grpc_RecentUsed {
                    FType = (Grpc_FileType)item.Type,
                    FileName = item.FileName,
                    FilePath = item.FilePath,
                    DateTime = item.DateTime
                });
            }

            return Task.FromResult(resq);
        }

        public override Task<Empty> SetRecentUseds(Grpc_RecentUseds request, ServerCallContext context) {
            _userSetting.RecentUseds.Clear();
            foreach (var item in request.RecentUseds) {
                _userSetting.RecentUseds.Add(new RecentUsed(
                    (Common.FileType)item.FType,
                    item.FileName,
                    item.FilePath,
                    item.DateTime));
            }

            try {
                return Task.FromResult(new Empty());
            }
            finally {
                lock (appRulesWriteLock) {
                    _userSetting.Save<List<IRecentUsed>>();
                }
            }
        }

        public override Task<Grpc_WallpaperLayoutsSettings> GetWallpaperLayouts(Empty request, ServerCallContext context) {
            var resp = new Grpc_WallpaperLayoutsSettings();
            foreach (var layout in _userSetting.WallpaperLayouts) {
                resp.WallpaperLayouts.Add(new Grpc_WallpaperLayout {                    
                    FolderPath = layout.FolderPath,
                    MonitorDeviceId = layout.MonitorDeviceId,
                    MonitorContent = layout.MonitorContent,
                    RType = layout.RType,
                });
            }

            return Task.FromResult(resp);
        }

        public override Task<Grpc_AppRulesSettings> GetAppRulesSettings(Empty request, ServerCallContext context) {
            var resp = new Grpc_AppRulesSettings();
            foreach (var app in _userSetting.AppRules) {
                resp.AppRules.Add(new Grpc_AppRulesData {
                    AppName = app.AppName,
                    Rule = (Grpc_AppRulesEnum)((int)app.Rule)
                });
            }

            return Task.FromResult(resp);
        }

        public override Task<Empty> SetAppRulesSettings(Grpc_AppRulesSettings request, ServerCallContext context) {
            _userSetting.AppRules.Clear();
            foreach (var item in request.AppRules) {
                _userSetting.AppRules.Add(new ApplicationRules(item.AppName, (Common.AppWpRunRulesEnum)(int)item.Rule));
            }

            try {
                return Task.FromResult(new Empty());
            }
            finally {
                lock (appRulesWriteLock) {
                    _userSetting.Save<List<IApplicationRules>>();
                }
            }
        }

        public override Task<Grpc_SettingsData> GetSettings(Empty request, ServerCallContext context) =>
            Task.FromResult(DataAssist.SettingsToGrpc(_userSetting.Settings));

        public override async Task<Empty> SetSettings(Grpc_SettingsData request, ServerCallContext context) {
            bool restartRequired =
                (Common.AppSystemBackdrop)request.SystemBackdrop != _userSetting.Settings.SystemBackdrop;

            if (request.IsAutoStart != _userSetting.Settings.IsAutoStart) {
                _userSetting.Settings.IsAutoStart = request.IsAutoStart;
                try {
                    if (!Common.TestProcessEnvironment.IsEnabled)
                        _ = WindowsAutoStart.SetAutoStart(_userSetting.Settings.IsAutoStart);
                }
                catch (Exception e) {
                    App.Log.Error(e);
                }
            }

            if ((Common.AppTheme)request.ApplicationTheme != _userSetting.Settings.ApplicationTheme) {
                App.ChangeTheme((Common.AppTheme)request.ApplicationTheme);
            }

            if (request.Language != _userSetting.Settings.Language) {
                App.ChangeLanguage(request.Language);
            }

            _userSetting.Settings.SelectedMonitor = _monitorManager.Monitors.FirstOrDefault(x => request.SelectedMonitor.DeviceId == x.DeviceId) ?? _monitorManager.PrimaryMonitor;
            _userSetting.Settings.WallpaperArrangement = (Common.WallpaperArrangement)((int)request.WallpaperArrangement);
            _userSetting.Settings.AppName = request.AppName;
            _userSetting.Settings.AppVersion = request.AppVersion;
            _userSetting.Settings.IsFirstRun = request.IsFirstRun;
            // 旧客户端或其他页面的旧快照不能清除一次性导入标记
            _userSetting.Settings.WindowsWallpapersImportAttempted |= request.WindowsWallpapersImportAttempted;
            if (request.HasRemindUnpreservedIntelligentResults) {
                _userSetting.Settings.RemindUnpreservedIntelligentResults = request.RemindUnpreservedIntelligentResults;
            }
            if (request.HasNavigationAnimationsEnabled) {
                _userSetting.Settings.NavigationAnimationsEnabled = request.NavigationAnimationsEnabled;
            }
            if (request.HasUiHardwareAccelerationEnabled) {
                _userSetting.Settings.UiHardwareAccelerationEnabled = request.UiHardwareAccelerationEnabled;
            }
            if (request.WallpaperTransition != null) {
                _userSetting.Settings.WallpaperTransition = DataAssist.GrpcToWallpaperTransition(request.WallpaperTransition);
            }
            if (request.HasAiUseNoticeVersion) {
                // An older or stale client must not discard an acknowledged notice version.
                _userSetting.Settings.AiUseNoticeVersion = Math.Max(_userSetting.Settings.AiUseNoticeVersion, request.AiUseNoticeVersion);
            }
            // 系统音频同意仅由专用接口修改，通用设置的旧快照不能开启或撤销采集
            _userSetting.Settings.AppFocus = (Common.AppWpRunRulesEnum)((int)request.AppFocusPause);
            _userSetting.Settings.AppFullscreen = (Common.AppWpRunRulesEnum)((int)request.AppFullscreenPause);
            _userSetting.Settings.BatteryPoweredn = (Common.AppWpRunRulesEnum)((int)request.BatteryPause);
            _userSetting.Settings.WallpaperWaitTime = request.WallpaperWaitTime;
            _userSetting.Settings.ProcessTimerInterval = request.ProcessTimerInterval;
            _userSetting.Settings.WallpaperScaling = (Common.WallpaperScaler)((int)request.WallpaperScaling);
            _userSetting.Settings.InputForward = (Common.InputForwardMode)request.InputForward;
            _userSetting.Settings.MouseInputMovAlways = request.MouseInputMovAlways;
            _userSetting.Settings.WallpaperDir = request.WallpaperDir;
            if (request.HasBuiltInWallpapersDir && !string.IsNullOrWhiteSpace(request.BuiltInWallpapersDir)) {
                _userSetting.Settings.BuiltInWallpapersDir = request.BuiltInWallpapersDir;
            }
            _userSetting.Settings.IsAudioOnlyOnDesktop = request.IsAudioOnlyOnDesktop;
            _userSetting.Settings.ApplicationTheme = (Common.AppTheme)request.ApplicationTheme;
            _userSetting.Settings.RemoteDesktop = (Common.AppWpRunRulesEnum)request.RemoteDesktopPause;
            _userSetting.Settings.PowerSaving = (Common.AppWpRunRulesEnum)request.PowerSaveModePause;
            _userSetting.Settings.Language = request.Language;
            _userSetting.Settings.StatuMechanism = (Common.StatuMechanismEnum)request.StatuMechanism;
            _userSetting.Settings.IsUpdated = request.IsUpdated;
            _userSetting.Settings.SystemBackdrop = (Common.AppSystemBackdrop)request.SystemBackdrop;
            _userSetting.Settings.IsScreenSaverOn = request.IsScreenSaverOn;
            _userSetting.Settings.IsRunningLock = request.IsRunningLock;
            _userSetting.Settings.WaitingTime = request.WaitingTime;
            _userSetting.Settings.ScreenSaverEffect = (Common.ScrEffect)request.ScreenSaverEffect;
            // 消息中的 false 表示关闭，不表示未设置；旧客户端未传时保留已有配置
            if (request.ScreenSaverOverlay is { } overlay)
                _userSetting.Settings.ScreenSaverOverlay = DataAssist.GrpcToScreenSaverOverlay(overlay, _userSetting.Settings.ScreenSaverOverlay);
            if (request.ScreenSaverDisplay is { } display) _userSetting.Settings.ScreenSaverDisplay = new() {
                Mode = (Common.Runtime.ScreenSaver.ScreenSaverDisplayMode)display.Mode, MonitorDeviceId = display.MonitorDeviceId,
            };
            if (request.ScreenSaverSource is { } source) _userSetting.Settings.ScreenSaverSource = new() {
                Source = (Common.Runtime.ScreenSaver.ScreenSaverSource)source.Source, WallpaperUid = source.WallpaperUid,
                GroupId = source.GroupId, IntervalSeconds = source.IntervalSeconds, Random = source.Random,
            };

            _userSetting.Settings.WhiteListScr = [];
            foreach (var proc in request.WhiteListScr) {
                _userSetting.Settings.WhiteListScr.Add(new Models.ProcInfo() {
                    ProcName = proc.ProcName,
                    ProcPath = proc.ProcPath,
                    IconPath = proc.IconPath,
                    IsRunning = proc.IsRunning,
                });
            }

            try {
                return new Empty();
            }
            finally {
                lock (settingsWriteLock) {
                    _userSetting.Save<ISettings>();
                }
                if (restartRequired) await _uiRunner.RestartUIAsync();
            }
        }

        private readonly IMonitorManager _monitorManager = monitorManager;
        private readonly IUserSettingsService _userSetting = userSetting;
        private readonly IUIRunnerService _uiRunner = uiRunner;
        private readonly object appRulesWriteLock = new();
        private readonly object settingsWriteLock = new();
    }
}
