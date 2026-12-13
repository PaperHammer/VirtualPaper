using System.Text.Json.Serialization;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Runtime.ScreenSaver;

namespace VirtualPaper.Models.Cores.Interfaces {
    public interface ISettings {
        #region for app
        AppWpRunRulesEnum AppFullscreen { get; set; }
        AppWpRunRulesEnum AppFocus { get; set; }
        AppTheme ApplicationTheme { get; set; }
        AppWpRunRulesEnum BatteryPoweredn { get; set; }
        AppWpRunRulesEnum PowerSaving { get; set; }
        AppWpRunRulesEnum RemoteDesktop { get; set; }
        AppSystemBackdrop SystemBackdrop { get; set; }
        string AppName { get; set; }
        string AppVersion { get; set; }
        string FileVersion { get; set; }
        string Language { get; set; }
        bool IsUpdated { get; set; }
        bool IsAutoStart { get; set; }
        bool IsFirstRun { get; set; }
        /// <summary>已自动触发过 Windows 自带壁纸导入，取消或升级后也不再触发</summary>
        bool WindowsWallpapersImportAttempted { get; set; }
        bool NavigationAnimationsEnabled { get; set; }
        bool UiHardwareAccelerationEnabled { get; set; }
        bool RemindUnpreservedIntelligentResults { get; set; }
        int AiUseNoticeVersion { get; set; }
        bool SystemAudioCaptureEnabled { get; set; }
        #endregion

        #region dirs
        /// <summary>
        /// 壁纸所在位置
        /// </summary>
        string WallpaperDir { get; set; }
        string BuiltInWallpapersDir { get; set; }
        #endregion

        #region play utils
        [JsonIgnore]
        Monitor SelectedMonitor { get; set; }

        bool IsAudioOnlyOnDesktop { get; set; }
        StatuMechanismEnum StatuMechanism { get; set; }

        /// <summary>
        /// 壁纸播放时占位方式
        /// </summary>
        WallpaperScaler WallpaperScaling { get; set; }

        /// <summary>
        /// 壁纸切换效果
        /// </summary>
        WallpaperTransitionOptions WallpaperTransition { get; set; }

        /// <summary>
        /// 加载延时
        /// </summary>
        int WallpaperWaitTime { get; set; }
        #endregion

        #region input
        InputForwardMode InputForward { get; set; }
        bool MouseInputMovAlways { get; set; }
        #endregion

        #region screen settings
        WallpaperArrangement WallpaperArrangement { get; set; }
        #endregion

        #region process utils
        int ProcessTimerInterval { get; set; }
        #endregion

        #region screen saver
        bool IsScreenSaverOn { get; set; }
        ScreenSaverSourceOptions ScreenSaverSource { get; set; }
        ScreenSaverDisplayOptions ScreenSaverDisplay { get; set; }
        ScreenSaverOverlayOptions ScreenSaverOverlay { get; set; }
        bool IsRunningLock { get; set; }
        int WaitingTime { get; set; }
        ScrEffect ScreenSaverEffect { get; set; }
        List<ProcInfo> WhiteListScr { get; set; }
        #endregion
    }
}
