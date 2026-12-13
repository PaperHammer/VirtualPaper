using System.Text.Json;
using System.Threading.Channels;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.Audio;

namespace VirtualPaper.Common.Runtime.PlayerWeb;

/// <summary>将已授权的音量与频段快照交给播放器，合并高频通知，不修改采集许可或壁纸配置</summary>
public sealed class SystemAudioPlaybackBridge : IDisposable {
    public SystemAudioPlaybackBridge(ISystemAudioSource audio, Func<CancellationToken, Task> refresh) {
        _audio = audio;
        _refresh = refresh;
        _token = _lifetime.Token;
        _completion = Task.Run(RunAsync);
    }

    /// <summary>在播放器线程实际执行时读取，避免排队期间的旧音量覆盖关闭后的状态</summary>
    public SystemAudioSnapshot CurrentSnapshot {
        get {
            var state = _audio.Current;
            bool enabled = Volatile.Read(ref _enabled) != 0 && Volatile.Read(ref _disposed) == 0 && state.Enabled;
            bool active = enabled && state.Status == SystemAudioCaptureStatus.Capturing;
            float peak = active && float.IsFinite(state.Peak) ? Math.Clamp(state.Peak, 0, 1) : 0;
            float rms = active && float.IsFinite(state.Rms) ? Math.Clamp(state.Rms, 0, 1) : 0;
            static float Level(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
            // 限定频段数量并复制，防止共享数组变化及无效值进入脚本
            float[]? spectrum = active && state.Features.IsAvailable && state.Features.Spectrum is { Count: AudioFeatures.SpectrumBandCount } bands
                ? bands.Select(Level).ToArray() : null;
            var features = active && state.Features.IsAvailable ? new AudioFeatures(Level(state.Features.Bass), Level(state.Features.Mid),
                Level(state.Features.Treble), Level(state.Features.Onset), state.Features.OnsetSequence, true, spectrum) : default;
            return new(enabled, enabled ? state.Status : SystemAudioCaptureStatus.Disabled, Peak: peak, Rms: rms, Revision: state.Revision, Features: features);
        }
    }

    public string CurrentScript {
        get {
            var state = CurrentSnapshot;
            string features = state.Features.IsAvailable ? "," + JsonSerializer.Serialize(state.Features, AudioFeaturesContext.Default.AudioFeatures) : string.Empty;
            return $"window.systemAudioChanged?.({JsonSerializer.Serialize(state.Peak)},{JsonSerializer.Serialize(state.Rms)}{features});";
        }
    }

    public void SetEnabled(bool enabled) {
        lock (_stateLock) {
            if (_disposed != 0) return;
            if ((_enabled != 0) == enabled) {
                if (enabled) _signals.Writer.TryWrite(0); // 页面重载后重新下发，不能等待下一次音量变化
                return;
            }
            _enabled = enabled ? 1 : 0;
            if (enabled) _audio.StateChanged += Audio_StateChanged;
            else _audio.StateChanged -= Audio_StateChanged;
            _signals.Writer.TryWrite(0); // 开关变化也需下发当前值或零值
        }
    }

    private void Audio_StateChanged(object? sender, EventArgs args) => _signals.Writer.TryWrite(0);

    private async Task RunAsync() {
        try {
            await foreach (var _ in _signals.Reader.ReadAllAsync(_token)) {
                try { await _refresh(_token).WaitAsync(_token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (_token.IsCancellationRequested) { throw; }
                catch (Exception ex) { ArcLog.GetLogger<SystemAudioPlaybackBridge>().Error(ex); }
            }
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
    }

    public void Dispose() {
        lock (_stateLock) {
            if (_disposed != 0) return;
            _disposed = 1;
            if (_enabled != 0) _audio.StateChanged -= Audio_StateChanged;
            _enabled = 0;
        }
        _lifetime.Cancel();
        _signals.Writer.TryComplete();
        _ = ReleaseAsync();
    }

    private async Task ReleaseAsync() {
        try { await _completion.ConfigureAwait(false); }
        finally { _lifetime.Dispose(); }
    }

    internal Task Completion => _completion;
    private readonly ISystemAudioSource _audio;
    private readonly Func<CancellationToken, Task> _refresh;
    private readonly Channel<byte> _signals = Channel.CreateBounded<byte>(new BoundedChannelOptions(1) {
        SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest,
    });
    private readonly Lock _stateLock = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _token;
    private readonly Task _completion;
    private int _enabled, _disposed;
}
