using VirtualPaper.Common.Logging;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores;

namespace VirtualPaper.Cores.WpControl.PlayModes;

public sealed partial class LoopMode {
    public WallpaperLoopState State {
        get {
            lock (_lifecycleLock) return new() {
                // 同时判定能否 CanGoNext
                IsActive = _context != null && !StoppingToken.IsCancellationRequested,
                GroupId = GroupId,
                IsPaused = _paused,
                IsPolicyPaused = _policyPaused,
                HasError = _failed,
                IntervalSeconds = _intervalSeconds,
                WallpaperUid = _wallpaperUid,
                IsRandom = _isRandom,
                // 随机上一张通常要求游标前还有历史；游标不指向当前壁纸时，也可返回游标所在项
                // 例如当前显示 B，选片刷新时从历史 [A, B, C] 移除 B，游标回退到 A（位置 0）
                // 整理历史不会切换播放器，此时仍显示 B，因此允许“上一张”选择 A
                CanGoPrevious = _context != null && !StoppingToken.IsCancellationRequested
                    && (_isRandom ? _historyPosition >= 0 && (_historyPosition > 0 || !IsHistoryCursorOnCurrentWallpaper()) : _wallpaperUids.Length > 1)
            };
        }
    }

    public void Initialize(IWallpaperPlayModeContext context, WallpaperModeApplyResult initial) {
        lock (_lifecycleLock) {
            if (_disposed || StoppingToken.IsCancellationRequested) return;
            if (!ReferenceEquals(_context, context)) {
                DetachContext();
                _context = context;
                _context.PlayerRestoreCompleted += OnPlayerRestoreCompleted;
                _context.PlaybackStateChanged += OnPlaybackStateChanged;
            }
            _policyPaused = context.IsPlaybackPaused;
            RecordResult(initial);
        }
    }

    private void OnPlayerRestoreCompleted(object? sender, EventArgs args) {
        lock (_lifecycleLock) {
            if (_disposed || StoppingToken.IsCancellationRequested || !ReferenceEquals(sender, _context)) return;
            WakeSchedule();
        }
    }

    private void OnPlaybackStateChanged(object? sender, EventArgs args) {
        IWallpaperPlayModeContext? context;
        lock (_lifecycleLock) {
            context = _context;
            if (_disposed || StoppingToken.IsCancellationRequested || context == null || !ReferenceEquals(sender, context)) return;
            bool paused = context.IsPlaybackPaused;
            if (_policyPaused == paused) return;
            _policyPaused = paused;
            // 策略只影响计时，不改变手动暂停或故障状态；恢复后等待完整间隔
            WakeSchedule();
        }
        context.NotifyChanged();
    }

    // 调用方持有生命周期锁；停止后不再响应上下文中已经排队的通知
    private void DetachContext() {
        if (_context != null) {
            _context.PlayerRestoreCompleted -= OnPlayerRestoreCompleted;
            _context.PlaybackStateChanged -= OnPlaybackStateChanged;
        }
        _context = null;
        _policyPaused = false;
    }

    public async Task RunAsync() {
        try {
            while (!StoppingToken.IsCancellationRequested) {
                long version = await WaitForNextAsync(StoppingToken);
                await AdvanceAsync(version, StoppingToken);
            }
        }
        catch (OperationCanceledException) when (StoppingToken.IsCancellationRequested) { }
        catch (Exception ex) {
            if (TryPauseAfterFailure(ex)) _context?.NotifyChanged(ex);
        }
    }

    public Task<bool> NextAsync(CancellationToken token = default) => AdvanceAsync(null, token);

    public Task<bool> PreviousAsync(CancellationToken token = default) => AdvanceAsync(null, token, previous: true);

