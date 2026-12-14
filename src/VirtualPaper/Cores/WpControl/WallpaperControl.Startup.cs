using System.ComponentModel;
using System.IO;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Utils;
using VirtualPaper.lang;
using static VirtualPaper.Common.Errors;

namespace VirtualPaper.Cores.WpControl {
    public partial class WallpaperControl {
        private IWpRuntimeData LoadOrCreateRuntimeData(IWpPlayerData data, string monitorContent) {
            string path = Path.Combine(data.FolderPath, monitorContent, data.RType.ToString(), Constants.Field.WpRuntimeDataFileName);
            if (!File.Exists(path))
                return CreateRuntimeData(data.FilePath, data.FolderPath, data.RType, data.DepthFilePath, false, monitorContent);

            var runtime = WpRuntimeData.Load(path);
            if (!runtime.IsAvailable() || runtime.RType != data.RType || runtime.MonitorContent != monitorContent
                || !File.Exists(runtime.WpEffectFilePathUsing) || !File.Exists(runtime.WpEffectFilePathTemplate))
                throw new InvalidDataException($"Wallpaper runtime configuration is unavailable: {path}");
            return runtime;
        }

        private IWpPlayer CreatePlayerForArrangement(IWpPlayerData data, IMonitor monitor, WallpaperArrangement arrangement) {
            var previous = data.Arrangement;
            try {
                data.Arrangement = arrangement;
                return _wallpaperFactory.CreatePlayer(data, monitor);
            }
            catch {
                // 输入可能与旧播放器共享，构造失败时不能改写仍在播放的布局
                data.Arrangement = previous;
                throw;
            }
        }

        private bool CanStartWallpaper(IWpPlayerData data, IMonitor monitor, bool notifyMissingFile = true) {
            if (data.RType == RuntimeType.RUnknown) throw new Exception("rtype error");
            if (!Constants.IsTestMode && _workerW == nint.Zero) {
                ArcLog.GetLogger<WallpaperControl>().Error("WorkerW is not found");
                return false;
            }
            if (!_monitorManager.MonitorExists(monitor)) {
                ArcLog.GetLogger<WallpaperControl>().Info($"Skipping wallpaper, monitor {monitor.DeviceId} not found.");
                WallpaperError?.Invoke(this, new ScreenNotFoundException($"Monitor {monitor.DeviceId} not found."));
                return false;
            }
            if (!File.Exists(data.FilePath)) {
                ArcLog.GetLogger<WallpaperControl>().Info($"Skipping wallpaper, file {data.FilePath} not found.");
                WallpaperError?.Invoke(this, new WallpaperNotFoundException($"{LanguageManager.Instance["WpControl_TextFileNotFound"]}\n{data.FilePath}"));
                if (notifyMissingFile) WallpaperChanged?.Invoke(this, EventArgs.Empty);
                return false;
            }
            return true;
        }

        private bool PreparePlayerStarts(List<PlayerStart> starts, IWpPlayerData data, IMonitor? monitor,
            WallpaperArrangement arrangement, CancellationToken token, IReadOnlyCollection<IMonitor>? targetMonitors = null) {
            IMonitor[] monitors;
            try {
                token.ThrowIfCancellationRequested();
                if (monitor == null || !CanStartWallpaper(data, monitor, notifyMissingFile: false)) return false;
                data.Arrangement = arrangement;
                monitors = targetMonitors?.ToArray()
                    ?? (arrangement == WallpaperArrangement.Duplicate ? _monitorManager.Monitors.ToArray() : [monitor]);
            }
            catch (Exception ex) {
                ReportPlayerStartupError(ex);
                return false;
            }

            bool prepared = true;
            foreach (var display in monitors) {
                try {
                    token.ThrowIfCancellationRequested();
                    starts.Add(new(_wallpaperFactory.CreatePlayer(data, display), arrangement, token));
                }
                catch (Exception ex) {
                    prepared = false;
                    ReportPlayerStartupError(ex);
                }
            }
            return prepared;
        }

        private async Task<bool> StartWallpaperPlayersAsync(List<PlayerStart> starts) {
            // 各启动任务只等待自身进程，不修改共享播放器集合或保存布局
            var results = await Task.WhenAll(starts.Select(async start => {
                try {
                    start.Token.ThrowIfCancellationRequested();
                    bool shown = await start.Player.ShowAsync(start.Token);
                    return (Start: start, Shown: shown, Error: (Exception?)null);
                }
                catch (Exception ex) { return (Start: start, Shown: false, Error: (Exception?)ex); }
            }));

            bool finished = true;
            foreach (var (Start, Shown, Error) in results) {
                var player = Start.Player;
                bool registered = false;
                try {
                    if (Error != null) ReportPlayerStartupError(Error);
                    else if (Shown) {
                        registered = TryRegisterPlayer(player,
                            () => Start.Arrangement == WallpaperArrangement.Expand
                                ? TrySetWallpaperSpanMonitor(player.ProcWindowHandle)
                                : TrySetWallpaperPerMonitor(player.ProcWindowHandle, player.Monitor!), Start.Token);
                    }
                    int index = _monitorManager.Monitors.FindIndex(display => display.DeviceId == player.Monitor?.DeviceId);
                    if (index >= 0) _monitorManager.UpdateTargetMonitorThu(index, registered ? player.Data.ThumbnailPath : string.Empty);
                }
                catch (Exception ex) {
                    finished = false;
                    ReportPlayerStartupError(ex);
                }
                finally {
                    if (!registered) {
                        finished = false;
                        ReleasePlayer(player, close: true);
                        if (Error == null)
                            ArcLog.GetLogger<WallpaperControl>().Error("Failed to set wallpaper as child of WorkerW");
                    }
                }
            }
            return finished;
        }

        private bool TryRegisterPlayer(IWpPlayer instance, Func<bool> attach, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if (_isDisposed || instance.IsExited || instance.Monitor == null
                || !_monitorManager.Monitors.Any(display => display.DeviceId == instance.Monitor.DeviceId)) return false;
            if (!attach()) return false;
            instance.Closing += ClosingEvent;
            int processId = instance.Proc.Id;
            bool addedToJob = _jobService.AddProcess(processId, PluginName.PlayerWeb);
            bool published = false;
            try {
                lock (_wallpapersLock) {
                    // 关闭先撤销模式并取消令牌；登记和移除共用短锁，取消后的实例不能再进入列表
                    token.ThrowIfCancellationRequested();
                    if (_isDisposed || instance.IsExited || instance.Monitor == null
                        || !_monitorManager.Monitors.Any(display => display.DeviceId == instance.Monitor.DeviceId)) return false;
                    _wallpapers.Add(instance);
                    PublishWallpaperSnapshotUnsafe();
                    published = true;
                    return true;
                }
            }
            finally {
                // 已交给 Job、尚未登记就被取消的进程也要从跟踪中撤销，播放器关闭由调用方完成
                if (!published && addedToJob) {
                    try { _jobService.StopPlugin(processId); }
                    catch (Exception ex) { ArcLog.GetLogger<WallpaperControl>().Error(ex); }
                }
            }
        }

        private void ReportPlayerStartupError(Exception error) {
            ArcLog.GetLogger<WallpaperControl>().Error(error);
            WallpaperError?.Invoke(this, error is Win32Exception { NativeErrorCode: 2 }
                ? new WallpaperPluginNotFoundException(error.Message) : error);
        }

        private sealed record PlayerStart(IWpPlayer Player, WallpaperArrangement Arrangement, CancellationToken Token);
    }
}
