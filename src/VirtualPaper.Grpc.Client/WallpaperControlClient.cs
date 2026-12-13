using System.Text.Json;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using GrpcDotNetNamedPipes;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.DataAssistor;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Grpc.Service.WallpaperControl;
using VirtualPaper.Models.Cores.Interfaces;
using static VirtualPaper.Common.Errors;

namespace VirtualPaper.Grpc.Client {
    public partial class WallpaperControlClient : IWallpaperControlClient {
        public event EventHandler? WallpaperChanged;
        public event EventHandler<Exception>? WallpaperError;
        public event EventHandler? PlayModeChanged;

        public Version AssemblyVersion { get; private set; }
        public string BaseDirectory { get; private set; } = string.Empty;

        public WallpaperControlClient() : this(new NamedPipeChannel(".", Constants.CoreField.GrpcPipeServerName)) { }

        public WallpaperControlClient(NamedPipeChannel channel) {
            _channel = channel;
            _client = new Grpc_WallpaperControlService.Grpc_WallpaperControlServiceClient(_channel);

            Task.Run(async () => {
                var status = await GetCoreStats().ConfigureAwait(false);
                BaseDirectory = status.BaseDirectory;
                AssemblyVersion = new Version(status.AssemblyVersion);
            }).Wait();

            _ctsWallpaperChanged = new CancellationTokenSource();
            var wallpaperChangedToken = _ctsWallpaperChanged.Token;
            _wallpaperChangedTask = Task.Run(() => SubscribeWallpaperChangedStream(wallpaperChangedToken));

            _ctsWallpaperError = new CancellationTokenSource();
            var wallpaperErrorToken = _ctsWallpaperError.Token;
            _wallpaperErrorTask = Task.Run(() => SubscribeWallpaperErrorStream(wallpaperErrorToken));

            _ctsPlayModeChanged = new();
            var playModeChangedToken = _ctsPlayModeChanged.Token;
            _playModeChangedTask = Task.Run(() => SubscribePlayModeChangedStream(playModeChangedToken));
        }

        #region wallpaper actions
        public async Task CloseAllWallpapersAsync() {
            await _client.CloseAllWallpapersAsync(new Empty());
        }

        public async Task CloseWallpaperAsync(IMonitor monitor) {
            await _client.CloseWallpaperByMonitorAsync(new Grpc_CloseWallpaperByMonitorRequest() {
                MonitorId = monitor.DeviceId,
            });
        }

        public async Task CloseAllPreviewAsync() {
            await _client.CloseAllPreviewAsync(new Empty());
        }

        public async Task<Grpc_WpMetaData> GetWallpaperAsync(string folderPath, string monitorContent, string rtype) {
            Grpc_WpMetaData grpc_data = await _client.GetWallpaperAsync(
                new Grpc_GetWallpaperRequest() {
                    FolderPath = folderPath,
                    MonitorContent = monitorContent,
                    RType = rtype
                });

            return grpc_data;
        }

        public async Task<string> GetPlayerStartArgsAsync(
            IWpBasicData data,
            RuntimeType rtype,
            string? depthFilePath,
            CancellationToken token,
            string? wpBasicDataFilePath = null) {
            Grpc_WpPlayerData wpPlayerdata = DataAssist.MetadataToGrpcPlayingData(data, rtype);
            wpPlayerdata.DepthFilePath = depthFilePath ?? string.Empty;

            var response = await _client.GetPlayerStartArgsAsync(
                new Grpc_GetPlayerStartArgsRequest() {
                    WpPlayerData = wpPlayerdata,
                    WpBasicDataFilePath = wpBasicDataFilePath ?? string.Empty,
                },
                cancellationToken: token);

            return response.Data;
        }
        
        public async Task<string> GetPlayerStartArgsByMonitorIdAsync(string monitorId, CancellationToken token) {
            var response = await _client.GetPlayerStartArgsInRunningAsync(
                new Grpc_GetPlayerStartArgsInRunningRequest() {
                    MonitorId = monitorId
                },
                cancellationToken: token);

            return response.Data;
        }

        public async Task<Grpc_RestartWallpaperResponse> RestartAllWallpapersAsync() {
            Grpc_RestartWallpaperResponse response = await _client.RestartAllWallpapersAsync(new Empty());

            return response;
        }

