using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.Files;
using VirtualPaper.Common.Utils.Files.Models;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Common.Utils.Shell;
using VirtualPaper.Cores.AppUpdate;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.DataAssistor;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services.Interfaces;
using VirtualPaper.Utils;
using VirtualPaper.Utils.BasicDataBuilders;
using VirtualPaper.Utils.Interfcaes;
using WinEventHook;
using static VirtualPaper.Common.Errors;

namespace VirtualPaper.Cores.WpControl {
    public partial class WallpaperControl : IWallpaperControl {
        public event EventHandler? WallpaperChanged;
        public event EventHandler<Exception>? WallpaperError;
        public event EventHandler? WallpaperReset;

        public nint DesktopWorkerW => _workerW;
        public ReadOnlyCollection<IWpPlayer> Wallpapers => _wallpapers.AsReadOnly();

        public WallpaperControl(
            IWallpaperPlayModeFactory playModeFactory,
            IUserSettingsService userSettings,
            IMonitorManager monitorManager,
            IWallpaperFactory wallpaperFactory,
            INativeService nativeService,
            IJobService jobService) {
            this._playModeFactory = playModeFactory;
            this._userSettings = userSettings;
            this._monitorManager = monitorManager;
            this._wallpaperFactory = wallpaperFactory;
            this._nativeService = nativeService;
            this._jobService = jobService;

            if (SystemParameters.HighContrast)
                ArcLog.GetLogger<WallpaperControl>().Warn("Highcontrast mode detected, some functionalities may not work properly.");

            this._monitorManager.MonitorUpdated += MonitorSettingsChanged_Hwnd;
            this.WallpaperChanged += SetupDesktop_WallpaperChanged;

            _jobService.PluginsUpdateFinishedEvent += (s, e) => {
                _ = RestoreWallpaperAsync();
            };

            SystemEvents.SessionSwitch += (s, e) => {
                if (e.Reason == SessionSwitchReason.SessionUnlock) {
                    if (!(DesktopWorkerW == IntPtr.Zero || Native.IsWindow(DesktopWorkerW))) {
                        ArcLog.GetLogger<WallpaperControl>().Info("WorkerW invalid after unlock, resetting..");
                        ResetWallpaperAsync();
                    }
                    else {
                        if (Wallpapers.Any(x => x.IsExited)) {
                            ArcLog.GetLogger<WallpaperControl>().Info("Wallpaper crashed after unlock, resetting..");
                            ResetWallpaperAsync();
                        }
                    }
                }
            };

            // Initialize WorkerW
            UpdateWorkerW();

            try {
                if (_workerW != IntPtr.Zero) {
                    ArcLog.GetLogger<WallpaperControl>().Info("Hooking WorkerW events..");
                    var dwThreadId = Native.GetWindowThreadProcessId(_workerW, out int dwProcessId);
                    _workerWHook = new WindowEventHook(WindowEvent.EVENT_OBJECT_DESTROY);
                    _workerWHook.HookToThread(dwThreadId);
                    _workerWHook.EventReceived += WorkerWHook_EventReceived;
                }
                else {
                    ArcLog.GetLogger<WallpaperControl>().Error("Failed to initialize Core, WorkerW is NULL");
                }
            }
            catch (Exception ex) {
                ArcLog.GetLogger<WallpaperControl>().Error($"WorkerW hook failed: {ex.Message}");
            }
        }

        #region wallpaper actions
        public void CloseAllWallpapers() {
            StopPlayModes(PlayModeStopScope.All);
            CloseAllWallpaperPlayers();
        }

        private void CloseAllWallpaperPlayers(bool notify = true) {
            if (_monitorManager.Monitors.Count > 0) {
                foreach (var item in _monitorManager.Monitors) {
                    item.ThumbnailPath = string.Empty;
                }
            }

            var tmp = _wallpapers.ToList();
            if (tmp.Count > 0) {
                foreach (var instance in tmp) ReleasePlayer(instance, close: true);
                if (notify) WallpaperChanged?.Invoke(this, EventArgs.Empty);

                ArcLog.GetLogger<WallpaperControl>().Info("Closed all wallpapers");
            }
        }

        public void CloseWallpaper(IMonitor? monitor) {
            if (monitor == null || string.IsNullOrWhiteSpace(monitor.DeviceId)) {
                ArcLog.GetLogger<WallpaperControl>().Warn("Cannot close wallpaper: the monitor is null or its device ID is empty.");
                return;
            }
            if (!_monitorManager.Monitors.Any(display => display.DeviceId == monitor.DeviceId)
                && !_wallpapers.Any(player => player.Monitor?.DeviceId == monitor.DeviceId)) return;
            bool shared = StopPlayModes(PlayModeStopScope.Target, monitor);
            if (shared || _wallpapers.Any(player => player.Data.Arrangement != WallpaperArrangement.Per))
                CloseAllWallpaperPlayers();
            else CloseWallpaperPlayers(monitor);
        }

        private void CloseWallpaperPlayers(IMonitor monitor) {

            int idx = _monitorManager.Monitors.FindIndex(item => item.DeviceId == monitor.DeviceId);
            if (idx >= 0) _monitorManager.Monitors[idx].ThumbnailPath = string.Empty;

            var toClose = _wallpapers
                .Where(x => x.Monitor?.DeviceId == monitor.DeviceId)
                .ToList();
            if (toClose.Count > 0) {
                foreach (var instance in toClose) ReleasePlayer(instance, close: true);
                WallpaperChanged?.Invoke(this, EventArgs.Empty);

                ArcLog.GetLogger<WallpaperControl>().Info("Closed wallpaper at _monitor: " + monitor.DeviceId);
            }
        }

        public (string?, RuntimeType?) GetPrimaryWpFilePathRType() {
            var playingData = _wallpapers.FirstOrDefault(x => x.Monitor.IsPrimary);

            return (playingData?.Data.FilePath, playingData?.Data.RType);
        }

