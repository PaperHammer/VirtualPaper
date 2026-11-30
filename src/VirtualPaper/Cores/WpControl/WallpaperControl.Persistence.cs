using System.Text.Json;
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

                // 某个目标暂时无法恢复时，不让其他正常目标的保存抹掉它的模式记录
                // 模式也没恢复成功，只剩旧配置
                if (!sessions.Any(item => item.Target.IsShared)) {
                    foreach (var saved in _userSettings.WallpaperLayouts) {
                        if (saved.PlayMode != null && !layouts.Any(item => item.MonitorDeviceId == saved.MonitorDeviceId)) layouts.Add(saved);
                    }
                }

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
        }
    }

    private async Task<bool> RestoreLayoutAsync(IWallpaperLayout layout, IMonitor monitor) {
        if (!IsRestoreRecordCurrent(layout)) return false;
        var target = new WallpaperModeRestoreContext(monitor.Content, _userSettings.Settings.WallpaperArrangement);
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
        if (!IsRestoreRecordCurrent(layout)) return false;
        try {
            return (await SetWallpaperAsync(new WallpaperModeRequest.Restore(layout, target, UseSavedMode: false), monitor)).IsFinished;
        }
        catch (Common.Errors.WallpaperNotFoundException) {
            ArcLog.GetLogger<WallpaperControl>().Error($"Skipping restoration of {layout.FolderPath}");
            CloseWallpaper(monitor, clearSavedMode: false);
            return false;
        }
    }

    private bool IsRestoreRecordCurrent(IWallpaperLayout layout) {
        lock (_layoutWriteLock) return !_isDisposed && _userSettings.WallpaperLayouts.Contains(layout);
    }

    private readonly object _layoutWriteLock = new();
    private int _layoutRestoreDepth;
    private string? _savedLayoutJson;
}
