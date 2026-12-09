using VirtualPaper.Common.Runtime.Audio;

namespace VirtualPaper.Grpc.Client.Interfaces;

public interface ISystemAudioClient : IDisposable {
    SystemAudioSnapshot Current { get; }
    event EventHandler? StateChanged;
    Task<SystemAudioSnapshot> GetStateAsync(CancellationToken token = default);
    Task<SystemAudioSnapshot> SetEnabledAsync(bool enabled, CancellationToken token = default);
}
