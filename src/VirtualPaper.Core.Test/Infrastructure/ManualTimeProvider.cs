namespace VirtualPaper.Core.Test.Infrastructure;

/// <summary>推进虚拟时间触发 Task.Delay，不让计时测试依赖真实等待</summary>
internal sealed class ManualTimeProvider : TimeProvider {
    public override DateTimeOffset GetUtcNow() { lock (_gate) return _now; }
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() { lock (_gate) return (_now - DateTimeOffset.UnixEpoch).Ticks; }
    public int ActiveTimers { get { lock (_gate) return _timers.Count(item => !item.Disposed && item.Due != DateTimeOffset.MaxValue); } }
    public DateTimeOffset? NextDue { get { lock (_gate) return _timers.Where(item => !item.Disposed && item.Due != DateTimeOffset.MaxValue)
        .Select(item => (DateTimeOffset?)item.Due).Min(); } }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
        var timer = new ManualTimer(this, callback, state);
        lock (_gate) { _timers.Add(timer); timer.Change(dueTime, period); }
        return timer;
    }

    public void Advance(TimeSpan amount) {
        DateTimeOffset target;
        lock (_gate) target = _now + amount;
        while (true) {
            ManualTimer? timer;
            lock (_gate) {
                timer = _timers.Where(item => !item.Disposed && item.Due <= target).OrderBy(item => item.Due).FirstOrDefault();
                if (timer == null) { _now = target; return; }
                _now = timer.Due;
                timer.Due = timer.Period == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : timer.Due + timer.Period;
            }
            timer.Callback(timer.State);
        }
    }

    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer {
        internal TimerCallback Callback { get; } = callback;
        internal object? State { get; } = state;
        internal DateTimeOffset Due { get; set; }
        internal TimeSpan Period { get; private set; }
        internal bool Disposed { get; private set; }
        public bool Change(TimeSpan dueTime, TimeSpan period) {
            lock (owner._gate) {
                if (Disposed) return false;
                Due = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : owner._now + dueTime;
                Period = period;
                return true;
            }
        }
        public void Dispose() { lock (owner._gate) { Disposed = true; owner._timers.Remove(this); } }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    private readonly object _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
}
