using VirtualPaper.Cores.PlaybackControl;

namespace VirtualPaper.Cores.WpControl {
    public partial class WallpaperControl {
        public void ApplyPlaybackStates(IReadOnlyList<WallpaperPlaybackState> states) {
            if (_isDisposed || states.Count == 0 || _wallpapers.Count == 0) return;

            // 同一批结果使用同一个播放器快照，避免播放器退出回调修改正在遍历的列表
            var players = _wallpapers.ToArray();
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
    }
}
