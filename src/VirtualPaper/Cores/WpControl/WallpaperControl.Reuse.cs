using VirtualPaper.Common;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Utils;

namespace VirtualPaper.Cores.WpControl;

public partial class WallpaperControl {
    private async Task<bool> ApplyDuplicateWallpaperAsync(IWpPlayerData data, IMonitor monitor, CancellationToken token) {
        var targets = _monitorManager.Monitors.ToArray();
        var retained = new Dictionary<string, IWpPlayer>(StringComparer.Ordinal);
        // 每个已连接的显示器最多保留一个兼容的复制播放器，其余实例统一关闭
        foreach (var player in _wallpapers.ToArray()) {
            if (player.Data.Arrangement == WallpaperArrangement.Duplicate && player.Monitor is { } display
                && targets.Any(target => target.DeviceId == display.DeviceId) && player.CanUpdate(data)
                && retained.TryAdd(display.DeviceId, player)) continue;
            ReleasePlayer(player, close: true);
        }

        data.Arrangement = WallpaperArrangement.Duplicate;
        // 只有缺失的目标需要创建播放器，保留的实例直接更新内容
        var missing = targets.Where(target => !retained.ContainsKey(target.DeviceId)).ToArray();
        var starts = new List<PlayerStart>();
        bool prepared = PreparePlayerStarts(starts, data, monitor, WallpaperArrangement.Duplicate, token, missing);
        // 先发起缺失屏幕的启动，再并行更新已有实例，二者都等待内容就绪
        var startTask = StartWallpaperPlayersAsync(starts);
        var updates = await Task.WhenAll(retained.Select(async pair => {
            try {
                bool loaded = await pair.Value.UpdateAsync(data, token);
                return (MonitorId: pair.Key, Player: pair.Value, Loaded: loaded, Error: (Exception?)null);
            }
            // 单屏异常只记录到本屏结果，不打断其他屏幕的更新
            catch (Exception ex) { return (MonitorId: pair.Key, Player: pair.Value, Loaded: false, Error: (Exception?)ex); }
        }));
        bool allUpdated = true;
        foreach (var (monitorId, player, loaded, error) in updates) {
            // 等待期间实例可能已退出或被移出主控，必须按引用确认，不能只比较壁纸内容
            // 加载失败或主动取消时仍可复用存活实例，通信等其他异常则回收
            bool canKeepPlayer = !player.IsExited && _wallpapers.Any(current => ReferenceEquals(current, player))
                && (error == null || error is OperationCanceledException && token.IsCancellationRequested);
            if (!loaded || !canKeepPlayer) allUpdated = false;
            if (!canKeepPlayer) {
                ReleasePlayer(player, close: true);
                if (error != null) ReportPlayerStartupError(error);
            }
            int index = _monitorManager.Monitors.FindIndex(target => target.DeviceId == monitorId);
            if (index >= 0) _monitorManager.UpdateTargetMonitorThu(index, canKeepPlayer ? player.Data.ThumbnailPath : string.Empty);
        }
        // 即使更新失败，也要等新实例启动收尾，避免 && 短路使后台任务无人等待
        bool allStarted = await startTask;
        return prepared && allUpdated && allStarted;
    }
}
