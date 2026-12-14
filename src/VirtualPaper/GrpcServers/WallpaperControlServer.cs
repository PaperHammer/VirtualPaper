using System.Reflection;
using System.Threading.Channels;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.DataAssistor;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Grpc.Service.WallpaperControl;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services.Interfaces;
using static VirtualPaper.Common.Errors;

namespace VirtualPaper.GrpcServers {
    public class WallpaperControlServer(
        IWallpaperControl desktopWpControl,
        IMonitorManager monitorManager,
        IUserSettingsService userSetting,
        WallpaperLoopStore loopStore) : Grpc_WallpaperControlService.Grpc_WallpaperControlServiceBase {
        #region wallpaper actions
        public override async Task<Empty> CloseAllWallpapers(Empty request, ServerCallContext context) {
            _wpControl.CloseAllWallpapers();

            return await Task.FromResult(new Empty());
        }

        public override async Task<Empty> CloseWallpaperByMonitor(Grpc_CloseWallpaperByMonitorRequest request, ServerCallContext context) {
            var monitor = _monitorManager.Monitors.FirstOrDefault(x => x.DeviceId == request.MonitorId);
            if (monitor != null) {
                _wpControl.CloseWallpaper(monitor);
            }

            return await Task.FromResult(new Empty());
        }

        public override async Task<Grpc_WpMetaData> GetWallpaper(Grpc_GetWallpaperRequest request, ServerCallContext context) {
            Grpc_WpMetaData resp = new();
            IWpMetadata data = _wpControl.GetWallpaperByFolderPath(request.FolderPath, request.MonitorContent, request.RType);
            resp.WpBasicData = DataAssist.BasicDataToGrpcData(data.BasicData);
            resp.WpRuntimeData = DataAssist.RuntimeDataToGrpcData(data.RuntimeData);

            return await Task.FromResult(resp);
        }

        public override async Task<Grpc_GetPlayerStartArgsResponse> GetPlayerStartArgs(Grpc_GetPlayerStartArgsRequest request, ServerCallContext context) {
            var playingData = DataAssist.GrpcToPlayerData(request.WpPlayerData);
            var data = _wpControl.GetPlayerStartArgs(
                playingData,
                string.IsNullOrWhiteSpace(request.WpBasicDataFilePath)
                    ? null
                    : request.WpBasicDataFilePath,
                context.CancellationToken);
            Grpc_GetPlayerStartArgsResponse response = new() {
                Data = data,
            };

            return await Task.FromResult(response);
        }
        
        public override async Task<Grpc_GetPlayerStartArgsInRunningResponse> GetPlayerStartArgsInRunning(Grpc_GetPlayerStartArgsInRunningRequest request, ServerCallContext context) {
            var data = _wpControl.GetPlayerStartArgsInRunning(request.MonitorId);
            Grpc_GetPlayerStartArgsInRunningResponse response = new() {
                Data = data,
            };

            return await Task.FromResult(response);
        }

        public override async Task<Grpc_RestartWallpaperResponse> RestartAllWallpapers(Empty request, ServerCallContext context) {
            Grpc_RestartWallpaperResponse response = await _wpControl.RestoreWallpaperAsync();

            return response;
        }

        public override async Task<Grpc_SetWallpaperResponse> SetWallpaper(Grpc_SetWallpaperRequest request, ServerCallContext context) {
            WpPlayerData wpPlayerData = DataAssist.GrpcToPlayerData(request.WpPlayerData);
            var monitor = _monitorManager.Monitors.FirstOrDefault(x => x.DeviceId == request.MonitorId);

            return await _wpControl.SetWallpaperAsync(
                new WallpaperModeRequest.Normal(wpPlayerData, request.IsFromPreview),
                monitor ?? _monitorManager.PrimaryMonitor,
                token: context.CancellationToken);
        }
        #endregion

        #region data
        public override Task<Grpc_SetWallpaperResponse> StartWallpaperLoop(Grpc_StartWallpaperLoopRequest request, ServerCallContext context) {
            int interval = request.IntervalSeconds == 0 ? WallpaperLoopState.DefaultIntervalSeconds : request.IntervalSeconds;
            if (string.IsNullOrWhiteSpace(request.GroupId) || interval is < 1 or > WallpaperLoopState.MaximumIntervalSeconds)
                throw new RpcException(new Status(StatusCode.InvalidArgument, "A group and a valid switching interval are required."));
            return _wpControl.SetWallpaperAsync(new WallpaperModeRequest.Loop(request.GroupId, interval, request.Random),
                GetLoopMonitor(request.MonitorId), context.CancellationToken);
        }

        public override async Task<Grpc_SetWallpaperResponse> NextWallpaperLoop(Grpc_WallpaperLoopTarget request, ServerCallContext context) =>
            new() { IsFinished = GetLoopMode(request.MonitorId) is { } loop && await loop.NextAsync(context.CancellationToken) };

        public override async Task<Grpc_SetWallpaperResponse> PreviousWallpaperLoop(Grpc_WallpaperLoopTarget request, ServerCallContext context) =>
            new() { IsFinished = GetLoopMode(request.MonitorId) is { } loop && await loop.PreviousAsync(context.CancellationToken) };

        public override async Task<Grpc_SetWallpaperResponse> SetWallpaperLoopRandom(Grpc_WallpaperLoopRandomRequest request, ServerCallContext context) =>
            new() { IsFinished = GetLoopMode(request.MonitorId) is { } loop && await loop.SetRandomAsync(request.Enabled, context.CancellationToken) };

        public override Task<Grpc_SetWallpaperResponse> SetWallpaperLoopPaused(Grpc_WallpaperLoopPauseRequest request, ServerCallContext context) {
            context.CancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new Grpc_SetWallpaperResponse { IsFinished = GetLoopMode(request.MonitorId)?.SetPaused(request.Paused) == true });
        }