    public async Task<bool> SetRandomAsync(bool enabled, CancellationToken token = default) {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, StoppingToken);
        bool entered = false, changed = false;
        try {
            await _advanceLock.WaitAsync(cancellation.Token);
            entered = true;
            lock (_lifecycleLock) {
                if (StoppingToken.IsCancellationRequested) return false;
                if (_isRandom != enabled) {
                    _isRandom = enabled;
                    if (_historyPosition + 1 < _history.Count) _history.RemoveRange(_historyPosition + 1, _history.Count - _historyPosition - 1);
                    changed = true;
                    WakeSchedule();
                }
            }
            return true;
        }
        catch (OperationCanceledException) when (StoppingToken.IsCancellationRequested && !token.IsCancellationRequested) { return false; }
        finally {
            if (entered) _advanceLock.Release();
            if (changed) _context?.NotifyChanged();
        }
    }

    public Task<bool> StopLoopAsync(CancellationToken token = default) =>
        _context?.CompleteAsync(token) ?? Task.FromResult(false);

    private async Task<bool> AdvanceAsync(long? version, CancellationToken token, bool previous = false) {
        var context = _context;
        if (context == null) return false;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, StoppingToken);
        bool entered = false;
        Exception? failure = null;
        try {
            // 手动与定时切换共享一次完整操作，结果和下一次计时不能互相覆盖
            await _advanceLock.WaitAsync(cancellation.Token);
            entered = true;
            var result = await context.ApplyAsync(async prepareToken => {
                if (previous) {
                    return await SelectWallpaperAsync(previous: true, prepareToken);
                }
                if (version is long scheduleVersion) {
                    // 计时已到，但可能仍在等待播放器锁；暂停或手动切换后旧结果不再有效
                    var request = await SelectWallpaperAsync(previous: false, prepareToken, () => CanAdvance(scheduleVersion));
                    if (request == null && CanAdvance(scheduleVersion))
                        throw new InvalidOperationException("The wallpaper group has no available wallpapers.");
                    return request;
                }
                return await GetWallpaperAsync(prepareToken).WaitAsync(prepareToken);
            }, cancellation.Token);
            if (result == null) {
                // 布局切换等临时状态不应让已到期的计时反复立即唤醒
                if (!previous && (!version.HasValue || CanAdvance(version.Value))) SetInterval(IntervalSeconds);
                return false;
            }
            lock (_lifecycleLock) {
                if (StoppingToken.IsCancellationRequested) return false;
                RecordResult(result.Value);
            }
            return result.Value.IsFinished;
        }
        catch (OperationCanceledException) when (StoppingToken.IsCancellationRequested && !token.IsCancellationRequested) { return false; }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) {
            if (TryPauseAfterFailure(ex)) failure = ex;
            return false;
        }
        finally {
            if (entered) _advanceLock.Release();
            // 单次切换统一发布最终状态和错误，失败分支不再额外发送一次状态通知
            context.NotifyChanged(failure);
        }
    }

    // 调用方持有生命周期锁；手动下一张成功后保留暂停状态，并重新计算间隔
    private void RecordResult(WallpaperModeApplyResult result) {
        bool played = result.IsFinished || !result.WallpaperUid.Equals(_wallpaperUid, StringComparison.OrdinalIgnoreCase);
        _wallpaperUid = result.WallpaperUid;
        RecordSelection(result.WallpaperUid, played);
        if (result.IsFinished) RestartInterval();
        else { _paused = true; _failed = true; WakeSchedule(); }
    }

    private bool TryPauseAfterFailure(Exception error) {
        ArcLog.GetLogger<LoopMode>().Error(error);
        lock (_lifecycleLock) {
            if (StoppingToken.IsCancellationRequested) return false;
            _paused = true;
            _failed = true;
            WakeSchedule();
            return true;
        }
    }

    private IWallpaperPlayModeContext? _context;
    // 与选片锁相同，未创建等待句柄，待仍在收尾的操作退出后由 GC 回收
    private readonly SemaphoreSlim _advanceLock = new(1, 1);
    private string _wallpaperUid = string.Empty;
}