        public async Task<Grpc_SetWallpaperResponse> SetWallpaperAsync(
            IMonitor monitor, IWpBasicData data, RuntimeType rtype, bool isFromPreview, string? depthFilePath, string? wpEffectFilePathUsing, string? wpEffectFilePathTemplate, string? wpEffectFilePathTemporary, CancellationToken token) {
            Grpc_WpPlayerData wpPlayerdata = DataAssist.MetadataToGrpcPlayingData(data, rtype);
            wpPlayerdata.DepthFilePath = depthFilePath ?? string.Empty;
            wpPlayerdata.WpEffectFilePathUsing = wpEffectFilePathUsing ?? string.Empty;
            wpPlayerdata.WpEffectFilePathTemplate = wpEffectFilePathTemplate ?? string.Empty;
            wpPlayerdata.WpEffectFilePathTemporary = wpEffectFilePathTemporary ?? string.Empty;

            var request = new Grpc_SetWallpaperRequest {
                WpPlayerData = wpPlayerdata,
                MonitorId = monitor.DeviceId,
                IsFromPreview = isFromPreview,
            };

            Grpc_SetWallpaperResponse response = await _client.SetWallpaperAsync(request, cancellationToken: token);

            return response;
        }
        #endregion

        #region data
        public async Task<Grpc_WpBasicData?> CreateBasicDataAsync(
            string filePath,
            FileType ftype,
            CancellationToken token,
            bool isTemp = false) {
            Grpc_WpBasicData grpc_data = await _client.CreateMetadataBasicAsync(
                new Grpc_CreateMetadataBasicRequest() {
                    FilePath = filePath,
                    FType = (Grpc_FileType)ftype,
                },
                cancellationToken: token);

            return grpc_data;
        }

        public IWpMetadata GetWpMetadataByMonitorThu(string thumbnailPath) {
            return _wallpapers.Find(x => x.BasicData.ThumbnailPath == thumbnailPath)!;
        }

        public async Task<Grpc_WpBasicData> CreateBasicDataInMemAsync(
            string filePath,
            FileType ftype,
            CancellationToken token) {
            Grpc_WpBasicData grpc_data = await _client.CreateMetadataBasicInMemAsync(
                new Grpc_CreateMetadataBasicRequest() {
                    FilePath = filePath,
                    FType = (Grpc_FileType)ftype
                },
                cancellationToken: token);

            return grpc_data;
        }
        #endregion

        #region utils
        public async Task ChangeWallpaperLayoutFolderPathAsync(string previousDir, string newDir) {
            Grpc_ChangePathRequest request = new() {
                PreviousDir = previousDir,
                NewDir = newDir,
            };

            await _client.ChangeWallpaperLayoutFolrderPathAsync(request);
        }

        public async Task<Grpc_MonitorData?> GetRunMonitorByWallpaperAsync(string wpUid) {
            Grpc_GetMonitorRequest request = new() {
                WpUid = wpUid,
            };
            Grpc_MonitorData? monitor_data = await _client.GetRunMonitorByWallpaperAsync(request);

            return string.IsNullOrEmpty(monitor_data?.DeviceId) ? null : monitor_data;
        }

        public async Task SendMessageWallpaperAsync(string deviceId, IpcMessage msg) {
            await _client.SendMessageWallpaperAsync(new Grpc_WallpaperMessageRequest() {
                MonitorId = deviceId,
                Msg = JsonSerializer.Serialize(msg, IpcMessageContext.Default.IpcMessage),
            });
        }

        public async Task TakeScreenshotAsync(string monitorId, string savePath) {
            await _client.TakeScreenshotAsync(new Grpc_WallpaperScreenshotRequest() {
                MonitorId = monitorId,
                SavePath = savePath,
            });
        }

        public async Task<Grpc_WpBasicData?> UpdateBasicDataAsync(string folderPath, string folderName, string filePath, FileType ftype) {
            Grpc_WpBasicData? grpc_basicData = await _client.UpdateBasicDataAsync(
                new Grpc_UpdateBasicDataRequest() {
                    FolderPath = folderPath,
                    FilePath = filePath,
                    FolderName = folderName,
                    FType = (Grpc_FileType)ftype,
                });
            if (grpc_basicData == null) return null;

            return grpc_basicData;
        }
        #endregion

