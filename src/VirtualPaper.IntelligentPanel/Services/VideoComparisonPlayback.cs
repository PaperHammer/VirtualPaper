using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace VirtualPaper.IntelligentPanel.Services;

/// <summary>两路视频共用系统时间轴，按时间同步播放、暂停与跳转，仅结果视频输出音频</summary>
internal sealed class VideoComparisonPlayback : IDisposable {
    internal VideoComparisonPlayback() {
        // 外部时间轴与系统媒体命令管理不能同时接管同一个播放器
        SourcePlayer.CommandManager.IsEnabled = ResultPlayer.CommandManager.IsEnabled = false;
        SourcePlayer.IsMuted = true;
        SourcePlayer.TimelineController = ResultPlayer.TimelineController = _timeline;
        SourcePlayer.MediaOpened += SourceOpened;
        ResultPlayer.MediaOpened += ResultOpened;
        SourcePlayer.MediaFailed += MediaFailed;
        ResultPlayer.MediaFailed += MediaFailed;
        _timeline.PositionChanged += TimelineChanged;
        _timeline.StateChanged += TimelineChanged;
        _timeline.Failed += TimelineFailed;
        _token = _lifetime.Token;
    }

    internal MediaPlayer SourcePlayer { get; } = new() { AutoPlay = false };
    internal MediaPlayer ResultPlayer { get; } = new() { AutoPlay = false };
    internal event EventHandler? Changed;
    internal bool IsReady { get; private set; }
    internal string? Error { get; private set; }
    internal TimeSpan Duration { get; private set; }
    internal TimeSpan Position { get { lock (_sync) return _disposed ? TimeSpan.Zero : _timeline.Position; } }
    internal bool IsPlaying { get { lock (_sync) return !_disposed && _timeline.State == MediaTimelineControllerState.Running; } }

    internal async Task OpenAsync(string sourcePath, string resultPath, CancellationToken token = default) {
        using var loading = CancellationTokenSource.CreateLinkedTokenSource(token, _token);
        loading.Token.ThrowIfCancellationRequested();
        lock (_sync) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_source != null) throw new InvalidOperationException("The comparison is already open.");
            _source = MediaSource.CreateFromUri(new Uri(Path.GetFullPath(sourcePath)));
            _result = MediaSource.CreateFromUri(new Uri(Path.GetFullPath(resultPath)));
            SourcePlayer.Source = _source;
            ResultPlayer.Source = _result;
        }
        await Task.WhenAll(_sourceOpened.Task, _resultOpened.Task).WaitAsync(TimeSpan.FromSeconds(20), loading.Token);
        loading.Token.ThrowIfCancellationRequested();
        lock (_sync) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (Error != null) throw new InvalidOperationException(Error);
            // 编码舍入可能产生不足一帧的时长差，比较使用两路共同的可播放区间
            Duration = TimeSpan.FromTicks(Math.Min(SourcePlayer.PlaybackSession.NaturalDuration.Ticks,
                ResultPlayer.PlaybackSession.NaturalDuration.Ticks));
            if (Duration <= TimeSpan.Zero) throw new InvalidDataException("The video comparison has no playable duration.");
            _timeline.Duration = Duration;
            _timeline.IsLoopingEnabled = true;
            IsReady = true;
            _timeline.Start();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void TogglePlayback() {
        lock (_sync) {
            if (_disposed || !IsReady || Error != null) return;
            if (_timeline.State == MediaTimelineControllerState.Running) _timeline.Pause();
            else _timeline.Resume();
        }
    }

    internal void Seek(TimeSpan position) {
        lock (_sync) {
            if (!_disposed && IsReady && Error == null)
                _timeline.Position = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, Duration.Ticks));
        }
    }

    internal void SetResultAudio(bool enabled) {
        lock (_sync) { if (!_disposed) ResultPlayer.IsMuted = !enabled; }
    }

    private void SourceOpened(MediaPlayer sender, object args) => _sourceOpened.TrySetResult();
    private void ResultOpened(MediaPlayer sender, object args) => _resultOpened.TrySetResult();
    private void TimelineChanged(MediaTimelineController sender, object args) => Changed?.Invoke(this, EventArgs.Empty);
    private void MediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args) => Fail(args.ErrorMessage);
    private void TimelineFailed(MediaTimelineController sender, MediaTimelineControllerFailedEventArgs args) => Fail("The comparison timeline failed.");

    private void Fail(string message) {
        lock (_sync) {
            if (_disposed) return;
            Error = message;
            _timeline.Pause();
            // 失败也唤醒加载等待，由 OpenAsync 或界面显示可读的统一错误
            _sourceOpened.TrySetResult(); _resultOpened.TrySetResult();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() {
        lock (_sync) {
            if (_disposed) return;
            _disposed = true;
            IsReady = false;
        }
        // 不跨原生关闭操作持锁，迟到事件先检查 disposed，不能重新启动播放
        _lifetime.Cancel();
        _timeline.PositionChanged -= TimelineChanged;
        _timeline.StateChanged -= TimelineChanged;
        _timeline.Failed -= TimelineFailed;
        SourcePlayer.MediaOpened -= SourceOpened; ResultPlayer.MediaOpened -= ResultOpened;
        SourcePlayer.MediaFailed -= MediaFailed; ResultPlayer.MediaFailed -= MediaFailed;
        _timeline.Pause();
        SourcePlayer.Source = ResultPlayer.Source = null;
        SourcePlayer.TimelineController = ResultPlayer.TimelineController = null;
        _source?.Dispose(); _result?.Dispose();
        SourcePlayer.Dispose(); ResultPlayer.Dispose();
        Changed = null;
        _lifetime.Dispose();
    }

    private readonly object _sync = new();
    private readonly MediaTimelineController _timeline = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _token;
    private readonly TaskCompletionSource _sourceOpened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _resultOpened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private MediaSource? _source, _result;
    private bool _disposed;
}
