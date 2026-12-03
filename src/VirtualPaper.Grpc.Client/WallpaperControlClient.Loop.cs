using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using VirtualPaper.Common.Logging;
using VirtualPaper.DataAssistor;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Grpc.Client;

public partial class WallpaperControlClient {
    public async Task RefreshWallpaperLoopGroupsAsync(CancellationToken token) =>
        await _client.RefreshWallpaperLoopGroupsAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: token);

    public Task<Grpc_SetWallpaperResponse> StartWallpaperLoopAsync(IMonitor monitor, string groupId, int intervalSeconds, CancellationToken token) =>
        StartWallpaperLoopAsync(monitor, groupId, intervalSeconds, false, token);

    public async Task<Grpc_SetWallpaperResponse> StartWallpaperLoopAsync(IMonitor monitor, string groupId, int intervalSeconds, bool random, CancellationToken token) =>
        await _client.StartWallpaperLoopAsync(new Grpc_StartWallpaperLoopRequest {
            MonitorId = monitor.DeviceId, GroupId = groupId, IntervalSeconds = intervalSeconds, Random = random
        }, cancellationToken: token);

    public async Task<Grpc_SetWallpaperResponse> NextWallpaperLoopAsync(IMonitor monitor, CancellationToken token) =>
        await _client.NextWallpaperLoopAsync(new Grpc_WallpaperLoopTarget { MonitorId = monitor.DeviceId }, cancellationToken: token);

    public async Task<Grpc_SetWallpaperResponse> PreviousWallpaperLoopAsync(IMonitor monitor, CancellationToken token) =>
        await _client.PreviousWallpaperLoopAsync(new Grpc_WallpaperLoopTarget { MonitorId = monitor.DeviceId }, cancellationToken: token);

    public async Task<Grpc_SetWallpaperResponse> SetWallpaperLoopRandomAsync(IMonitor monitor, bool enabled, CancellationToken token) =>
        await _client.SetWallpaperLoopRandomAsync(new Grpc_WallpaperLoopRandomRequest { MonitorId = monitor.DeviceId, Enabled = enabled }, cancellationToken: token);

    public async Task<Grpc_SetWallpaperResponse> SetWallpaperLoopPausedAsync(IMonitor monitor, bool paused, CancellationToken token) =>
        await _client.SetWallpaperLoopPausedAsync(new Grpc_WallpaperLoopPauseRequest { MonitorId = monitor.DeviceId, Paused = paused }, cancellationToken: token);

    public async Task<Grpc_SetWallpaperResponse> StopWallpaperLoopAsync(IMonitor monitor, CancellationToken token) =>
        await _client.StopWallpaperLoopAsync(new Grpc_WallpaperLoopTarget { MonitorId = monitor.DeviceId }, cancellationToken: token);

    public async Task<WallpaperLoopState> GetWallpaperLoopStateAsync(IMonitor monitor, CancellationToken token) =>
        DataAssist.GrpcToLoopState(await _client.GetWallpaperLoopStateAsync(new Grpc_WallpaperLoopTarget { MonitorId = monitor.DeviceId }, cancellationToken: token));

    private async Task SubscribePlayModeChangedStream(CancellationToken token) {
        try {
            token.ThrowIfCancellationRequested();
            using var call = _client.SubscribePlayModeChanged(new Empty());
            while (await call.ResponseStream.ReadNextAsync(token)) PlayModeChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (RpcException ex) when (token.IsCancellationRequested || ex.StatusCode == StatusCode.Unimplemented) { }
        catch (Exception ex) { ArcLog.GetLogger<WallpaperControlClient>().Error(ex); }
    }
}