        public IWpMetadata GetWallpaperByFolderPath(string folderPath, string monitorContent, string rtype) {
            IWpMetadata data = WallpaperUtil.GetWallpaperByFolder(folderPath, monitorContent, rtype);

            return data;
        }

        public IWpBasicData GetWpBasicDataByForlderPath(string folderPath) {
            IWpBasicData data = WallpaperUtil.GetWpBasicDataByForlderPath(folderPath);

            return data;
        }

        public string? GetPlayerStartArgs(
            IWpPlayerData data,
            string? wpBasicDataFilePath = null,
            CancellationToken token = default) {
            var wpRuntimeData = CreateRuntimeData(data.FilePath, data.FolderPath, data.RType, data.DepthFilePath, true, _userSettings.Settings.SelectedMonitor.Content);
            DataAssist.FromRuntimeDataGetPlayerData(data, wpRuntimeData);

            var startArgs = _wallpaperFactory.CreatePlayerStartArgs(data, true, wpBasicDataFilePath);

            return startArgs;
        }

        public string GetPlayerStartArgsInRunning(string monitorId) {
            var instance = _wallpapers.FirstOrDefault(x => x.Monitor.DeviceId == monitorId);
            if (instance != null) {
                return instance.StartArgs;
            }
            return string.Empty;
        }

        public async Task ResetWallpaperAsync() {
            await _semaphoreSlimWallpaperLoadingLock.WaitAsync();
            PlayModeSession[] restoring = [];
            bool changed = false;
            try {
                ArcLog.GetLogger<WallpaperControl>().Info("Restarting wallpaper service..");
                // Copy existing wallpapers
                var originalWallpapers = Wallpapers.Select(player =>
                    (player.Data, player.Monitor, Session: FindPlayMode(player))).ToArray();
                restoring = originalWallpapers.Select(item => item.Session).OfType<PlayModeSession>().Distinct().ToArray();
                lock (_playModesLock) {
                    foreach (var session in restoring) session.IsStarting = true;
                }
                changed = originalWallpapers.Length > 0;
                CloseAllWallpaperPlayers(notify: false);
                // Restart _workerW
                UpdateWorkerW();
                if (_workerW == IntPtr.Zero) {
                    // Final attempt
                    ArcLog.GetLogger<WallpaperControl>().Info("Retry creating WorkerW after delay..");
                    await Task.Delay(500);
                    UpdateWorkerW();
                }
                var starts = new List<PlayerStart>();
                foreach (var item in originalWallpapers) {
                    if (item.Session != null && !IsCurrentPlayMode(item.Session)) continue;
                    var arrangement = item.Session?.Target.Arrangement ?? _userSettings.Settings.WallpaperArrangement;
                    PreparePlayerStarts(starts, item.Data, item.Monitor, arrangement, item.Session?.Mode.StoppingToken ?? default);
                    if (arrangement != WallpaperArrangement.Per) break;
                }
                await StartWallpaperPlayersAsync(starts);
            }
            finally {
                try {
                    lock (_playModesLock) {
                        foreach (var session in restoring) session.IsStarting = false;
                    }
                    // 按会话发布恢复完成通知，回调在模式锁外执行
                    foreach (var session in restoring) session.Context?.NotifyPlayerRestoreCompleted();
                    StopPlayModes(PlayModeStopScope.InvalidOnly);
                    if (changed) WallpaperChanged?.Invoke(this, EventArgs.Empty);
                }
                finally { _semaphoreSlimWallpaperLoadingLock.Release(); }
            }
        }

        public async Task<Grpc_RestartWallpaperResponse> RestoreWallpaperAsync() {
            Grpc_RestartWallpaperResponse response = new();

            // Wait for any pending plugin update to complete
            await UpdateLock.WaitAllAsync();

            try {
                ArcLog.GetLogger<WallpaperControl>().Info("Restore wallpapers...");
                var wallpaperLayouts = _userSettings.WallpaperLayouts.ToList().AsReadOnly();
                if (_userSettings.Settings.WallpaperArrangement == WallpaperArrangement.Expand ||
                    _userSettings.Settings.WallpaperArrangement == WallpaperArrangement.Duplicate) {
                    if (wallpaperLayouts.Count > 0) {
                        var monitor = _monitorManager.PrimaryMonitor;
                        if (monitor == null) {
                            ArcLog.GetLogger<WallpaperControl>().Warn("No primary display is available for wallpaper restoration.");
                            return response;
                        }
                        var layout = wallpaperLayouts.FirstOrDefault(item => item.MonitorDeviceId == monitor.DeviceId)
                            ?? wallpaperLayouts[0];
                        var data = GetRestoredPlayerData(layout, monitor)
                            ?? throw new InvalidDataException("Wallpaper metadata is unavailable.");
                        response.IsFinished = (await SetWallpaperAsync(new WallpaperModeRequest.Normal(data), monitor)).IsFinished;
                    }
                    else response.IsFinished = true;
                }
                else {
                    response.IsFinished = await RestoreAsync(wallpaperLayouts);
                }
            }
            catch (Exception e) {
                ArcLog.GetLogger<WallpaperControl>().Error($"Failed to restore wallpaper: {e}");
            }

            return response;
        }

