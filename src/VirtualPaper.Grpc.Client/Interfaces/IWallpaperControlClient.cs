using VirtualPaper.Common;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Models.Cores;

namespace VirtualPaper.Grpc.Client.Interfaces {
    public interface IWallpaperControlClient : IDisposable {
        event EventHandler? WallpaperChanged;
        event EventHandler<Exception>? WallpaperError;
        event EventHandler? PlayModeChanged;

        Version AssemblyVersion { get; }
        string BaseDirectory { get; }

        #region wallpaper actions
        Task CloseAllWallpapersAsync();
        Task CloseWallpaperAsync(IMonitor monitor);
        Task<Grpc_WpMetaData> GetWallpaperAsync(string folderPath, string monitorContent, string rtype);
        Task<string> GetPlayerStartArgsAsync(
            IWpBasicData data,
            RuntimeType rtype,
            string? depthFilePath,
            CancellationToken token,
            string? wpBasicDataFilePath = null);
        Task<string> GetPlayerStartArgsByMonitorIdAsync(string monitorId, CancellationToken token);
        Task<Grpc_RestartWallpaperResponse> RestartAllWallpapersAsync();
        Task<Grpc_SetWallpaperResponse> SetWallpaperAsync(IMonitor monitor, IWpBasicData metaData, RuntimeType rtype, bool isFromPreview, string? depthFilePath, string? wpEffectFilePathUsing, string? wpEffectFilePathTemplate, string? wpEffectFilePathTemporary, CancellationToken token);
        Task<Grpc_SetWallpaperResponse> StartWallpaperLoopAsync(IMonitor monitor, string groupId, int intervalSeconds, CancellationToken token);
        Task<Grpc_SetWallpaperResponse> StartWallpaperLoopAsync(IMonitor monitor, string groupId, int intervalSeconds, bool random, CancellationToken token);
        Task<Grpc_SetWallpaperResponse> NextWallpaperLoopAsync(IMonitor monitor, CancellationToken token);
        Task<Grpc_SetWallpaperResponse> PreviousWallpaperLoopAsync(IMonitor monitor, CancellationToken token);
        Task<Grpc_SetWallpaperResponse> SetWallpaperLoopRandomAsync(IMonitor monitor, bool enabled, CancellationToken token);
        Task<Grpc_SetWallpaperResponse> SetWallpaperLoopPausedAsync(IMonitor monitor, bool paused, CancellationToken token);
        Task<Grpc_SetWallpaperResponse> StopWallpaperLoopAsync(IMonitor monitor, CancellationToken token);
        Task<WallpaperLoopState> GetWallpaperLoopStateAsync(IMonitor monitor, CancellationToken token);
        Task RefreshWallpaperLoopGroupsAsync(CancellationToken token);
        #endregion

        #region data
        Task<Grpc_WpBasicData?> CreateBasicDataAsync(string sourceFilePath, FileType ftype, CancellationToken token, bool isTemp = false);
        IWpMetadata GetWpMetadataByMonitorThu(string thumbnailPath);
        Task<Grpc_WpBasicData> CreateBasicDataInMemAsync(string filePath, FileType ftype, CancellationToken token);

        #endregion

        #region utils
        Task ChangeWallpaperLayoutFolderPathAsync(string previousDir, string newDir);
        Task<Grpc_MonitorData?> GetRunMonitorByWallpaperAsync(string wpUid);
        Task SendMessageWallpaperAsync(string deviceId, IpcMessage msg);
        Task TakeScreenshotAsync(string monitorId, string savePath);
        Task<Grpc_WpBasicData?> UpdateBasicDataAsync(string folderPath, string folderName, string filePath, FileType ftype);
        #endregion
    }
}
