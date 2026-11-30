using VirtualPaper.Models.Cores;

namespace VirtualPaper.Cores.WpControl.PlayModes;

public sealed partial class LoopMode {
    public string GroupId { get; }
    public int IntervalSeconds { get { lock (_lifecycleLock) return _intervalSeconds; } }
    public bool IsPaused { get { lock (_lifecycleLock) return _paused; } }
    public bool HasError { get { lock (_lifecycleLock) return _failed; } }

    public void SetInterval(int seconds) {
        WallpaperLoopState.ValidateInterval(seconds);
        lock (_lifecycleLock) { _intervalSeconds = seconds; WakeSchedule(); }
        _context?.NotifyChanged();
    }

    public bool SetPaused(bool paused) {
        lock (_lifecycleLock) {
            if (_context == null || StoppingToken.IsCancellationRequested) return false;
            _paused = paused; _failed = false; WakeSchedule();
        }
        _context?.NotifyChanged();
        return true;
    }

    private void RestartInterval() {
        lock (_lifecycleLock) { _failed = false; WakeSchedule(); }
    }

    private bool CanAdvance(long version) {
        lock (_lifecycleLock) return !_paused && !_policyPaused && _context?.IsPlaybackPaused != true
            && !_disposed && !StoppingToken.IsCancellationRequested && _scheduleVersion == version;
    }

    private async Task<long> WaitForNextAsync(CancellationToken token) {
        using var waitCancellation = CancellationTokenSource.CreateLinkedTokenSource(token, StoppingToken);
        while (true) {
            waitCancellation.Token.ThrowIfCancellationRequested();
            Task scheduleChangedTask;
            bool isPaused;
            DateTimeOffset nextSwitchAt;
            long scheduleVersion;

            lock (_lifecycleLock) {
                scheduleChangedTask = _scheduleChanged.Task;
                isPaused = _paused || _policyPaused;
                nextSwitchAt = _nextSwitchAt;
                scheduleVersion = _scheduleVersion;
            }
            // 暂停时等待外部唤醒；轮次变更时重新计算下一轮切换时间
            if (isPaused) { await scheduleChangedTask.WaitAsync(waitCancellation.Token); continue; }
            // 每次变更都取消旧计时；暂停、手动切换和继续后不会补执行过期切换
            using var timerCancellation = CancellationTokenSource.CreateLinkedTokenSource(waitCancellation.Token);
            try {
                var timeUntilSwitch = nextSwitchAt - _timeProvider.GetUtcNow();
                var switchDelay = Task.Delay(timeUntilSwitch > TimeSpan.Zero ? timeUntilSwitch : TimeSpan.Zero, _timeProvider, timerCancellation.Token);
                var completedTask = await Task.WhenAny(switchDelay, scheduleChangedTask).WaitAsync(waitCancellation.Token);
                if (completedTask == switchDelay) { await switchDelay; return scheduleVersion; }
            }
            // Dispose 只解除令牌关联；等待被取消时也必须显式取消底层计时器
            finally { timerCancellation.Cancel(); }
        }
    }

    private void WakeSchedule() {
        var previous = _scheduleChanged;
        _scheduleChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // 仅作为计时轮次标识，允许回绕
        _scheduleVersion = unchecked(_scheduleVersion + 1);
        _nextSwitchAt = _timeProvider.GetUtcNow().AddSeconds(_intervalSeconds);
        previous.TrySetResult();
    }

    private readonly TimeProvider _timeProvider;
    private TaskCompletionSource _scheduleChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _intervalSeconds = WallpaperLoopState.DefaultIntervalSeconds;
    private long _scheduleVersion;
    private DateTimeOffset _nextSwitchAt;
    private bool _paused, _policyPaused, _failed;
}