        private async Task<Grpc_SetWallpaperResponse> ApplyWallpaperCoreAsync(
            IWpPlayerData data,
            IMonitor? monitor,
            WallpaperArrangement arrangement,
            bool isFromPreview = false,
            CancellationToken token = default) {
            Grpc_SetWallpaperResponse response = new() {
                IsFinished = true
            };
            // 本次操作是否已经成功加入过至少一个播放器
            bool startedAnyPlayer = false;
            bool closedAnyPlayer = false;

            try {
                token.ThrowIfCancellationRequested();
                ArcLog.GetLogger<WallpaperControl>().Info($"Setting wallpaper: {data.FilePath}");

                if (monitor == null || !CanStartWallpaper(data, monitor)) {
                    response.IsFinished = false;
                    return response;
                }

                if (isFromPreview) {
                    if (!File.Exists(data.WpEffectFilePathUsing)) {
                        throw new FileNotFoundException("Preview effect configuration is missing.", data.WpEffectFilePathUsing);
                    }
                    var runtimeData = await GetAndSaveTempRuntimeDataAsync(data, monitor.Content);
                    DataAssist.FromRuntimeDataGetPlayerData(data, runtimeData);
                }
                // restore 时避免覆盖已有的自定义配置
                else if (data.WpEffectFilePathUsing == string.Empty) {
                    string content = arrangement == WallpaperArrangement.Per ? monitor.Content : arrangement.ToString();
                    var wpRuntimeData = LoadOrCreateRuntimeData(data, content);
                    DataAssist.FromRuntimeDataGetPlayerData(data, wpRuntimeData);
                }                

                token.ThrowIfCancellationRequested();
                int monitorIdx = _monitorManager.Monitors.FindIndex(x => x.DeviceId == monitor.DeviceId);

                switch (arrangement) {
                    case WallpaperArrangement.Per: {
                            var runningInstance = _wallpapers.Find(x => x.Monitor?.DeviceId == monitor.DeviceId && x.Data.RType == data.RType && x.Data.Arrangement == WallpaperArrangement.Per);
                            bool replaceShared = _wallpapers.Any(player => player.Data.Arrangement != WallpaperArrangement.Per);
                            if (runningInstance != null) {
                                data.Arrangement = WallpaperArrangement.Per;
                                runningInstance.Update(data);
                                _monitorManager.UpdateTargetMonitorThu(monitorIdx, data.ThumbnailPath);
                                break;
                            }
                            IWpPlayer instance = CreatePlayerForArrangement(data, monitor, WallpaperArrangement.Per);
                            if (replaceShared) CloseAllWallpaperPlayers();
                            else CloseWallpaperPlayers(monitor);
                            if (!await TryStartPlayerAsync(instance,
                                () => TrySetWallpaperPerMonitor(instance.ProcWindowHandle, monitor), token)) {
                                _monitorManager.UpdateTargetMonitorThu(monitorIdx, string.Empty);
                                ArcLog.GetLogger<WallpaperControl>().Error("Failed to set wallpaper as child of WorkerW");

                                response.IsFinished = false;
                            }
                            else {
                                startedAnyPlayer = true;
                                _monitorManager.UpdateTargetMonitorThu(monitorIdx, data.ThumbnailPath);
                            }
                        }
                        break;
                    case WallpaperArrangement.Expand: {
                            var runningInstance = _wallpapers.Find(x => x.Monitor?.DeviceId == monitor.DeviceId && x.Data.RType == data.RType && x.Data.Arrangement == WallpaperArrangement.Expand);
                            if (runningInstance != null) {
                                data.Arrangement = WallpaperArrangement.Expand;
                                runningInstance.Update(data);
                                _monitorManager.UpdateTargetMonitorThu(monitorIdx, data.ThumbnailPath);
                                break;
                            }
                            IWpPlayer instance = CreatePlayerForArrangement(data, monitor, WallpaperArrangement.Expand);
                            CloseAllWallpaperPlayers();
                            if (!await TryStartPlayerAsync(instance,
                                () => TrySetWallpaperSpanMonitor(instance.ProcWindowHandle), token)) {
                                _monitorManager.UpdateTargetMonitorThu(monitorIdx, string.Empty);
                                ArcLog.GetLogger<WallpaperControl>().Error("Failed to set wallpaper as child of WorkerW");

                                response.IsFinished = false;
                            }
                            else {
                                startedAnyPlayer = true;
                                _monitorManager.UpdateTargetMonitorThu(monitorIdx, data.ThumbnailPath);
                            }
                        }
                        break;
                    case WallpaperArrangement.Duplicate: {
                            closedAnyPlayer = _wallpapers.Count > 0;
                            CloseAllWallpaperPlayers(notify: false);
                            var starts = new List<PlayerStart>();
                            bool prepared = PreparePlayerStarts(starts, data, monitor, arrangement, token);
                            bool started = await StartWallpaperPlayersAsync(starts);
                            response.IsFinished = prepared && started;
                            startedAnyPlayer = _wallpapers.Count > 0;
                        }
                        break;
                }
                // 多屏情况下可能出现“部分成功、整体失败”，后面需要据此保存实际布局
                if (response.IsFinished || startedAnyPlayer || closedAnyPlayer) {
                    WallpaperChanged?.Invoke(this, EventArgs.Empty);
                }
            }
            catch (Win32Exception ex) {
                response.IsFinished = false;
                ArcLog.GetLogger<WallpaperControl>().Error(ex);
                if (ex.NativeErrorCode == 2) //ERROR_FILE_NOT_FOUND
                    WallpaperError?.Invoke(this, new WallpaperPluginNotFoundException(ex.Message));
                else
                    WallpaperError?.Invoke(this, ex);
                if (startedAnyPlayer || closedAnyPlayer) WallpaperChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex) {
                response.IsFinished = false;
                ArcLog.GetLogger<WallpaperControl>().Error(ex);
                WallpaperError?.Invoke(this, ex);
                WallpaperChanged?.Invoke(this, EventArgs.Empty);
            }
            return response;
        }

        //private void UpdateWallpaper(IWpPlayer instance) {
        //    var monitorDeviceId = instance.Monitor.DeviceId;
        //    foreach (var item in _monitorManager.Monitors) {
        //        if (item.DeviceId == monitorDeviceId) {
        //            continue;
        //        }

        //        var targetInstance = _wallpapers.FirstOrDefault(x => x.Monitor.DeviceId == item.DeviceId);
        //        if (targetInstance == null) {
        //            SetWallpaperAsync(new WallpaperModeRequest.Normal(instance.Data), _monitorManager.PrimaryMonitor);
        //        }
        //        else {
        //            targetInstance?.SendMessage(new VirtualPaperUpdateCmd() {
        //                FilePath = instance.Data.FilePath,
        //                RType = instance.Data.RType.ToString(),
        //                WpEffectFilePathTemplate = instance.Data.WpEffectFilePathTemplate,
        //                WpEffectFilePathTemporary = instance.Data.WpEffectFilePathTemporary,
        //                WpEffectFilePathUsing = instance.Data.WpEffectFilePathUsing,
        //            });
        //        }
        //    }
        //}

