using System.Runtime.ExceptionServices;
using VirtualPaper.Common.Logging;
using VirtualPaper.Factories.Interfaces;

namespace VirtualPaper.Cores.WpControl.PlayModes;

public sealed partial class LoopMode {
    public async Task<WallpaperModeApplyResult> ApplyFirstWallpaperAsync(IWallpaperApplyContext applyContext, CancellationToken token) {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, StoppingToken);
        await _advanceLock.WaitAsync(cancellation.Token);
        try {
            // 首次应用已由主控持有播放器锁，直接复用其单次应用操作，不重新取得同一把锁
            return await ApplyCandidatesAsync(applyContext, previous: false, version: null, cancellation.Token)
                ?? throw new InvalidOperationException("The wallpaper group has no available wallpapers.");
        }
        finally { _advanceLock.Release(); }
    }

    private async Task<WallpaperModeApplyResult?> ApplyCandidatesAsync(IWallpaperApplyContext applyContext,
        bool previous, long? version, CancellationToken token) {
        using var attempt = new SelectionAttempt(this, previous, version);
        WallpaperModeApplyResult? lastFailure = null;
        Exception? lastError = null;
        while (true) {
            token.ThrowIfCancellationRequested();
            attempt.SelectedUid = null;
            WallpaperModeApplyResult? result;
            try {
                result = await applyContext.ApplyNextCandidateAsync(attempt, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && attempt.SelectedUid != null) {
                // 只有候选已选定后的应用异常才重试，分组读取及目标失效继续沿用原有处理
                lastError = ex;
                (attempt.Unavailable ??= []).Add(attempt.Candidates!.Current.WallpaperIndex);
                ArcLog.GetLogger<LoopMode>().Warn($"Skipping wallpaper after apply failure: {attempt.SelectedUid} | {ex.Message}");
                continue;
            }
            token.ThrowIfCancellationRequested();
            if (result == null) {
                if (attempt.Exhausted && (lastFailure.HasValue || lastError != null || !previous)
                    && (!version.HasValue || CanAdvance(version.Value))) {
                    if (lastFailure.HasValue) return lastFailure;
                    if (lastError != null) ExceptionDispatchInfo.Capture(lastError).Throw();
                    throw new InvalidOperationException("The wallpaper group has no available wallpapers.");
                }
                return null;
            }
            // 复制布局部分成功时保留已生效的播放器并暂停，不为重试反复重启成功的屏幕
            if (result.Value.IsFinished || attempt.SelectedUid == null
                || result.Value.WallpaperUid.Equals(attempt.SelectedUid, StringComparison.OrdinalIgnoreCase)) return result;
            lastFailure = result;
            (attempt.Unavailable ??= []).Add(attempt.Candidates!.Current.WallpaperIndex);
            ArcLog.GetLogger<LoopMode>().Warn($"Skipping wallpaper after apply failure: {attempt.SelectedUid}");
        }
    }
}
