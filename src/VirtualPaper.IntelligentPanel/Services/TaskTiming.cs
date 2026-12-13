using System;
using System.Collections.Generic;

namespace VirtualPaper.IntelligentPanel.Services;

// 历史只匹配同类、同尺寸、同设备选择的图片任务，不保存路径或任务对象
internal readonly record struct TaskTimingKey(string Kind, bool UseGpu, uint SourceWidth, uint SourceHeight, uint TargetWidth, uint TargetHeight);

internal sealed class TaskTimeHistory(int capacity = 64) {
    internal static TaskTimeHistory Shared { get; } = new();

    internal double? GetSeconds(TaskTimingKey key) {
        lock (_sync) return _seconds.TryGetValue(key, out double seconds) ? seconds : null;
    }

    internal void Record(TaskTimingKey key, TimeSpan elapsed) {
        double seconds = elapsed.TotalSeconds;
        if (capacity <= 0 || !double.IsFinite(seconds) || seconds <= 0) return;
        lock (_sync) {
            if (_seconds.TryGetValue(key, out double previous)) {
                _seconds[key] = (previous + seconds) / 2;
                return;
            }
            if (_seconds.Count >= capacity) _seconds.Remove(_order.Dequeue());
            _seconds.Add(key, seconds);
            _order.Enqueue(key);
        }
    }

    private readonly System.Threading.Lock _sync = new();
    private readonly Dictionary<TaskTimingKey, double> _seconds = [];
    private readonly Queue<TaskTimingKey> _order = new();
}

/// <summary>按单调时钟记录实际耗时，根据历史或实际进度估算剩余时间，自身不创建计时器</summary>
internal sealed class TaskTiming(TimeProvider? clock = null, TaskTimeHistory? history = null) {
    internal void Start(TaskTimingKey? key) {
        lock (_sync) {
            if (_running) return;
            _key = key;
            _startedAt = _progressStartedAt = _clock.GetTimestamp();
            _started = _running = true;
            _lastProgress = _baselineProgress = 0;
            _hasProgressBaseline = false;
            _estimatedFinishSeconds = key is { } profile ? _history.GetSeconds(profile) : null;
        }
    }

    // 模型加载仍计入实际耗时，进度测速从真正开始增强时算起
    internal void BeginProgress() {
        lock (_sync) {
            if (!_running) return;
            _progressStartedAt = _clock.GetTimestamp();
            _lastProgress = _baselineProgress = 0;
            _hasProgressBaseline = false;
        }
    }

    internal void ReportProgress(double percent) {
        if (!double.IsFinite(percent) || percent < 0 || percent > 100) return;
        lock (_sync) {
            if (!_running || percent == _lastProgress) return;
            long now = _clock.GetTimestamp();
            if (percent < _lastProgress) {
                // 编码后端重试可能重新读取帧，不能继续沿用上一轮的速度
                _progressStartedAt = now;
                _lastProgress = _baselineProgress = percent;
                _hasProgressBaseline = true;
                _estimatedFinishSeconds = null;
                return;
            }
            _lastProgress = percent;
            if (!_hasProgressBaseline && percent < 100) {
                // 首帧包含解码器、编码器和推理会话的冷启动，只作基准，不放大为整段视频耗时
                _hasProgressBaseline = true;
                _progressStartedAt = now;
                _baselineProgress = percent;
                return;
            }
            double measuredSeconds = _clock.GetElapsedTime(_progressStartedAt, now).TotalSeconds;
            double remaining = measuredSeconds * (100 - percent) / (percent - _baselineProgress);
            _estimatedFinishSeconds = percent < 100 && measuredSeconds > 0 && double.IsFinite(remaining)
                && remaining < TimeSpan.MaxValue.TotalSeconds
                ? _clock.GetElapsedTime(_startedAt, now).TotalSeconds + remaining : null;
        }
    }

    internal void Stop(bool succeeded) {
        lock (_sync) {
            if (!_running) return;
            _stoppedAt = _clock.GetTimestamp();
            _running = false;
            if (succeeded && _key is { } key) _history.Record(key, Elapsed(_stoppedAt));
        }
    }

    internal (bool Started, TimeSpan Elapsed, TimeSpan? Remaining) Snapshot() {
        lock (_sync) {
            if (!_started) return (false, TimeSpan.Zero, null);
            var elapsed = Elapsed(_running ? _clock.GetTimestamp() : _stoppedAt);
            double remaining = (_estimatedFinishSeconds ?? 0) - elapsed.TotalSeconds;
            // 估计过期或数据不足时重新显示估算中，不能长期卡在“剩余 0 秒”
            return (true, elapsed, _running && remaining > 0 && remaining < TimeSpan.MaxValue.TotalSeconds
                ? TimeSpan.FromSeconds(remaining) : null);
        }
    }

    private TimeSpan Elapsed(long end) {
        var elapsed = _clock.GetElapsedTime(_startedAt, end);
        return elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
    }

    private readonly System.Threading.Lock _sync = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly TaskTimeHistory _history = history ?? TaskTimeHistory.Shared;
    private TaskTimingKey? _key;
    private long _startedAt, _stoppedAt, _progressStartedAt;
    private bool _started, _running, _hasProgressBaseline;
    private double _lastProgress, _baselineProgress;
    private double? _estimatedFinishSeconds;
}