        public void SeekWallpaper(IWpPlayerData playerData, float seek, PlaybackPosType type) {
            _wallpapers.ForEach(x => {
                if (x.Data == playerData) {
                    x.SetPlaybackPos(seek, type);
                }
            });
        }

        public void SeekWallpaper(IMonitor monitor, float seek, PlaybackPosType type) {
            _wallpapers.ForEach(x => {
                if (x.Monitor == monitor) {
                    x.SetPlaybackPos(seek, type);
                }
            });
        }

        public void SendMessageWallpaper(string deviceId, string ipcMsg) {
            IpcMessage msg = JsonSerializer.Deserialize(ipcMsg, IpcMessageContext.Default.IpcMessage)!;
            var arrangement = _userSettings.Settings.WallpaperArrangement;
            _wallpapers.ForEach(x => {
                if (arrangement == WallpaperArrangement.Duplicate || x.Monitor?.DeviceId == deviceId) {
                    x.SendMessage(msg);
                }
            });
        }
        #endregion

        #region data
        public IWpBasicData CreateBasicData(
            string filePath,
            FileType ftype,
            string? folderName = null,
            bool isAutoSave = true,
            CancellationToken token = default) {
            WpBasicData data = new();
            string folderPath = string.Empty;

            try {
                data.FType = ftype;
                data.AppInfo = new() {
                    AppName = _userSettings.Settings.AppName,
                    AppVersion = _userSettings.Settings.AppVersion,
                    FileVersion = Constants.CoreField.FileVersion,
                };
                data.IsSubscribed = true;

                // 创建随机不重复文件夹，并更新 wallpaperUid
                folderName ??= Path.GetRandomFileName();
                data.FolderName = folderName;
                data.WallpaperUid = "LCL" + folderName;
                folderPath = Path.Combine(_userSettings.Settings.WallpaperDir, folderName);
                data.FolderPath = folderPath;

                // 委托给对应 FileType 的 Builder 完成类型特定的构建
                Directory.CreateDirectory(folderPath);
                _builderRegistry.Get(ftype).Build(filePath, folderPath, folderName, data, token);

                data.CreatedTime = DateTime.UtcNow;
                if (isAutoSave) {
                    data.Save();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) {
                if (Directory.Exists(folderPath)) {
                    Directory.Delete(folderPath, true);
                }

                throw;
            }
            catch (Exception ex) {
                ArcLog.GetLogger<WallpaperControl>().Error(ex);

                if (Directory.Exists(folderPath)) {
                    Directory.Delete(folderPath, true);
                }

                throw;
            }

            return data;
        }

        public IWpBasicData CreateBasicDataInMem(
            string filePath,
            FileType ftype,
            string? folderName = null,
            bool isAutoSave = true,
            CancellationToken token = default) {
            WpBasicData data = new();
            string folderPath = string.Empty;

            try {
                data.FType = ftype;
                data.AppInfo = new() {
                    AppName = _userSettings.Settings.AppName,
                    AppVersion = _userSettings.Settings.AppVersion,
                    FileVersion = _userSettings.Settings.FileVersion,
                };
                data.IsSubscribed = true;

                // 创建随机不重复文件夹，并更新 wallpaperUid
                folderName ??= Path.GetRandomFileName();
                data.FolderName = folderName;
                data.WallpaperUid = folderName;
                folderPath = Path.Combine(Constants.CommonPaths.TempDir, folderName);
                //_data.FolderPath = wallpaperUid;

                //// 创建壁纸存储路径与自定义配置文件路径,将原壁纸复制到 folder 下                
                Directory.CreateDirectory(folderPath);
                //string destFilePath = Path.Combine(wallpaperUid, folderName + Path.GetExtension(filePath));
                //if (filePath != destFilePath) {
                //    File.Copy(filePath, destFilePath, true);
                //}
                data.FilePath = filePath;

                #region 创建展示缩略图
                string thumbnailPath = Path.Combine(folderPath, folderName + Constants.Field.ThumGifSuff);
                WallpaperUtil.CreateGif(filePath, thumbnailPath, ftype, token);
                data.ThumbnailPath = thumbnailPath;
                #endregion

                #region 文件元数据
                var fileProperty = WallpaperUtil.GetWpProperty(filePath, ftype);
                data.Resolution = fileProperty.Resolution;
                data.AspectRatio = fileProperty.AspectRatio;
                data.FileSize = fileProperty.FileSize;
                data.FileExtension = fileProperty.FileExtension;

                //string basicDatafilePath = Path.Combine(wallpaperUid, Constants.Field.WpBasicDataFileName);
                //if (isAutoSave) {
                //    _data.Save();
                //}
                #endregion
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) {
                if (Directory.Exists(folderPath)) {
                    Directory.Delete(folderPath, true);
                }

                throw;
            }
            catch (Exception ex) {
                ArcLog.GetLogger<WallpaperControl>().Error(ex);

                if (Directory.Exists(folderPath)) {
                    Directory.Delete(folderPath, true);
                }

                throw;
            }

            return data;
        }

        private async Task<WpRuntimeData> GetAndSaveTempRuntimeDataAsync(IWpPlayerData playerData, string monitorContent) {
            WpRuntimeData data = new();

            try {
                data.AppInfo = new() {
                    AppName = _userSettings.Settings.AppName,
                    AppVersion = _userSettings.Settings.AppVersion,
                    FileVersion = _userSettings.Settings.FileVersion,
                };
                data.MonitorContent =
                    _userSettings.Settings.WallpaperArrangement switch {
                        WallpaperArrangement.Per => monitorContent,
                        WallpaperArrangement.Duplicate => "Duplicate",
                        WallpaperArrangement.Expand => "Expand",
                        _ => monitorContent
                    };
                data.FolderPath = playerData.FolderPath;
                data.RType = playerData.RType;

                data.WpEffectFilePathTemplate = playerData.WpEffectFilePathTemplate;
                data.WpEffectFilePathUsing = playerData.WpEffectFilePathUsing;
                data.WpEffectFilePathTemporary = playerData.WpEffectFilePathTemporary;
                //File.Copy(data.WpEffectFilePathTemporary, data.WpEffectFilePathUsing, true);
                data.DepthFilePath = playerData.DepthFilePath;

                // Installed wallpapers can live in either the user library or the
                // built-in library. Keep their preview settings beside that wallpaper.
                string temporaryRoot = Path.TrimEndingDirectorySeparator(Constants.CommonPaths.TempDir) + Path.DirectorySeparatorChar;
                string storageRoot = playerData.FolderPath.StartsWith(temporaryRoot, StringComparison.OrdinalIgnoreCase)
                    ? _userSettings.Settings.WallpaperDir
                    : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(playerData.FolderPath)))!;
                await data.FromTempMoveToInstallPathAsync(storageRoot);
            }
            catch (Exception ex) {
                ArcLog.GetLogger<WallpaperControl>().Error(ex);
                throw;
            }

