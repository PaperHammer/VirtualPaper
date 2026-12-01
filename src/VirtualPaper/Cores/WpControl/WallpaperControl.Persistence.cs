using System.Collections.ObjectModel;
using System.Text.Json;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Cores.WpControl;

public partial class WallpaperControl {
    private void SaveWallpaperLayout() {
        lock (_layoutWriteLock) {
            if (_isDisposed || _layoutRestoreDepth > 0) return;
            try {
                PlayModeSession[] sessions;
                lock (_playModesLock) {
                    // 等本次播放器及模式状态提交后统一保存，不写入启动中间态
                    if (_playModes.Any(item => item.IsStarting)) return;
                    sessions = _playModes.ToArray();
                }
                var snapshots = sessions.Where(item => item.Mode is IWallpaperPlayModePersistence)
                    .ToDictionary(item => item.Target, item => JsonSerializer.SerializeToElement(
                        ((IWallpaperPlayModePersistence)item.Mode).CaptureState(), WallpaperModeSnapshotContext.Default.WallpaperModeSnapshot));

                var layouts = new List<IWallpaperLayout>();
                foreach (var wallpaper in _wallpapers.ToArray()) {
                    if (wallpaper.Monitor == null || wallpaper.IsExited) continue;
                    string content = wallpaper.Data.Arrangement switch {
                        Common.WallpaperArrangement.Duplicate => "Duplicate",
                        Common.WallpaperArrangement.Expand => "Expand",
                        _ => wallpaper.Monitor.Content
                    };
                    var layout = new WallpaperLayout(wallpaper.Data.FolderPath, wallpaper.Monitor.DeviceId, content, wallpaper.Data.RType.ToString());
                    _monitorRecoveryTargets.Remove(wallpaper.Monitor.DeviceId);
                    var session = sessions.FirstOrDefault(item => item.Target.Contains(wallpaper));
                    if (session != null && snapshots.TryGetValue(session.Target, out var snapshot)) layout.PlayMode = snapshot;
                    layouts.Add(layout);
                }

                // 轮播暂时失去播放器时仍保存模式，不能因空的播放器列表丢失恢复入口
                // 模式还在、播放器没了
                foreach (var session in sessions) {
                    if (!snapshots.TryGetValue(session.Target, out var snapshot)) continue;
                    if (layouts.Any(item => session.Target.IsShared || item.MonitorDeviceId == session.Target.MonitorDeviceId)) continue;
                    var monitor = session.Target.IsShared ? _monitorManager.PrimaryMonitor
                        : _monitorManager.Monitors.FirstOrDefault(item => item.DeviceId == session.Target.MonitorDeviceId);
                    if (monitor != null) layouts.Add(new WallpaperLayout(string.Empty, monitor.DeviceId,
                        session.Target.IsShared ? session.Target.Arrangement.ToString() : monitor.Content, string.Empty) { PlayMode = snapshot });
                }

                // 保留模式快照，以及因断线或重连尚未恢复的目标，不改变其他播放器重建失败的保存规则
                if (!sessions.Any(item => item.Target.IsShared)) {
                    foreach (var saved in _userSettings.WallpaperLayouts) {
                        // PlayMode != null：保留尚未恢复的模式快照，例如暂时无法播放的轮播
                        // _monitorRecoveryTargets.Contains：目标已重连，但尚未恢复成功，保留记录供重试
                        // !Monitors.Any：目标显示器仍未连接，保留其记录供后续重连恢复
                        // !layouts.Any：本轮尚未生成该显示器的新记录，避免旧记录与新记录重复
                        if ((saved.PlayMode != null || _monitorRecoveryTargets.Contains(saved.MonitorDeviceId)
                                || !_monitorManager.Monitors.Any(monitor => monitor.DeviceId == saved.MonitorDeviceId))
                            && !layouts.Any(item => item.MonitorDeviceId == saved.MonitorDeviceId)) layouts.Add(saved);
                    }
                }
                else _monitorRecoveryTargets.Clear();

                string json = JsonSerializer.Serialize(layouts, WallpaperLayoutContext.Default.ListIWallpaperLayout);
                // 策略暂停、重复通知不改变持久化参数，避免为它们反复写盘
                if (json == _savedLayoutJson) return;
                _userSettings.WallpaperLayouts.Clear();
                _userSettings.WallpaperLayouts.AddRange(layouts);
                _userSettings.Save<List<IWallpaperLayout>>();
                _savedLayoutJson = json;
            }
            catch (Exception ex) { ArcLog.GetLogger<WallpaperControl>().Error(ex); }
        }
    }