        #region private utils
        private async Task SubscribeWallpaperChangedStream(CancellationToken token) {
            try {
                token.ThrowIfCancellationRequested();
                using var call = _client.SubscribeWallpaperChanged(new Empty());
                while (await call.ResponseStream.ReadNextAsync(token)) {
                    await _wallpaperChangedLock.WaitAsync(token);
                    try {
                        _ = call.ResponseStream.Current;

                        _wallpapers.Clear();
                        WallpaperChanged?.Invoke(this, EventArgs.Empty);
                    }
                    finally {
                        _wallpaperChangedLock.Release();
                    }
                }
            }
            catch (Exception ex) when
                        (ex is OperationCanceledException ||
                        (ex is RpcException rpc && rpc.StatusCode == StatusCode.Cancelled)) {
                return;
            }
            catch (Exception e) {
                ArcLog.GetLogger<WallpaperControlClient>().Error(e);
            }
        }

        private async Task SubscribeWallpaperErrorStream(CancellationToken token) {
            try {
                token.ThrowIfCancellationRequested();
                using var call = _client.SubscribeWallpaperError(new Empty());
                while (await call.ResponseStream.ReadNextAsync(token)) {
                    var response = call.ResponseStream.Current;

                    var exp = response.Error switch {
                        Grpc_ErrorType.Workerw => new WorkerWException(response.ErrorMsg),
                        Grpc_ErrorType.WallpaperNotFound => new WallpaperNotFoundException(response.ErrorMsg),
                        Grpc_ErrorType.WallpaperNotAllowed => new WallpaperNotAllowedException(response.ErrorMsg),
                        Grpc_ErrorType.WallpaperPluginNotFound => new WallpaperPluginNotFoundException(response.ErrorMsg),
                        Grpc_ErrorType.WallpaperPluginFail => new WallpaperPluginException(response.ErrorMsg),
                        Grpc_ErrorType.WallpaperPluginMediaCodecMissing => new WallpaperPluginMediaCodecException(response.ErrorMsg),
                        Grpc_ErrorType.ScreenNotFound => new ScreenNotFoundException(response.ErrorMsg),
                        _ => new Exception("Unhandled Error"),
                    };
                    WallpaperError?.Invoke(this, exp);
                }
            }
            catch (Exception ex) when
                        (ex is OperationCanceledException ||
                        (ex is RpcException rpc && rpc.StatusCode == StatusCode.Cancelled)) {
                return;
            }
            catch (Exception ex) {
                ArcLog.GetLogger<WallpaperControlClient>().Error(ex);
            }
        }

        private async Task<Grpc_GetCoreStatsResponse> GetCoreStats() {
            Grpc_GetCoreStatsResponse response = await _client.GetCoreStatsAsync(new Empty());

            return response;
        }
        #endregion

        #region dispose
        private bool _disposed;
        protected virtual void Dispose(bool disposing) {
            if (_disposed) return;

            if (disposing) {
                WallpaperChanged = null;
                WallpaperError = null;
                PlayModeChanged = null;

                try {
                    _ctsWallpaperChanged?.Cancel();
                    _ctsWallpaperError?.Cancel();
                    _ctsPlayModeChanged.Cancel();
                }
                catch (AggregateException ex) { ArcLog.GetLogger<WallpaperControlClient>().Error("Task cancelled during Dispose", ex); }
                catch (OperationCanceledException) { }

                _ = _playModeChangedTask.ContinueWith(task => ArcLog.GetLogger<WallpaperControlClient>().Error(task.Exception),
                    TaskContinuationOptions.OnlyOnFaulted);
                _ = _wallpaperErrorTask.ContinueWith(t => ArcLog.GetLogger<WallpaperControlClient>().Error(t.Exception),
                    TaskContinuationOptions.OnlyOnFaulted);
                // 订阅任务的 finally 仍可能归还信号量，等待退出后再释放
                _ = _wallpaperChangedTask.ContinueWith(t => {
                    if (t.Exception != null)
                        ArcLog.GetLogger<WallpaperControlClient>().Error(t.Exception);
                    _wallpaperChangedLock.Dispose();
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

                _ctsWallpaperChanged?.Dispose();
                _ctsWallpaperError?.Dispose();
                _ctsPlayModeChanged.Dispose();
            }

            _disposed = true;
        }

        public void Dispose() {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        #endregion

        private readonly List<IWpMetadata> _wallpapers = [];
        private readonly NamedPipeChannel _channel;
        private readonly Grpc_WallpaperControlService.Grpc_WallpaperControlServiceClient _client;
        private readonly SemaphoreSlim _wallpaperChangedLock = new(1, 1);
        private readonly CancellationTokenSource _ctsWallpaperChanged, _ctsWallpaperError;
        private readonly Task _wallpaperChangedTask, _wallpaperErrorTask;
        private readonly CancellationTokenSource _ctsPlayModeChanged;
        private readonly Task _playModeChangedTask;
    }
}