            return data;
        }

        public IWpRuntimeData CreateRuntimeData(
            string filePath,
            string folderPath,
            RuntimeType rtype,
            string? depthFilePath,
            bool isPreview,
            string monitorContent) {
            WpRuntimeData data = new();
            string wpEffectFilePathTemplate = string.Empty;
            string wpEffectFilePathTemporary = string.Empty;
            string wpEffectFilePathUsing = string.Empty;
            string storageFilePath = isPreview ? Path.Combine(Constants.CommonPaths.TempDir, Path.GetFileName(folderPath)) : folderPath;

            try {
                if (!Directory.Exists(storageFilePath)) {
                    Directory.CreateDirectory(storageFilePath);
                }

                data.AppInfo = new() {
                    AppName = _userSettings.Settings.AppName,
                    AppVersion = _userSettings.Settings.AppVersion,
                    FileVersion = _userSettings.Settings.FileVersion,
                };
                data.MonitorContent = monitorContent.ToString();
                data.FolderPath = storageFilePath;
                data.RType = rtype;

                wpEffectFilePathTemplate =
                    WallpaperUtil.CreateWpEffectFileTemplate(
                        storageFilePath,
                        rtype);
                data.WpEffectFilePathTemplate = wpEffectFilePathTemplate;

                wpEffectFilePathTemporary =
                    WallpaperUtil.CreateWpEffectFileUsingOrTemporary(
                       1,
                       storageFilePath,
                       wpEffectFilePathTemplate,
                       data.MonitorContent,
                       rtype);
                data.WpEffectFilePathTemporary = wpEffectFilePathTemporary;

                wpEffectFilePathUsing =
                   WallpaperUtil.CreateWpEffectFileUsingOrTemporary(
                       0,
                       storageFilePath,
                       wpEffectFilePathTemplate,
                       data.MonitorContent,
                       rtype);
                data.WpEffectFilePathUsing = wpEffectFilePathUsing;

                if (rtype == RuntimeType.RImage3D) {
                    data.DepthFilePath = depthFilePath!;
                }

                data.Save();
            }
            catch (Exception ex) {
                ArcLog.GetLogger<WallpaperControl>().Error(ex);
                // 已入库目录可能包含用户素材，运行配置创建失败时保留文件并上报失败
                throw;
            }

            return data;
        }

        public async Task<IWpBasicData> UpdateBasicDataAsync(
            string folderPath,
            string folderName,
            string filePath,
            FileType ftype,
            CancellationToken token = default) {
            var data = (WpBasicData)await WallpaperMetadataMigrator.MigrateAsync(folderPath,
                oldData => RebuildLegacyBasicData(oldData, folderName, filePath, ftype, token), token);
            token.ThrowIfCancellationRequested();
            // Format migration and refreshing derived media properties are separate:
            // an already-current wallpaper must still be refreshable on every request.
            if (data.FType is FileType.FImage or FileType.FGif or FileType.FVideo) {
                var properties = WallpaperUtil.GetWpProperty(data.FilePath, data.FType);
                data.Resolution = properties.Resolution;
                data.AspectRatio = properties.AspectRatio;
                data.FileSize = properties.FileSize;
                data.FileExtension = properties.FileExtension;
            }
            else if (data.FType == FileType.FWebZip) {
                data.Resolution = data.AspectRatio = "-";
                data.FileExtension = ".zip";
                // The original archive size cannot be recovered from an installed Web project.
                if (string.IsNullOrWhiteSpace(data.FileSize)) data.FileSize = "-";
            }
            data.AppInfo.AppName = _userSettings.Settings.AppName;
            data.AppInfo.AppVersion = _userSettings.Settings.AppVersion;
            token.ThrowIfCancellationRequested();
            await data.SaveMetadataAsync();
            return data;
        }

        private IWpBasicData RebuildLegacyBasicData(
            WpBasicData oldData, string folderName, string filePath, FileType ftype, CancellationToken token) {
            IWpBasicData newData = CreateBasicData(filePath, ftype, token: token, folderName: folderName, isAutoSave: false)
                ?? throw new Exception("Create basic-data error");

            try {
                newData.Merge(oldData);
                newData.WallpaperUid = oldData.WallpaperUid;
                newData.CreatedTime = oldData.CreatedTime;
                newData.Save();
            }
            catch (Exception ex) {
                ArcLog.GetLogger<WallpaperControl>().Error(ex);
                throw;
            }

            return newData;
        }
        #endregion