    private void ClearSavedMode(string? monitorId = null) {
        lock (_layoutWriteLock) {
            if (_isDisposed) return;
            _userSettings.WallpaperLayouts.RemoveAll(item => monitorId == null || item.MonitorDeviceId == monitorId);
            if (monitorId == null) _monitorRecoveryTargets.Clear();
            else _monitorRecoveryTargets.Remove(monitorId);
        }
    }

    private async Task<bool> TryRestoreSavedLayoutsAsync(ReadOnlyCollection<IWallpaperLayout> layouts, LayoutRestoreRequest request) {
        try {
            if (!IsLayoutRestoreRequestValid(request)) return false;
            if (request.Arrangement == WallpaperArrangement.Per) return await RestoreAsync(layouts, request);
            if (layouts.Count == 0) return true;
            var monitor = _monitorManager.PrimaryMonitor;
            if (monitor == null) {
                ArcLog.GetLogger<WallpaperControl>().Warn("No primary display is available for wallpaper restoration.");
                return false;
            }
            var layout = layouts.FirstOrDefault(item => item.MonitorDeviceId == monitor.DeviceId) ?? layouts[0];
            return await RestoreLayoutAsync(layout, monitor, request);
        }
        catch (Exception ex) {
            ArcLog.GetLogger<WallpaperControl>().Error($"Failed to restore wallpaper arrangement: {ex}");
            return false;
        }
    }

    private async Task<bool> RestoreLayoutAsync(IWallpaperLayout layout, IMonitor monitor, LayoutRestoreRequest request) {
        if (!IsRestoreRecordCurrent(layout, request)) return false;
        var target = new WallpaperModeRestoreContext(monitor.Content, request.Arrangement);
        if (layout.PlayMode != null) {
            try {
                var previous = GetPlayMode<IWallpaperPlayMode>(monitor);
                var result = await SetWallpaperAsync(new WallpaperModeRequest.Restore(layout, target), monitor);
                // 部分屏幕已生效时保留新模式及其失败暂停状态，不再启动普通播放器覆盖它
                var current = GetPlayMode<IWallpaperPlayMode>(monitor);
                if (result.IsFinished || (current != null && !ReferenceEquals(previous, current))) return result.IsFinished;
            }
            catch (Exception ex) { ArcLog.GetLogger<WallpaperControl>().Warn($"Could not restore wallpaper mode: {ex.Message}"); }
        }

        // 用户在恢复期间关闭目标后，不再回退或重新启动该目标
        if (!IsRestoreRecordCurrent(layout, request)) return false;
        lock (_playModesLock) {
            // 用户的新启动请求可能仍在创建模式，旧恢复不能以普通回退将它取消
            if (_pendingPlayRequests.Any(item => item.Target.IsShared || request.Arrangement != WallpaperArrangement.Per
                || item.Target.MonitorDeviceId == monitor.DeviceId)) return false;
        }
        try {
            return (await SetWallpaperAsync(new WallpaperModeRequest.Restore(layout, target, UseSavedMode: false), monitor)).IsFinished;
        }
        catch (Common.Errors.WallpaperNotFoundException) {
            ArcLog.GetLogger<WallpaperControl>().Error($"Skipping restoration of {layout.FolderPath}");
            CloseWallpaper(monitor, clearSavedMode: false);
            return false;
        }
    }

    private bool IsLayoutRestoreRequestValid(LayoutRestoreRequest request) {
        // 新一轮恢复、布局或显示器连接变更后，旧任务不能继续回退并覆盖当前目标
        lock (_layoutWriteLock) return !_isDisposed && request.Version == _layoutRestoreVersion
            && request.Arrangement == _userSettings.Settings.WallpaperArrangement;
    }

    // 开始恢复并读取布局记录 → 异步加载模式或素材 → 用户关闭该屏壁纸并移除恢复记录
    // 若加载失败后准备回退到普通壁纸，需再次检查记录是否仍存在，避免重新打开用户刚关闭的壁纸
    private bool IsRestoreRecordCurrent(IWallpaperLayout layout, LayoutRestoreRequest request) {
        lock (_layoutWriteLock) return IsLayoutRestoreRequestValid(request) && _userSettings.WallpaperLayouts.Contains(layout);
    }

    private readonly object _layoutWriteLock = new();
    // 记录因重连尚未恢复的目标，不区分模式；成功恢复、显式关闭或转为共享布局后清除
    private readonly HashSet<string> _monitorRecoveryTargets = new(StringComparer.OrdinalIgnoreCase);
    private int _layoutRestoreDepth;
    private long _layoutRestoreVersion;
    private string? _savedLayoutJson;
    private readonly record struct LayoutRestoreRequest(long Version, WallpaperArrangement Arrangement);
}
