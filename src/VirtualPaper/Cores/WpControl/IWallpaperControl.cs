using System.Collections.ObjectModel;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils.Files.Models;
using VirtualPaper.Cores.PlaybackControl;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Cores.WpControl {
    /// <summary>
    /// 桌面壁纸控制
    /// </summary>
    public interface IWallpaperControl : IDisposable {
        /// <summary>仍有模式接管播放目标，播放器暂时退出时也继续评估播放规则</summary>
        bool HasPlayModes { get; }
        /// <summary>
        /// Wallpaper set/update/closed.
        /// </summary>
        public event EventHandler? WallpaperChanged;

        /// <summary>
        /// Errors occured in wallpaper core.
        /// </summary>
        public event EventHandler<Exception>? WallpaperError;

        /// <summary>
        /// Wallpaper core services restarted.
        /// </summary>
        public event EventHandler? WallpaperReset;

        /// <summary>
        /// Playback mode changed for a monitor.
        /// </summary>
        public event EventHandler? PlayModeChanged;

        /// <summary>
        /// 桌面窗口句柄
        /// </summary>
        IntPtr DesktopWorkerW { get; }

        /// <summary>
        /// 使用中的壁纸
        /// </summary>
        ReadOnlyCollection<IWpPlayer> Wallpapers { get; }

        /// <summary>查询显示器当前所属的播放模式，未绑定时返回 null</summary>
        PlaybackMode? GetPlayMode(IMonitor? monitor);

        /// <summary>获取显示器当前的播放模式，未绑定或不匹配 TMode 时返回 null</summary>
        TMode? GetPlayMode<TMode>(IMonitor? monitor) where TMode : class, IWallpaperPlayMode;

        /// <summary>将播放策略的判断结果应用到当前播放器</summary>
        void ApplyPlaybackStates(IReadOnlyList<WallpaperPlaybackState> states);

        #region wallpaper actions
        void CloseAllWallpapers();
        void CloseWallpaper(IMonitor monitor);
        (string?, RuntimeType?) GetPrimaryWpFilePathRType();
        IWpMetadata GetWallpaperByFolderPath(string folderPath, string monitorContent, string rtype);
        IWpBasicData GetWpBasicDataByForlderPath(string folderPath);
        string GetPlayerStartArgsInRunning(string monitorId);
        string? GetPlayerStartArgs(
            IWpPlayerData wpPlayingData,
            string? wpBasicDataFilePath = null,
            CancellationToken token = default);
        Task ResetWallpaperAsync();
        Task<Grpc_RestartWallpaperResponse> RestoreWallpaperAsync();
        /// <summary>通过统一工厂创建并应用模式，主控接管模式的停止和释放</summary>
        Task<Grpc_SetWallpaperResponse> SetWallpaperAsync(WallpaperModeRequest request, IMonitor monitor, CancellationToken token = default);
        void SeekWallpaper(IWpPlayerData data, float seek, PlaybackPosType type);
        void SeekWallpaper(IMonitor monitor, float seek, PlaybackPosType type);
        void SendMessageWallpaper(string deviceId, string ipcMsg);
        #endregion

        #region data
        IWpBasicData CreateBasicData(string filePath, FileType ftype, string? folderName = null, bool isAutoSave = true, CancellationToken token = default);
        IWpBasicData CreateBasicDataInMem(string filePath, FileType ftype, string? folderName = null, bool isAutoSave = true, CancellationToken token = default);
        IWpRuntimeData CreateRuntimeData(string filePath, string folderPath, RuntimeType rtype, string? depthFilePath, bool isPreview, string monitorContent);
        Task<IWpBasicData> UpdateBasicDataAsync(string folderPath, string folderName, string filePath, FileType ftype, CancellationToken token = default);
        #endregion

        #region utils
        //nint GetWorkWHwnd();
        //nint GetProgmanHwnd();
        void ChangeWallpaperLayoutFolrderPath(string previousDir, string newDir);
        FileProperty GetWpProperty(string filePath, FileType ftype);
        Grpc_MonitorData GetRunMonitorByWallpaper(string wpUid);
        #endregion
    }
}