        #region utils
        private readonly object _layoutChangeLock = new();
        public void ChangeWallpaperLayoutFolrderPath(string previousDir, string newDir) {
            lock (_layoutChangeLock) {
                var wpLayouts = _userSettings.WallpaperLayouts;
                for (int i = 0; i < wpLayouts.Count; ++i) {
                    var wpLayout = wpLayouts[i];
                    wpLayout.FolderPath = FileUtil.RelocatePath(wpLayout.FolderPath, previousDir, newDir);
                    _userSettings.WallpaperLayouts[i] = wpLayout;
                }

                _userSettings.Save<List<IWallpaperLayout>>();
            }
        }

        public FileProperty GetWpProperty(string filePath, FileType ftype) {
            return WallpaperUtil.GetWpProperty(filePath, ftype);
        }

        public Grpc_MonitorData GetRunMonitorByWallpaper(string wpUid) {
            // Saved layouts describe what to restore, not what is playing now.
            var player = _wallpapers.Find(x => x.Data.WallpaperUid == wpUid && !x.IsExited);
            return player?.Monitor is { } monitor ? DataAssist.MonitorDataToGrpc(monitor) : new Grpc_MonitorData();
        }
        #endregion

        #region private utils
        private readonly object _monitorSettingsChangedLock = new();
        private void MonitorSettingsChanged_Hwnd(object? sender, EventArgs e) {
            lock (_monitorSettingsChangedLock) {
                ArcLog.GetLogger<WallpaperControl>().Info("Monitor settings changed, _monitor(s):");
                _monitorManager.Monitors.ToList().ForEach(x => ArcLog.GetLogger<WallpaperControl>().Info(x.DeviceId + " " + x.Bounds));

                RefreshWallpaper();
            }
        }

