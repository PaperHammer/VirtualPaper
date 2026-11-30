using System.Text.Json;
using VirtualPaper.Factories.Interfaces;

namespace VirtualPaper.Cores.WpControl.PlayModes;

public sealed partial class LoopMode : IWallpaperPlayModePersistence {
    public WallpaperModeSnapshot CaptureState() {
        lock (_lifecycleLock) return new() {
            Mode = Mode,
            Parameters = JsonSerializer.SerializeToElement(new WallpaperLoopResumeState {
                GroupId = GroupId, WallpaperUid = _wallpaperUid, IntervalSeconds = _intervalSeconds,
                Random = _isRandom, Paused = _paused
            }, WallpaperModeSnapshotContext.Default.WallpaperLoopResumeState)
        };
    }

    // 仅在工厂交付实例前恢复，不带回旧的倒计时、策略暂停或随机历史
    internal void RestoreState(WallpaperLoopResumeState state) {
        lock (_lifecycleLock) {
            _intervalSeconds = state.IntervalSeconds;
            _isRandom = state.Random;
            _paused = state.Paused;
            _restoreIndex = Array.FindIndex(_wallpaperUids, uid => uid.Equals(state.WallpaperUid, StringComparison.OrdinalIgnoreCase));
            _currentCandidateIndex = _restoreIndex;
            WakeSchedule();
        }
    }

    private int _restoreIndex = -1;
}
