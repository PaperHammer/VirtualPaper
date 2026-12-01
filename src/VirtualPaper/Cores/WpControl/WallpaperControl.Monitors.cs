using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Common.Utils.Shell;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Cores.WpControl;

public partial class WallpaperControl {
    private void MonitorSettingsChanged_Hwnd(object? sender, EventArgs e) => _ = UpdateMonitorWallpapersAsync();

    // 显示器变化统一入口：准备恢复输入 → 清理断开目标 → 按布局更新或恢复 → 保存并通知
    private async Task UpdateMonitorWallpapersAsync() {
        bool updating = false;
        try {
            LayoutRestoreRequest request;
            IWallpaperLayout[] layouts;
            HashSet<string> addedMonitorIds;
            lock (_monitorSettingsChangedLock) {
                if (_isDisposed) return;
                var monitors = _monitorManager.Monitors.ToArray();
                request = CollectMonitorUpdateData(monitors, out layouts, out addedMonitorIds);
                updating = true;
                RefreshMonitorTargets(monitors, request.Arrangement);
            }

            // 文件读取和进程启动在显示器锁外执行，旧请求不能覆盖新的连接或布局状态
            if (!IsLayoutRestoreRequestValid(request)) return;
            switch (request.Arrangement) {
                case WallpaperArrangement.Per:
                    await UpdateIndependentMonitorWallpapersAsync(layouts, addedMonitorIds, request);
                    break;
                case WallpaperArrangement.Duplicate:
                    await UpdateDuplicateMonitorWallpapersAsync(layouts, addedMonitorIds, request);
                    break;
                case WallpaperArrangement.Expand:
                    await UpdateExpandedMonitorWallpaperAsync(layouts, addedMonitorIds, request);
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ArcLog.GetLogger<WallpaperControl>().Error(ex); }
        finally {
            if (updating) {
                // 采集阶段增加的恢复计数在成功、失败或取消时都归还，中间布局不会提前写入
                lock (_layoutWriteLock) _layoutRestoreDepth--;
                SaveWallpaperLayout();
                if (!_isDisposed) {
                    DesktopUtil.RefreshDesktop();
                    WallpaperChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
    }

    // 调用方持有显示器锁；固定本轮版本、布局和新增屏幕的恢复记录，暂缓中间布局写入
    private LayoutRestoreRequest CollectMonitorUpdateData(IMonitor[] monitors, out IWallpaperLayout[] layouts, out HashSet<string> addedMonitorIds) {
        // 当前连接的
        var connected = monitors.Select(monitor => monitor.DeviceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 和上一次连接的差集，新增的显示器需要恢复布局
        addedMonitorIds = connected.Except(_connectedMonitorIds, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
        LayoutRestoreRequest request;
        lock (_layoutWriteLock) {
            // 只在连接集合变化时使旧恢复任务过期，分辨率变化和重复通知不会重新恢复
            if (!_connectedMonitorIds.SetEquals(connected)) {
                _layoutRestoreVersion = unchecked(_layoutRestoreVersion + 1);
                foreach (var layout in _userSettings.WallpaperLayouts) {
                    // 所有已有记录的重连目标统一登记，具体模式由后续恢复入口和工厂处理
                    if (addedMonitorIds.Contains(layout.MonitorDeviceId))
                        _monitorRecoveryTargets.Add(layout.MonitorDeviceId);
                }
            }
            request = new(_layoutRestoreVersion, _userSettings.Settings.WallpaperArrangement);
            layouts = addedMonitorIds.Count > 0 ? _userSettings.WallpaperLayouts.ToArray() : [];
            _layoutRestoreDepth++;
        }
        _connectedMonitorIds = connected;
        return request;
    }

    // 调整界面的操作目标，再清理已断开的播放器及模式，不在此启动新播放器
    private void RefreshMonitorTargets(VirtualPaper.Models.Cores.Monitor[] monitors, WallpaperArrangement arrangement) {
        ArcLog.GetLogger<WallpaperControl>().Info("Monitor settings changed, _monitor(s):");
        foreach (var monitor in monitors) ArcLog.GetLogger<WallpaperControl>().Info(monitor.DeviceId + " " + monitor.Bounds);
        // 全部断开时保留原选择。全部断开时，`monitors.Length == 0`，跳过赋值和保存，`SelectedMonitor` 就保持原值
        if (monitors.Length > 0) {
            _userSettings.Settings.SelectedMonitor = monitors.FirstOrDefault(monitor => monitor.DeviceId == _userSettings.Settings.SelectedMonitor?.DeviceId)
                ?? _monitorManager.PrimaryMonitor ?? monitors[0];
            _userSettings.Save<ISettings>();
        }
        foreach (var player in _wallpapers.ToArray()) {
            // 跨屏共用一个窗口，尚有屏幕时继续保留；独立/复制只关闭断开屏幕的播放器
            bool close = arrangement == WallpaperArrangement.Expand ? monitors.Length == 0
                : !monitors.Any(monitor => player.Monitor?.Equals(monitor) == true); // 是否存在断开屏幕的播放器
            if (!close) continue;
            ArcLog.GetLogger<WallpaperControl>().Info($"Disconnected Screen: {player.Monitor?.DeviceId} {player.Monitor?.Bounds}");
            ReleasePlayer(player, close: true);
        }
        StopPlayModes(PlayModeStopScope.InvalidOnly);
    }

    private async Task UpdateIndependentMonitorWallpapersAsync(IWallpaperLayout[] layouts,
        HashSet<string> addedMonitorIds, LayoutRestoreRequest request) {
        UpdatePerMonitorWallpaperRects();
        foreach (var layout in layouts.Where(item => addedMonitorIds.Contains(item.MonitorDeviceId))) {
            var monitor = _monitorManager.Monitors.FirstOrDefault(item => item.DeviceId == layout.MonitorDeviceId);
            if (monitor == null) continue;
            lock (_playModesLock) {
                // 已运行或正在由用户启动的目标不参与自动恢复
                if (_playModes.Any(item => item.Target.IsShared || item.Target.MonitorDeviceId == monitor.DeviceId)
                    || _pendingPlayRequests.Any(item => item.Target.IsShared || item.Target.MonitorDeviceId == monitor.DeviceId)) continue;
            }
            if (!await RestoreLayoutAsync(layout, monitor, request))
                ArcLog.GetLogger<WallpaperControl>().Warn($"Could not restore wallpaper on reconnected display: {monitor.DeviceId}");
        }
    }

    private async Task UpdateDuplicateMonitorWallpapersAsync(IWallpaperLayout[] layouts,
        HashSet<string> addedMonitorIds, LayoutRestoreRequest request) {
        if (!CanUpdateSharedMonitorWallpapers(request.Arrangement, out var session)) return;
        // 连接变化后仍在运行的复制布局播放器，有则保留现有播放，仅补齐新屏，否则从保存记录恢复
        var retained = _wallpapers.FirstOrDefault(player => !player.IsExited && player.Data.Arrangement == request.Arrangement);
        if (retained == null) {
            await RestoreSharedMonitorWallpaperAsync(layouts, addedMonitorIds, request);
            return;
        }

        // 复制布局保留现有播放器，只给新连接的屏幕补齐播放器，不重新选片或重置计时、历史
        UpdatePerMonitorWallpaperRects();
        if (session != null && addedMonitorIds.Count > 0)
            await AddMissingDuplicatePlayersAsync(session, addedMonitorIds);
    }

    private async Task UpdateExpandedMonitorWallpaperAsync(IWallpaperLayout[] layouts,
        HashSet<string> addedMonitorIds, LayoutRestoreRequest request) {
        if (!CanUpdateSharedMonitorWallpapers(request.Arrangement, out _)) return;
        // 连接变化后仍在运行的跨屏播放器，继续复用其窗口并更新承载屏及覆盖范围
        var retained = _wallpapers.FirstOrDefault(player => !player.IsExited && player.Data.Arrangement == request.Arrangement);
        if (retained == null) {
            await RestoreSharedMonitorWallpaperAsync(layouts, addedMonitorIds, request);
            return;
        }

        // 跨屏保留同一个窗口，只更新承载屏和覆盖范围
        UpdateExpandedWallpaperRect(retained);
    }

    private bool CanUpdateSharedMonitorWallpapers(WallpaperArrangement arrangement, out PlayModeSession? session) {
        lock (_playModesLock) {
            session = null;
            // 用户的新启动或布局转换优先，自动恢复不能抢占正在创建的目标或尚未替换的旧布局
            if (_pendingPlayRequests.Count > 0) return false;
            session = _playModes.FirstOrDefault(item => item.Target.IsShared && item.Target.Arrangement == arrangement);
            return session != null || _playModes.Count == 0;
        }
    }

    private async Task RestoreSharedMonitorWallpaperAsync(IWallpaperLayout[] layouts,
        HashSet<string> addedMonitorIds, LayoutRestoreRequest request) {
        // 复制和跨屏均已没有播放器时，复用保存记录恢复模式和播放器
        if (addedMonitorIds.Count > 0 && !await TryRestoreSavedLayoutsAsync(Array.AsReadOnly(layouts), request))
            ArcLog.GetLogger<WallpaperControl>().Warn("Could not restore the shared wallpaper after displays reconnected.");
    }

    private void UpdateExpandedWallpaperRect(IWpPlayer player) {
        var screenArea = _monitorManager.VirtualScreenBounds;
        ArcLog.GetLogger<WallpaperControl>().Info($"Updating _data rect(Expand): ({screenArea.Width}, {screenArea.Height}).");
        player.Monitor = _monitorManager.PrimaryMonitor;
        _nativeService.SetWindowPos(player.RealPlayerWindowHandle, 1, 0, 0, screenArea.Width, screenArea.Height, (int)Native.SWP_NOACTIVATE);
    }

    private void UpdatePerMonitorWallpaperRects() {
        var screenArea = _monitorManager.VirtualScreenBounds;
        foreach (var screen in _monitorManager.Monitors.ToArray()) {
            var player = _wallpapers.Find(item => item.Monitor?.Equals(screen) == true);
            if (player == null) continue;
            ArcLog.GetLogger<WallpaperControl>().Info($"Updating _data rect(Screen): {player.Monitor?.Bounds} -> {screen.Bounds}.");
            player.Monitor = screen;
            _nativeService.SetWindowPos(player.RealPlayerWindowHandle, 1, screen.Bounds.X - screenArea.X,
                screen.Bounds.Y - screenArea.Y, screen.Bounds.Width, screen.Bounds.Height, (int)Native.SWP_NOACTIVATE);
        }
    }

    private async Task AddMissingDuplicatePlayersAsync(PlayModeSession session, HashSet<string> addedMonitorIds) {
        var token = session.Mode.StoppingToken;
        await _semaphoreSlimWallpaperLoadingLock.WaitAsync(token);
        bool starting = false;
        try {
            if (!CanUpdatePlayMode(session)) return;
            lock (_playModesLock) {
                if (_pendingPlayRequests.Any(item => item.Target.Overlaps(session.Target))) return;
            }
            // 当前会话仍在运行的播放器，使用它正在播放的数据为新屏补建播放器，保持各屏内容一致
            var retained = _wallpapers.FirstOrDefault(player => !player.IsExited && session.Target.Contains(player));
            if (retained == null) return;
            var targets = _monitorManager.Monitors.Where(monitor => addedMonitorIds.Contains(monitor.DeviceId)
                && !_wallpapers.Any(player => !player.IsExited && player.Monitor?.DeviceId == monitor.DeviceId)).Cast<IMonitor>().ToArray();
            if (targets.Length == 0) return;

            // 只补齐新连接屏幕的播放器，不重新选片、不替换模式，也不重置轮播计时与历史
            session.IsStarting = starting = true;
            var starts = new List<PlayerStart>();
            bool prepared = PreparePlayerStarts(starts, retained.Data, targets[0], session.Target.Arrangement, token, targets);
            bool started = await StartWallpaperPlayersAsync(starts);
            if (!prepared || !started) ArcLog.GetLogger<WallpaperControl>().Warn("Could not restore every reconnected display in the duplicate layout.");
        }
        finally {
            try {
                if (starting) {
                    session.IsStarting = false;
                    StopPlayModes(PlayModeStopScope.InvalidOnly);
                }
            }
            finally { _semaphoreSlimWallpaperLoadingLock.Release(); }
        }
    }

    private readonly object _monitorSettingsChangedLock = new();
    private HashSet<string> _connectedMonitorIds;
}
