using System.IO;
using System.Text.Json;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Cores.WpControl.PlayModes;

public sealed partial class LoopMode {
    private async Task<WallpaperPlayRequest?> SelectWallpaperAsync(SelectionAttempt attempt, CancellationToken token) {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, StoppingToken);
        await _selectionLock.WaitAsync(cancellation.Token);
        try {
            if (attempt.Candidates == null) {
                var group = await _source.GetGroupAsync(cancellation.Token).WaitAsync(cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(group, _loadedGroup)) RefreshGroup(group, cancellation.Token);
                if (attempt.Previous && !State.CanGoPrevious) return null;
                attempt.Candidates = EnumerateSelectionCandidates(attempt.Previous).GetEnumerator();
            }
            // 选片和启动失败共用本轮枚举及去重记录，重试不重新读组或枚举已经尝试的候选
            while (attempt.Candidates.MoveNext()) {
                var candidate = attempt.Candidates.Current;
                cancellation.Token.ThrowIfCancellationRequested();
                if (!attempt.CanSelect) return null;
                if (attempt.Unavailable?.Contains(candidate.WallpaperIndex) == true) continue;
                string uid = _wallpaperUids[candidate.WallpaperIndex];
                IWpPlayerData? data = null;
                try { data = await _source.ResolveAsync(uid, cancellation.Token).WaitAsync(cancellation.Token); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) {
                    cancellation.Token.ThrowIfCancellationRequested();
                    ArcLog.GetLogger<LoopMode>().Warn($"Skipping unavailable wallpaper: {uid} | {ex.Message}");
                }
                cancellation.Token.ThrowIfCancellationRequested();
                if (data == null || data.RType == RuntimeType.RUnknown || !File.Exists(data.FilePath)) {
                    (attempt.Unavailable ??= []).Add(candidate.WallpaperIndex);
                    continue;
                }
                lock (_lifecycleLock) {
                    // 定时选片在异步解析后再次校验轮次，不消费已过期的候选
                    if (!attempt.CanSelect) return null;
                    _currentCandidateIndex = candidate.WallpaperIndex;
                    _restoreIndex = -1;
                    _preparedSelection = candidate;
                }
                attempt.SelectedUid = uid;
                return new(data);
            }
            cancellation.Token.ThrowIfCancellationRequested();
            attempt.Exhausted = true;
            return null;
        }
        finally { _selectionLock.Release(); }
    }

    /// <summary>按需提供本次选片的下一候选，不预先排列整组或推进播放历史</summary>
    private IEnumerable<SelectionCandidate> EnumerateSelectionCandidates(bool previous) {
        int count = _wallpaperUids.Length;
        if (count == 0) yield break;
        bool random;
        int cursor, curAppliedIndex, restoreIndex, historyStart = 0;
        int[] history = [], recent = [];
        lock (_lifecycleLock) {
            restoreIndex = _restoreIndex;
            // 当前播放器丢失，或正在显示的项已被移出/禁用时，不把历史中的其他项误当作当前项
            bool currentNotSelectable = _context != null && !IsHistoryCursorOnCurrentWallpaper();
            curAppliedIndex = currentNotSelectable ? -1 : _historyPosition >= 0 ? _history[_historyPosition] : _currentCandidateIndex;
            cursor = previous && curAppliedIndex >= 0 ? curAppliedIndex : _currentCandidateIndex;
            random = _isRandom;
            // 连续失败可能已尝试一整轮；播放器丢失后的上一张仍优先恢复最后实际播放项
            if (previous && currentNotSelectable && !random && _historyPosition >= 0)
                restoreIndex = cursor = _history[_historyPosition];
            if (random) {
                // 只复制本次可能回放的历史与近期记录，分别最多 256 项和 5 项
                // 不在锁内枚举整个分组，也不跨素材读取持锁
                // 历史截取的结束位置，不包含该位置本身
                int historyEnd;
                if (previous) {
                    // 上一张回放当前位置之前的历史
                    historyStart = 0;
                    historyEnd = _historyPosition;
                    // 当前项不再可选时，也包含历史游标所在项，允许回到最后一个仍有效的项
                    if (currentNotSelectable) historyEnd++;
                }
                else {
                    // 下一张先回放当前位置之后的历史
                    // 触发过上一张后，历史游标可能不在末尾，下一张仍会回放历史
                    historyStart = _historyPosition + 1;
                    historyEnd = _history.Count;
                }

                if (historyEnd > historyStart) {
                    history = new int[historyEnd - historyStart];
                    _history.CopyTo(historyStart, history, 0, history.Length);
                }

                if (!previous) {
                    // 只有下一张可能继续随机抽取，需要准备近期避重记录
                    // 1–4 项只排除当前项，5–6 项避开最近 3 次，7 项及以上避开最近 5 次
                    int window = 0;
                    if (count >= 7) window = 5;
                    else if (count >= 5) window = 3;
                    window = Math.Min(window, _recentSelections.Count);
                    if (window > 0) {
                        recent = new int[window];
                        _recentSelections.CopyTo(_recentSelections.Count - window, recent, 0, window);
                    }
                }
            }
        }

        // 首次恢复优先尝试上次实际播放项，不可用时再按当前规则寻找下一项
        if (restoreIndex >= 0) yield return new(restoreIndex, -1);
        if (!random) {
            // 顺序播放直接计算下一下标，仅在素材不可用时继续，最多绕行一轮
            int direction = previous ? -1 : 1;
            for (int step = 1; step <= count; step++)
                yield return new(((cursor + direction * step) % count + count) % count, -1);
            yield break;
        }

        // 随机模式的上一张只回放历史，下一张也优先前进已有历史
        // 当前播放器丢失时，历史快照包含最后一次实际生效的项，供上一张恢复
        for (int step = 0; step < history.Length; step++) {
            int position = previous ? history.Length - step - 1 : step;
            if (history[position] != curAppliedIndex) yield return new(history[position], historyStart + position);
        }
        // 如果本次操作是“上一张”，历史候选尝试完后，就结束枚举，不继续随机抽取
        if (previous) yield break;

        // 没有可用历史后才开始随机抽取，新候选优先避开当前项与近期记录
        foreach (int index in EnumerateRandomIndices(count)) {
            if (index != curAppliedIndex && Array.IndexOf(recent, index) < 0) yield return new(index, -1);
        }
        // 新候选均失效后，按最后一次播放的先后顺序放宽近期限制
        for (int position = 0; position < recent.Length; position++) {
            int index = recent[position];
            if (index != curAppliedIndex && Array.LastIndexOf(recent, index) == position) yield return new(index, -1);
        }
        // 当前项最后考虑，仅它仍可用时继续保留，有其他可用项时不会相邻重复
        if (curAppliedIndex >= 0) yield return new(curAppliedIndex, -1);
    }

    private static IEnumerable<int> EnumerateRandomIndices(int count) {
        // 按需执行不重复抽样，只记录已交换的位置，无需创建或打乱完整索引数组
        Dictionary<int, int>? swaps = null;
        for (int remaining = count; remaining > 0; remaining--) {
            int position = Random.Shared.Next(remaining);
            yield return swaps?.GetValueOrDefault(position, position) ?? position;
            // 找到可用素材后调用方立即结束枚举，首项成功时连交换表也无需创建
            int last = remaining - 1;
            if (position != last) {
                swaps ??= [];
                swaps[position] = swaps.GetValueOrDefault(last, last);
            }
            swaps?.Remove(last);
        }
    }

    // 调用方持有生命周期锁；只记录实际生效的壁纸，失败和取消不能制造播放历史
    private void RecordSelection(string wallpaperUid, bool played) {
        var candidate = _preparedSelection;
        _preparedSelection = null;
        if (candidate is not { } selection ||
            !wallpaperUid.Equals(_wallpaperUids[selection.WallpaperIndex], StringComparison.OrdinalIgnoreCase)) {
            if (_history.Count == 0) {
                int initial = Array.FindIndex(_wallpaperUids, uid => uid.Equals(wallpaperUid, StringComparison.OrdinalIgnoreCase));
                if (initial >= 0) {
                    _history.Add(initial); _historyPosition = 0;
                    if (played) RecordRecentSelection(initial);
                }
            }
            return;
        }
        if (played) RecordRecentSelection(selection.WallpaperIndex);
        if (selection.HistoryPosition >= 0) { _historyPosition = selection.HistoryPosition; return; }
        if (_historyPosition >= 0 && _history[_historyPosition] == selection.WallpaperIndex) return;
        if (_historyPosition + 1 < _history.Count) _history.RemoveRange(_historyPosition + 1, _history.Count - _historyPosition - 1);
        _history.Add(selection.WallpaperIndex);
        if (_history.Count > HistoryLimit) _history.RemoveAt(0);
        _historyPosition = _history.Count - 1;
    }

    // 实际播放顺序独立于导航游标，上一张/历史前进同样计入最近五次
    private void RecordRecentSelection(int index) {
        _recentSelections.Add(index);
        if (_recentSelections.Count > 5) _recentSelections.RemoveAt(0);
    }

    private const int HistoryLimit = 256;
    // 保存播放历史，支持上一张、下一张往返导航，最多 256 项
    private readonly List<int> _history = [];
    // 保存最近实际播放过的内容，用于随机避让；回退播放也会计入，最多 5 项
    private readonly List<int> _recentSelections = [];
    // 播放历史中的当前位置，也就是历史导航游标，-1 表示无历史
    private int _historyPosition = -1;
    private SelectionCandidate? _preparedSelection;
    private bool _isRandom;
    private readonly record struct SelectionCandidate(int WallpaperIndex, int HistoryPosition);

    // 仅存活于一次应用操作；失败后从原枚举继续，历史及随机候选中的重复项不会再次尝试
    private sealed class SelectionAttempt(LoopMode owner, bool previous, long? scheduleVersion = null) : IWallpaperSelection, IDisposable {
        internal bool Previous => previous;
        internal bool CanSelect => !scheduleVersion.HasValue || owner.CanAdvance(scheduleVersion.Value);
        public Task<WallpaperPlayRequest?> PrepareAsync(CancellationToken token) => owner.SelectWallpaperAsync(this, token);
        internal IEnumerator<SelectionCandidate>? Candidates;
        internal HashSet<int>? Unavailable;
        internal string? SelectedUid;
        internal bool Exhausted;

        public void Dispose() => Candidates?.Dispose();
    }
}