        public override async Task<Grpc_SetWallpaperResponse> StopWallpaperLoop(Grpc_WallpaperLoopTarget request, ServerCallContext context) =>
            new() { IsFinished = GetLoopMode(request.MonitorId) is { } loop && await loop.StopLoopAsync(context.CancellationToken) };

        public override Task<Grpc_WallpaperLoopState> GetWallpaperLoopState(Grpc_WallpaperLoopTarget request, ServerCallContext context) =>
            Task.FromResult(DataAssist.LoopStateToGrpc(GetLoopMode(request.MonitorId)?.State ?? new()));

        public override async Task<Empty> RefreshWallpaperLoopGroups(Empty request, ServerCallContext context) {
            await loopStore.RefreshAsync(context.CancellationToken);
            return new();
        }

        private IWallpaperLoopMode? GetLoopMode(string monitorId) => _wpControl.GetPlayMode<IWallpaperLoopMode>(GetLoopMonitor(monitorId));

        private IMonitor GetLoopMonitor(string id) => _monitorManager.Monitors.FirstOrDefault(item => item.DeviceId == id)
            ?? throw new RpcException(new Status(StatusCode.NotFound, "The target display is unavailable."));

        public override async Task SubscribePlayModeChanged(Empty request, IServerStreamWriter<Empty> responseStream, ServerCallContext context) {
            // 分组同步失败不终止状态订阅，后续保存通知仍可修复分组数据
            try { await loopStore.RefreshAsync(context.CancellationToken); }
            catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested) { return; }
            catch (Exception ex) { ArcLog.GetLogger<WallpaperControlServer>().Warn($"Could not synchronize wallpaper groups for the UI connection: {ex.Message}"); }
            var changes = System.Threading.Channels.Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
            void Changed(object? sender, EventArgs args) => changes.Writer.TryWrite(true);
            _wpControl.PlayModeChanged += Changed;
            try {
                changes.Writer.TryWrite(true);
                await foreach (var _ in changes.Reader.ReadAllAsync(context.CancellationToken))
                    await responseStream.WriteAsync(new Empty());
            }
            catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested) { }
            finally { _wpControl.PlayModeChanged -= Changed; changes.Writer.TryComplete(); }
        }

        public override async Task<Grpc_WpBasicData> CreateMetadataBasic(Grpc_CreateMetadataBasicRequest request, ServerCallContext context) {
            var data = _wpControl.CreateBasicData(request.FilePath, (FileType)request.FType, token: context.CancellationToken);

            Grpc_WpBasicData grpc_data = DataAssist.BasicDataToGrpcData(data);

            return await Task.FromResult(grpc_data);
        }

        public override async Task<Grpc_WpBasicData> CreateMetadataBasicInMem(Grpc_CreateMetadataBasicRequest request, ServerCallContext context) {
            var data = _wpControl.CreateBasicDataInMem(request.FilePath, (FileType)request.FType, token: context.CancellationToken);

            Grpc_WpBasicData grpc_data = DataAssist.BasicDataToGrpcData(data);

            return await Task.FromResult(grpc_data);
        }
        #endregion

        #region utils
        public override Task<Empty> ChangeWallpaperLayoutFolrderPath(Grpc_ChangePathRequest request, ServerCallContext context) {
            _wpControl.ChangeWallpaperLayoutFolrderPath(request.PreviousDir, request.NewDir);

            return Task.FromResult(new Empty());
        }

        public override Task<Grpc_MonitorData> GetRunMonitorByWallpaper(Grpc_GetMonitorRequest request, ServerCallContext context) {
            Grpc_MonitorData grpc_data = _wpControl.GetRunMonitorByWallpaper(request.WpUid);

            return Task.FromResult(grpc_data);
        }

        public override Task<Empty> SendMessageWallpaper(Grpc_WallpaperMessageRequest request, ServerCallContext context) {
            _wpControl.SendMessageWallpaper(request.MonitorId, request.Msg);

            return Task.FromResult(new Empty());
        }

        public override async Task<Empty> TakeScreenshot(Grpc_WallpaperScreenshotRequest request, ServerCallContext context) {
            var players = _wpControl.Wallpapers;
            switch (_userSetting.Settings.WallpaperArrangement) {
                case WallpaperArrangement.Per: {
                        var wallpaper = players.FirstOrDefault(x => request.MonitorId == x.Monitor?.DeviceId);
                        if (wallpaper is not null) {
                            await wallpaper.ScreenCapture(request.SavePath);
                        }
                    }
                    break;
                case WallpaperArrangement.Expand:
                case WallpaperArrangement.Duplicate:
                    if (players.Count > 0) {
                        await players[0].ScreenCapture(request.SavePath);
                    }
                    break;
            }

            return await Task.FromResult(new Empty());
        }

        public override async Task<Grpc_WpBasicData> UpdateBasicData(Grpc_UpdateBasicDataRequest request, ServerCallContext context) {
            var data = await _wpControl.UpdateBasicDataAsync(
                request.FolderPath,
                request.FolderName,
                request.FilePath,
                (FileType)request.FType,
                context.CancellationToken);
            Grpc_WpBasicData grpc_data = DataAssist.BasicDataToGrpcData(data);

            return await Task.FromResult(grpc_data);
        }
        #endregion

        #region private utils
        public override Task<Grpc_GetCoreStatsResponse> GetCoreStats(Empty _, ServerCallContext context) {
            return Task.FromResult(new Grpc_GetCoreStatsResponse() {
                BaseDirectory = AppDomain.CurrentDomain.BaseDirectory,
                AssemblyVersion = Assembly.GetExecutingAssembly().GetName().Version.ToString(),
            });
        }

        public override async Task SubscribeWallpaperChanged(Empty _, IServerStreamWriter<Empty> responseStream, ServerCallContext context) {
            try {
                while (!context.CancellationToken.IsCancellationRequested) {
                    var tcs = new TaskCompletionSource<bool>();
                    _wpControl.WallpaperChanged += WallpaperChanged;
                    void WallpaperChanged(object? s, EventArgs e) {
                        _wpControl.WallpaperChanged -= WallpaperChanged;
                        tcs.TrySetResult(true);
                    }
                    using var item = context.CancellationToken.Register(() => { tcs.TrySetResult(false); });
                    await tcs.Task;

                    if (context.CancellationToken.IsCancellationRequested) {
                        _wpControl.WallpaperChanged -= WallpaperChanged;
                        break;
                    }

                    await responseStream.WriteAsync(new Empty());
                }
            }
            catch (Exception e) {
                App.Log.Error(e);
            }
        }

        public override async Task SubscribeWallpaperError(Empty _, IServerStreamWriter<Grpc_WallpaperErrorResponse> responseStream, ServerCallContext context) {
            try {
                while (!context.CancellationToken.IsCancellationRequested) {
                    var resp = new Grpc_WallpaperErrorResponse();
                    var tcs = new TaskCompletionSource<bool>();
                    _wpControl.WallpaperError += WallpaperError;
                    void WallpaperError(object? s, Exception e) {
                        _wpControl.WallpaperError -= WallpaperError;

                        resp.ErrorMsg = e.Message ?? string.Empty;
                        resp.Error = e switch {
                            WorkerWException _ => Grpc_ErrorType.Workerw,
                            WallpaperNotAllowedException _ => Grpc_ErrorType.WallpaperNotAllowed,
                            WallpaperNotFoundException _ => Grpc_ErrorType.WallpaperNotFound,
                            WallpaperPluginException _ => Grpc_ErrorType.WallpaperPluginFail,
                            WallpaperPluginNotFoundException _ => Grpc_ErrorType.WallpaperPluginNotFound,
                            WallpaperPluginMediaCodecException _ => Grpc_ErrorType.WallpaperPluginMediaCodecMissing,
                            ScreenNotFoundException _ => Grpc_ErrorType.ScreenNotFound,
                            _ => Grpc_ErrorType.General,
                        };
                        tcs.TrySetResult(true);
                    }
                    using var item = context.CancellationToken.Register(() => { tcs.TrySetResult(false); });
                    await tcs.Task;

                    if (context.CancellationToken.IsCancellationRequested) {
                        _wpControl.WallpaperError -= WallpaperError;
                        break;
                    }

                    await responseStream.WriteAsync(resp);
                }
            }
            catch (Exception e) {
                App.Log.Error(e);
            }
        }
        #endregion

        private readonly IWallpaperControl _wpControl = desktopWpControl;
        private readonly IMonitorManager _monitorManager = monitorManager;
        private readonly IUserSettingsService _userSetting = userSetting;
    }
}
