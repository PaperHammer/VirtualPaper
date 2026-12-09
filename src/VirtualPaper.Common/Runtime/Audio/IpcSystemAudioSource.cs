using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.IPC;

namespace VirtualPaper.Common.Runtime.Audio;

/// <summary>通过现有播放器 IPC 接收音量；首个消费者订阅、最后一个退出时取消，不修改采集许可</summary>
public sealed class IpcSystemAudioSource(Action<IpcMessage> send) : ISystemAudioSource {
    public SystemAudioSnapshot Current => Volatile.Read(ref _current);
    public event EventHandler? StateChanged {
        add {
            VirtualPaperAudioSubscription? request = null;
            lock (_stateLock) {
                if (_disposed || value == null) return;
                if (_handlers == null) {
                    _subscriptionId = Guid.NewGuid().ToString("N");
                    _current = new(false, SystemAudioCaptureStatus.Starting);
                    request = new() { SubscriptionId = _subscriptionId, Enabled = true };
                }
                _handlers += value;
            }
            if (request != null) SendSubscription(request);
        }
        remove {
            VirtualPaperAudioSubscription? request = null;
            lock (_stateLock) {
                _handlers -= value;
                if (_handlers == null && _subscriptionId != null) {
                    request = new() { SubscriptionId = _subscriptionId, Enabled = false };
                    _subscriptionId = null;
                    _current = new(false, SystemAudioCaptureStatus.Disabled);
                }
            }
            if (request != null) SendSubscription(request);
        }
    }

    /// <summary>在 IPC 读取线程接收并回执，窗口繁忙时仍可合并状态，不等待渲染</summary>
    public void Accept(VirtualPaperAudioState message) {
        EventHandler? handlers = null;
        lock (_stateLock) {
            // 重新订阅使用新标识，旧会话排队中的音量不能恢复到新会话
            if (!_disposed && _subscriptionId != null && message.SubscriptionId == _subscriptionId && message.State != null) {
                _current = message.State;
                handlers = _handlers;
            }
        }
        if (handlers != null) {
            foreach (EventHandler handler in handlers.GetInvocationList()) {
                try { handler(this, EventArgs.Empty); }
                catch (Exception ex) { ArcLog.GetLogger<IpcSystemAudioSource>().Error(ex); }
            }
        }
        // 过期数据也需回执，让 Core 结束旧帧等待；它不会被用于当前播放
        Send(new VirtualPaperAudioAcknowledgement { SubscriptionId = message.SubscriptionId, RequestId = message.RequestId });
    }

    private void Send(IpcMessage message) {
        try { send(message); }
        catch (Exception ex) { ArcLog.GetLogger<IpcSystemAudioSource>().Warn($"Audio IPC is unavailable: {ex.Message}"); }
    }

    private void SendSubscription(VirtualPaperAudioSubscription request) {
        lock (_subscriptionWriteLock) {
            lock (_stateLock) {
                if (request.Enabled && (_disposed || request.SubscriptionId != _subscriptionId)) return;
            }
            Send(request);
        }
    }

    public void Dispose() {
        VirtualPaperAudioSubscription? request = null;
        lock (_stateLock) {
            if (_disposed) return;
            _disposed = true;
            if (_subscriptionId != null) request = new() { SubscriptionId = _subscriptionId, Enabled = false };
            _subscriptionId = null;
            _handlers = null;
            _current = new(false, SystemAudioCaptureStatus.Disabled);
        }
        if (request != null) SendSubscription(request);
    }

    private readonly Lock _stateLock = new();
    private readonly Lock _subscriptionWriteLock = new();
    private SystemAudioSnapshot _current = new(false, SystemAudioCaptureStatus.Disabled);
    private string? _subscriptionId;
    private EventHandler? _handlers;
    private bool _disposed;
}
