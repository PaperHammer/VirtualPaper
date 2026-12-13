using System.IO;
using VirtualPaper.Common.Runtime.WallpaperLoop;

namespace VirtualPaper.Cores.WpControl.PlayModes;

public sealed partial class LoopMode {
    // 调用方持有选片锁；仅在已发布的快照变化后调用，本次选择期间的新版本留给下一次
    private void RefreshGroup(WallpaperLoopGroup? group, CancellationToken token) {
        if (group != null && !group.Id.Equals(GroupId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The wallpaper group identity changed.");
        string[] latest = group == null ? [] : GetEnabledWallpapers(group);
        lock (_lifecycleLock) {
            token.ThrowIfCancellationRequested();
            if (_wallpaperUids.SequenceEqual(latest, StringComparer.OrdinalIgnoreCase)) { _loadedGroup = group; return; }

            // 只在启用成员或顺序实际变化时映射下标，保留仍有效的播放历史和随机避重记录
            var positions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < latest.Length; i++) positions.Add(latest[i], i);
            int MapIndex(int index) => index >= 0 && positions.TryGetValue(_wallpaperUids[index], out int mapped) ? mapped : -1;

            int cursor = MapIndex(_currentCandidateIndex);
            // 当前候选被移除时，以原顺序中仍保留的前一项为锚点；没有交集则从新组开头开始
            for (int step = 1; cursor < 0 && _currentCandidateIndex >= 0 && step <= _wallpaperUids.Length; step++)
                cursor = MapIndex((_currentCandidateIndex - step + _wallpaperUids.Length) % _wallpaperUids.Length);
            _restoreIndex = MapIndex(_restoreIndex);

            // 更新播放历史和近期避让记录中的下标，并删除已失效的成员
            int write = 0, historyPosition = -1;
            for (int read = 0; read < _history.Count; read++) {
                int mapped = MapIndex(_history[read]);
                if (mapped < 0) continue;
                _history[write] = mapped;
                if (read <= _historyPosition) historyPosition = write; // 同步历史游标，最后一个有效的下标
                write++;
            }
            _history.RemoveRange(write, _history.Count - write);
            // 原游标所在项失效时，回退到它之前仍有效的记录；这里只调整历史，不改变当前播放器及 _wallpaperUid
            _historyPosition = historyPosition;
            write = 0;
            for (int read = 0; read < _recentSelections.Count; read++) {
                int mapped = MapIndex(_recentSelections[read]);
                if (mapped >= 0) _recentSelections[write++] = mapped;
            }
            _recentSelections.RemoveRange(write, _recentSelections.Count - write);
            _currentCandidateIndex = cursor;

            _preparedSelection = null;
            _wallpaperUids = latest;
            _loadedGroup = group;
        }
    }

    private static string[] GetEnabledWallpapers(WallpaperLoopGroup group) {
        var disabled = group.DisabledWallpaperUids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return group.WallpaperUids.Where(uid => !disabled.Contains(uid)).ToArray();
    }

    // 调用方持有生命周期锁；当前播放器仍可能显示已被移出分组的壁纸，此时不能把上一条历史当作当前项
    /// <summary>
    /// 历史游标当前指向的记录，是否就是正在显示的壁纸
    /// </summary>
    /// <returns></returns>
    private bool IsHistoryCursorOnCurrentWallpaper() => _historyPosition >= 0
        && _wallpaperUid.Equals(_wallpaperUids[_history[_historyPosition]], StringComparison.OrdinalIgnoreCase);

    private WallpaperLoopGroup? _loadedGroup;
}
