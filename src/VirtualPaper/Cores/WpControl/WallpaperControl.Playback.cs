using VirtualPaper.Cores.PlaybackControl;
using VirtualPaper.Cores.WpControl.PlayModes;

namespace VirtualPaper.Cores.WpControl {
    public partial class WallpaperControl {
        public void ApplyPlaybackStates(IReadOnlyList<WallpaperPlaybackState> states) {
            if (_isDisposed || states.Count == 0) return;

            // 同一批结果使用同一个播放器快照，避免播放器退出回调修改正在遍历的列表
            var players = _wallpapers.ToArray();
            UpdateModePlaybackState(states, players);
            foreach (var player in players) {
                if (player.IsExited) continue;
                string? deviceId = player.Monitor?.DeviceId;
                bool? paused = null, muted = null, parallaxPaused = null;

                // 按原顺序合并适用的状态，后出现的非空值覆盖前值，每项最终只执行一次
                for (int i = 0; i < states.Count; i++) {
                    var state = states[i];
                    if (state.MonitorDeviceId != null && state.MonitorDeviceId != deviceId) continue;
                    paused = state.IsPaused ?? paused;
                    muted = state.IsMuted ?? muted;
                    parallaxPaused = state.IsParallaxPaused ?? parallaxPaused;
                }

                if (muted is bool isMuted) player.SetMute(isMuted);
                if (player.IsExited) continue;
                if (paused is bool isPaused) {
                    if (isPaused) player.Pause();
                    else player.Play();
                }
                if (player.IsExited) continue;
                if (parallaxPaused is bool isParallaxPaused) {
                    if (isParallaxPaused) player.PauseParallax();
                    else player.ResumeParallax();
                }
            }
        }

        private void UpdateModePlaybackState(IReadOnlyList<WallpaperPlaybackState> states, IWpPlayer[] players) {
            var monitorIds = _monitorManager.Monitors.Select(monitor => monitor.DeviceId).ToArray();
            List<PlayModeContext>? changed = null;
            lock (_playModesLock) {
                if (_isDisposed) return;
                // 轮播计时只关心“是否暂停播放”，不跟随静音或视差效果的开关
                foreach (var state in states) {
                    // 状态维度
                    if (state.MonitorDeviceId == null && state.IsPaused is bool paused) _playbackPausedDefault = paused;
                }
                foreach (string id in monitorIds) {
                    // 显示器维度
                    bool? paused = null;
                    foreach (var state in states) {
                        if (state.MonitorDeviceId == null || state.MonitorDeviceId == id) paused = state.IsPaused ?? paused;
                    }
                    if (paused.HasValue) _playbackPausedByMonitor[id] = paused.Value;
                }

                List<string>? disconnected = null;
                foreach (string id in _playbackPausedByMonitor.Keys) {
                    if (Array.IndexOf(monitorIds, id) < 0) (disconnected ??= []).Add(id);
                }
                if (disconnected != null) foreach (string id in disconnected) _playbackPausedByMonitor.Remove(id);

                foreach (var session in _playModes) {
                    if (session.Context is not { } context) continue;
                    bool? paused = GetTargetPlaybackPausedUnsafe(session.Target, players);
                    if (paused.HasValue && context.SetPlaybackPaused(paused.Value)) (changed ??= []).Add(context);
                }
            }
            // 回调可能查询或关闭模式，必须在模式锁外执行
            if (changed != null) foreach (var context in changed) context.NotifyPlaybackStateChanged();
        }

        private bool IsTargetPlaybackPaused(WallpaperModeTargetScope target) {
            var players = _wallpapers.ToArray();
            lock (_playModesLock) return GetTargetPlaybackPausedUnsafe(target, players) ?? false;
        }

        // 调用方持有模式锁；共享目标只在所有现存播放器都暂停时暂停
        private bool? GetTargetPlaybackPausedUnsafe(WallpaperModeTargetScope target, IWpPlayer[] players) {
            bool hasPlayers = false;
            foreach (var player in players) {
                if (player.IsExited || !target.Contains(player)) continue;
                hasPlayers = true;
                string? id = player.Monitor?.DeviceId;
                if (!IsMonitorPlaybackPausedUnsafe(id)) return false; // 目标 players 中有未暂停的播放器，模式不暂停
            }
            if (hasPlayers) return true; // 目标 players 已全部暂停，应停止轮播计时

            // 没有播放器 or 播放器暂时/退出后，仍按目标评估，避免策略恢复时模式一直停留在暂停状态
            if (_monitorManager.Monitors.Count == 0) return null;
            if (!target.IsShared) return IsMonitorPlaybackPausedUnsafe(target.MonitorDeviceId); // IsShared 包含 复制和跨屏。独立屏：检查目标屏幕
            if (target.Arrangement == VirtualPaper.Common.WallpaperArrangement.Expand) // 跨屏：检查主屏
                return IsMonitorPlaybackPausedUnsafe(_monitorManager.PrimaryMonitor?.DeviceId);
            foreach (var monitor in _monitorManager.Monitors) { // 剩下的 - 复制：检查所有屏幕，全部暂停才算暂停
                if (!IsMonitorPlaybackPausedUnsafe(monitor.DeviceId)) return false;
            }
            return true;
        }

        private bool IsMonitorPlaybackPausedUnsafe(string? id) =>
            id != null && _playbackPausedByMonitor.TryGetValue(id, out bool paused) ? paused : _playbackPausedDefault;

        private readonly Dictionary<string, bool> _playbackPausedByMonitor = new(StringComparer.Ordinal);
        private bool _playbackPausedDefault;
    }
}