        private void RefreshWallpaper() {
            try {
                //Wallpapers still running on disconnected screens.
                var allScreens = _monitorManager.Monitors.ToList();//ScreenHelper.GetScreen();
                var orphanWallpapers = _wallpapers.FindAll(
                    wallpaper => allScreens.Find(
                        monitor => wallpaper.Monitor.Equals(monitor)) == null);

                //Updating user selected _monitor to primary if disconnected.
                _userSettings.Settings.SelectedMonitor =
                    allScreens.Find(x => _userSettings.Settings.SelectedMonitor.Equals(x)) ??
                    _monitorManager.PrimaryMonitor;
                _userSettings.Save<ISettings>();

                switch (_userSettings.Settings.WallpaperArrangement) {
                    case WallpaperArrangement.Per:
                        //No screens running _data needs to be removed.
                        if (orphanWallpapers.Count != 0) {
                            orphanWallpapers.ForEach(x => {
                                ArcLog.GetLogger<WallpaperControl>().Info($"Disconnected Screen: {x.Monitor.DeviceId} {x.Monitor.Bounds}");
                                x.Close();
                            });

                            _wallpapers.RemoveAll(orphanWallpapers.Contains);
                        }
                        break;
                    case WallpaperArrangement.Duplicate:
                        if (orphanWallpapers.Count != 0) {
                            orphanWallpapers.ForEach(x => {
                                ArcLog.GetLogger<WallpaperControl>().Info($"Disconnected Screen: {x.Monitor.DeviceId} {x.Monitor.Bounds}");
                                x.Close();
                            });
                            _wallpapers.RemoveAll(orphanWallpapers.Contains);
                        }
                        break;
                    case WallpaperArrangement.Expand:
                        //Only update _data rect.
                        break;
                }
                //Desktop size change when _monitor is added/removed/fileProperty changed.
                UpdateWallpaperRect();
            }
            catch (Exception ex) {
                ArcLog.GetLogger<WallpaperControl>().Error(ex.ToString());
            }
            finally {
                //Notifying display/_data change.
                StopPlayModes(PlayModeStopScope.InvalidOnly);
                WallpaperChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private void UpdateWallpaperRect() {
            if (_monitorManager.IsMultiScreen() && _userSettings.Settings.WallpaperArrangement == WallpaperArrangement.Expand) {
                if (_wallpapers.Count != 0) {
                    //Wallpapers[0].Play();
                    var screenArea = _monitorManager.VirtualScreenBounds;
                    ArcLog.GetLogger<WallpaperControl>().Info($"Updating _data rect(Expand): ({screenArea.Width}, {screenArea.Height}).");
                    //For Play/Pause, setting the new metadata.
                    Wallpapers[0].Monitor = _monitorManager.PrimaryMonitor;
                    _nativeService.SetWindowPos(Wallpapers[0].RealPlayerWindowHandle, 1, 0, 0, screenArea.Width, screenArea.Height, (int)Native.SWP_NOACTIVATE);
                }
            }
            else {
                int i;
                foreach (var screen in _monitorManager.Monitors.ToList()) {
                    if ((i = _wallpapers.FindIndex(x => x.Monitor.Equals(screen))) != -1) {
                        //Wallpapers[i].Play();
                        ArcLog.GetLogger<WallpaperControl>().Info($"Updating _data rect(Screen): {Wallpapers[i].Monitor.Bounds} -> {screen.Bounds}.");
                        //For Play/Pause, setting the new metadata.
                        Wallpapers[i].Monitor = screen;

                        var screenArea = _monitorManager.VirtualScreenBounds;
                        if (!_nativeService.SetWindowPos(Wallpapers[i].RealPlayerWindowHandle,
                            1,
                            screen.Bounds.X - screenArea.Location.X,
                            screen.Bounds.Y - screenArea.Location.Y,
                            screen.Bounds.Width,
                            screen.Bounds.Height,
                            (int)Native.SWP_NOACTIVATE)) {
                            //LogUtil.LogWin32Error("Failed to update _data rect");
                        }
                    }
                }
            }
            DesktopUtil.RefreshDesktop();
        }

        private IWpPlayerData? GetRestoredPlayerData(IWallpaperLayout layout, IMonitor monitor) {
            var metadata = WallpaperUtil.GetWallpaperByFolder(layout.FolderPath, layout.MonitorContent, layout.RType);
            // Older shared-layout records could name Duplicate/Expand while their runtime remained under the primary display.
            if (!metadata.RuntimeData.IsAvailable() && layout.MonitorContent != monitor.Content)
                metadata = WallpaperUtil.GetWallpaperByFolder(layout.FolderPath, monitor.Content, layout.RType);
            if (!metadata.IsAvailable()) return null;

            string content = _userSettings.Settings.WallpaperArrangement == WallpaperArrangement.Per
                ? monitor.Content : _userSettings.Settings.WallpaperArrangement.ToString();
            var runtime = metadata.RuntimeData;
            if (runtime.MonitorContent != content) {
                string folder = Path.Combine(metadata.BasicData.FolderPath, content, runtime.RType.ToString());
                string path = Path.Combine(folder, Constants.Field.WpRuntimeDataFileName);
                if (File.Exists(path)) runtime = WpRuntimeData.Load(path);
                else {
                    runtime = runtime.Clone();
                    runtime.FolderPath = metadata.BasicData.FolderPath;
                    runtime.MonitorContent = content;
                    Directory.CreateDirectory(folder);
                    runtime.WpEffectFilePathUsing = CopyRuntimeEffect(runtime.WpEffectFilePathUsing, folder, Constants.Field.WpEffectFilePathUsing);
                    runtime.WpEffectFilePathTemporary = CopyRuntimeEffect(runtime.WpEffectFilePathTemporary, folder, Constants.Field.WpEffectFilePathTemporary);
                    runtime.Save();
                }
            }
            if (!runtime.IsAvailable()) return null;
            metadata.RuntimeData = runtime;
            return metadata.GetPlayerData();
        }

        private static string CopyRuntimeEffect(string source, string folder, string fileName) {
            if (string.IsNullOrEmpty(source)) return source;
            string target = Path.Combine(folder, fileName);
            if (!File.Exists(target)) File.Copy(source, target);
            return target;
        }

        private async Task<bool> RestoreAsync(ReadOnlyCollection<IWallpaperLayout> wallpaperLayouts) {
            //CloseAllWallpapers();
            bool success = true;
            for (int i = 0; i < wallpaperLayouts.Count; i++) {
                var layout = wallpaperLayouts[i];
                try {
                    var monitor = _monitorManager.Monitors.FirstOrDefault(x => x.DeviceId == layout.MonitorDeviceId);
                    if (monitor == null) {
                        ArcLog.GetLogger<WallpaperControl>().Info($"Screen missing, skipping restoration of {layout.FolderPath} | {layout.MonitorDeviceId}");
                    }
                    else {
                        var data = GetRestoredPlayerData(layout, monitor);
                        if (data == null) {
                            success = false;
                            ArcLog.GetLogger<WallpaperControl>().Error($"Skipping restoration of {layout.FolderPath}");
                            CloseWallpaper(monitor);
                            continue;
                        }
                        ArcLog.GetLogger<WallpaperControl>().Info($"Restoring data: {data.FolderPath}");
                        if (!(await SetWallpaperAsync(new WallpaperModeRequest.Normal(data), monitor)).IsFinished) success = false;
                    }
                }
                catch (Exception e) {
                    success = false;
                    ArcLog.GetLogger<WallpaperControl>().Error($"An error occurred on restoration of {layout.FolderPath} | {e.Message}");
                }
            }
            return success;
        }

        private async Task<bool> TryStartPlayerAsync(IWpPlayer instance, Func<bool> attach, CancellationToken token) {
            // 记录实例是否已经走到加入集合这一步
            bool registered = false;
            try {
                token.ThrowIfCancellationRequested();
                if (!await instance.ShowAsync(token)) return false;
                registered = TryRegisterPlayer(instance, attach, token);
                return registered;
            }
            finally {
                if (!registered) ReleasePlayer(instance, close: true);
            }
        }

        private void ReleasePlayer(IWpPlayer instance, bool close = false) {
            instance.Closing -= ClosingEvent;
            // A delayed callback must not remove a replacement with the same wallpaper or monitor.
            bool tracked = _wallpapers.RemoveAll(player => ReferenceEquals(player, instance)) > 0;
            if (!tracked && !close) return;

            int? pid = null;
            // 分开两次 try-catch，无法获取到 Process.Id 的异常不会影响 Close() 的执行
            try {
                // Close may dispose the Process object before registration cleanup runs.
                if (tracked) pid = instance.Proc.Id;
            }
            catch (Exception ex) { ArcLog.GetLogger<WallpaperControl>().Error(ex); }

            try {
                if (close) instance.Close();
            }
            catch (Exception ex) { ArcLog.GetLogger<WallpaperControl>().Error(ex); }
            finally {
                try {
                    if (pid.HasValue) _jobService.StopPlugin(pid.Value);
                }
                catch (Exception ex) { ArcLog.GetLogger<WallpaperControl>().Error(ex); }
            }
        }

        private void ClosingEvent(object? s, EventArgs e) {
            if (s is IWpPlayer instance && _wallpapers.Any(player => ReferenceEquals(player, instance))) {
                ReleasePlayer(instance);
                StopPlayModes(PlayModeStopScope.InvalidOnly);
            }
        }

        private void SetupDesktop_WallpaperChanged(object? sender, EventArgs e) {
            SaveWallpaperLayout();
        }

        private readonly object _layoutWriteLock = new();
        private void SaveWallpaperLayout() {
            lock (_layoutWriteLock) {
                _userSettings.WallpaperLayouts.Clear();
                foreach (var wallpaper in _wallpapers) {
                    if (wallpaper.Monitor == null) continue;

                    // 切换失败时旧播放器可能仍在运行，保存实际生效的布局
                    string monitorContent = wallpaper.Data.Arrangement switch {
                        WallpaperArrangement.Per => wallpaper.Monitor.Content,
                        WallpaperArrangement.Duplicate => "Duplicate",
                        WallpaperArrangement.Expand => "Expand",
                        _ => wallpaper.Monitor.Content
                    };

                    _userSettings.WallpaperLayouts.Add(new WallpaperLayout(
                        wallpaper.Data.FolderPath,
                        wallpaper.Monitor.DeviceId,
                        monitorContent,
                        wallpaper.Data.RType.ToString()
                    ));
                }

                try {
                    _userSettings.Save<List<IWallpaperLayout>>();
                }
                catch (Exception e) {
                    ArcLog.GetLogger<WallpaperControl>().Error(e.ToString());
                }
            }
        }

        private void UpdateWorkerW() {
            ArcLog.GetLogger<WallpaperControl>().Info("WorkerW initializing..");
            var retries = 5;
            while (true) {
                _workerW = _nativeService.CreateWorkerW();
                if (_workerW != IntPtr.Zero) {
                    break;
                }
                else {
                    retries--;
                    if (retries == 0)
                        break;

                    ArcLog.GetLogger<WallpaperControl>().Error($"Failed to create WorkerW, retrying ({retries})..");
                }
            }
            ArcLog.GetLogger<WallpaperControl>().Info($"WorkerW initialized {_workerW}");
            WallpaperReset?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Calculates the position of window w.r.T parent _workerW _handle & sets it as child window to it.
        /// </summary>
        /// <param name="handle">window _handle of process to add as wallpaper</param>
        /// <param name="targetMonitor">monitorstring of _monitor to sent wp to.</param>
        private bool TrySetWallpaperPerMonitor(nint handle, IMonitor targetMonitor) {
            var success = _nativeService.TrySetParentWorkerW(handle, _workerW);
            // Position the wp fullscreen to corresponding display.
            if (!_nativeService.SetWindowPos(handle, 1, targetMonitor.Bounds.X, targetMonitor.Bounds.Y, targetMonitor.Bounds.Width, targetMonitor.Bounds.Height, (int)Native.SWP_NOACTIVATE)) {
                ArcLog.GetLogger<WallpaperControl>().Error("Failed to set perscreen wallpaper(1)}");
            }

            var prct = new Native.RECT();
            _ = _nativeService.MapWindowPoints(handle, _workerW, ref prct, 2);
            if (!_nativeService.SetWindowPos(handle, 1, prct.Left, prct.Top, targetMonitor.Bounds.Width, targetMonitor.Bounds.Height, (int)Native.SWP_NOACTIVATE)) {
                ArcLog.GetLogger<WallpaperControl>().Error("Failed to set perscreen wallpaper(2)");
            }
            DesktopUtil.RefreshDesktop();

            return success;
        }

        /// <summary>
        /// Spans wp across All screens.
        /// </summary>
        private bool TrySetWallpaperSpanMonitor(nint handle) {
            //get spawned workerw rectangle data.
            _ = Native.GetWindowRect(_workerW, out Native.RECT prct);
            var success = _nativeService.TrySetParentWorkerW(handle, _workerW);

            //fill wp into the whole workerw area.
            ArcLog.GetLogger<WallpaperControl>().Info($"Wallpaper(Span): ({prct.Left}, {prct.Top}, {prct.Right - prct.Left}, {prct.Bottom - prct.Top}).");
            if (!_nativeService.SetWindowPos(handle, 1, 0, 0, prct.Right - prct.Left, prct.Bottom - prct.Top, (int)Native.SWP_NOACTIVATE)) {
                ArcLog.GetLogger<WallpaperControl>().Error("Failed to set span wallpaper");
            }
            DesktopUtil.RefreshDesktop();

            return success;
        }

        public static void ConvertPopupToChildWindow(IntPtr hwnd) {
            // Get the current window style
            long style = Native.GetWindowLong(hwnd, Native.GWL_STYLE);

            // Remove WS_POPUP and add WS_CHILD style
            style &= ~Native.WS_POPUP;
            style |= Native.WS_CHILD;

            // Apply the new window style
            Native.SetWindowLong(hwnd, Native.GWL_STYLE, style);

            // Set the new parent window
            // Native.SetParent(hwnd, newParentHwnd);
        }

        private async void WorkerWHook_EventReceived(object? sender, WinEventHookEventArgs e) {
            if (e.WindowHandle == _workerW && e.EventType == WindowEvent.EVENT_OBJECT_DESTROY) {
                ArcLog.GetLogger<WallpaperControl>().Error("WorkerW destroyed.");
                await ResetWallpaperAsync();
            }
        }
        #endregion

        #region dispose
        private bool _isDisposed;
        protected virtual void Dispose(bool disposing) {
            if (!_isDisposed) {
                _isDisposed = true;
                if (disposing) {
                    WallpaperChanged -= SetupDesktop_WallpaperChanged;
                    // 启动任务可能尚未返回，仍需释放加载锁；该锁未创建 WaitHandle，由 GC 回收即可
                    try {
                        CloseAllWallpapers();
                        DesktopUtil.RefreshDesktop();
                    }
                    catch (Exception e) {
                        ArcLog.GetLogger<WallpaperControl>().Error("Failed to shutdown core: " + e.ToString());
                    }
                }
            }
        }

        public void Dispose() {
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }
        #endregion

        private readonly WindowEventHook? _workerWHook;
        private readonly List<IWpPlayer> _wallpapers = [];
        private nint _workerW;
        private readonly SemaphoreSlim _semaphoreSlimWallpaperLoadingLock = new(1, 1);
        private readonly IUserSettingsService _userSettings;
        private readonly IWallpaperFactory _wallpaperFactory;
        private readonly IMonitorManager _monitorManager;
        private readonly INativeService _nativeService;
        private readonly IJobService _jobService;
        private readonly WpBasicDataBuilderRegistry _builderRegistry = new WpBasicDataBuilderRegistry()
            .Register(FileType.FImage, new ImageBasicDataBuilder())
            .Register(FileType.FGif, new ImageBasicDataBuilder())
            .Register(FileType.FVideo, new VideoBasicDataBuilder())
            .Register(FileType.FWebZip, new WebZipBasicDataBuilder());
    }
}
