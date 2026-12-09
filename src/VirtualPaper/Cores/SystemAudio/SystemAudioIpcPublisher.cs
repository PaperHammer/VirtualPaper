using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Utils.IPC;

namespace VirtualPaper.Cores.SystemAudio;

/// <summary>按播放器订阅下发音量，一次只等待一帧回执，慢进程不积压音量消息</summary>
internal sealed class SystemAudioIpcPublisher : IDisposable {
    public SystemAudioIpcPublisher(ISystemAudioSource audio, Action<IpcMessage> send) {
        _send = send;
        _bridge = new SystemAudioPlaybackBridge(audio, PublishAsync);
    }

    public void Handle(IpcMessage message) {
        lock (_stateLock) {
            if (_disposed) return;
            if (message is VirtualPaperAudioSubscription subscription && !string.IsNullOrWhiteSpace(subscription.SubscriptionId)) {
                if (subscription.Enabled) {
                    _subscriptionId = subscription.SubscriptionId;
                    _acknowledged?.TrySetResult();
                    _bridge.SetEnabled(true);
                }
                else if (subscription.SubscriptionId == _subscriptionId) {
                    _subscriptionId = null;
                    _acknowledged?.TrySetResult();
                    _bridge.SetEnabled(false);
                }
            }
            else if (message is VirtualPaperAudioAcknowledgement ack && ack.SubscriptionId == _pendingSubscriptionId && ack.RequestId == _pendingRequestId)
                _acknowledged?.TrySetResult();
        }
    }

    private Task PublishAsync(CancellationToken token) => Task.Run(async () => {
        VirtualPaperAudioState message;
        Task acknowledgement;
        lock (_stateLock) {
            if (_disposed || _subscriptionId == null) return;
            message = new() { SubscriptionId = _subscriptionId, RequestId = Guid.NewGuid().ToString("N"), State = _bridge.CurrentSnapshot };
            _pendingSubscriptionId = message.SubscriptionId;
            _pendingRequestId = message.RequestId;
            _acknowledged = new(TaskCreationOptions.RunContinuationsAsynchronously);
            acknowledgement = _acknowledged.Task;
        }
        token.ThrowIfCancellationRequested();
        _send(message);
        await acknowledgement.WaitAsync(token).ConfigureAwait(false);
    }, token);

    public void Dispose() {
        lock (_stateLock) {
            if (_disposed) return;
            _disposed = true;
            _subscriptionId = null;
            _acknowledged?.TrySetResult();
        }
        _bridge.Dispose();
    }

    private readonly Action<IpcMessage> _send;
    private readonly SystemAudioPlaybackBridge _bridge;
    private readonly Lock _stateLock = new();
    private string? _subscriptionId, _pendingSubscriptionId, _pendingRequestId;
    private TaskCompletionSource? _acknowledged;
    private bool _disposed;
}
