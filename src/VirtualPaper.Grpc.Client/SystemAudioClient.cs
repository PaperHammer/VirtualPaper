using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using GrpcDotNetNamedPipes;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.DataAssistor;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Grpc.Service.SystemAudio;

namespace VirtualPaper.Grpc.Client;

public sealed class SystemAudioClient : ISystemAudioClient {
    public event EventHandler? StateChanged;
    public SystemAudioSnapshot Current => Volatile.Read(ref _current);

    public SystemAudioClient() : this(new NamedPipeChannel(".", Constants.CoreField.GrpcPipeServerName)) { }
    internal SystemAudioClient(NamedPipeChannel channel) {
        _client = new(channel);
        var token = _lifetime.Token;
        _subscription = Task.Run(() => SubscribeAsync(token));
    }

    public async Task<SystemAudioSnapshot> GetStateAsync(CancellationToken token = default) {
        Apply(DataAssist.GrpcToSystemAudio(await _client.GetStateAsync(new Empty(), cancellationToken: token)));
        return Current;
    }

    public async Task<SystemAudioSnapshot> SetEnabledAsync(bool enabled, CancellationToken token = default) {
        Apply(DataAssist.GrpcToSystemAudio(await _client.SetEnabledAsync(new() { Enabled = enabled }, cancellationToken: token)));
        return Current;
    }

    private async Task SubscribeAsync(CancellationToken token) {
        while (!token.IsCancellationRequested) {
            try {
                using var call = _client.SubscribeState(new Empty(), cancellationToken: token);
                while (await call.ResponseStream.ReadNextAsync(token).ConfigureAwait(false))
                    Apply(DataAssist.GrpcToSystemAudio(call.ResponseStream.Current));
            }
            catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or RpcException) { return; }
            catch (Exception ex) {
                lock (_stateLock) {
                    if (_disposed) return;
                    _current = _current with { Status = SystemAudioCaptureStatus.Unavailable, Peak = 0, Rms = 0 };
                }
                NotifyChanged();
                ArcLog.GetLogger<SystemAudioClient>().Warn($"System audio status stream disconnected: {ex.Message}");
            }
            try { await Task.Delay(1000, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private void Apply(SystemAudioSnapshot incoming) {
        lock (_stateLock) {
            if (_disposed || unchecked((long)(incoming.Revision - _current.Revision)) < 0) return;
            if (incoming == _current) return;
            _current = incoming;
        }
        NotifyChanged();
    }

    private void NotifyChanged() {
        if (StateChanged is not { } handlers) return;
        foreach (EventHandler handler in handlers.GetInvocationList().Cast<EventHandler>()) {
            try { handler(this, EventArgs.Empty); }
            catch (Exception ex) { ArcLog.GetLogger<SystemAudioClient>().Error(ex); }
        }
    }

    public void Dispose() {
        lock (_stateLock) { if (_disposed) return; _disposed = true; }
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private readonly Grpc_SystemAudioService.Grpc_SystemAudioServiceClient _client;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _subscription;
    private readonly Lock _stateLock = new();
    private SystemAudioSnapshot _current = new(false, SystemAudioCaptureStatus.Unavailable);
    private bool _disposed;
}
