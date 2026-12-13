using System.Text.Json.Serialization;

namespace VirtualPaper.Common.Runtime.Audio;

public enum SystemAudioCaptureStatus {
    Disabled, Starting, Capturing, Silent, NoDevice, Blocked, Unavailable
}

/// <summary>只传递运行状态与归一化音量、频段，不包含原始音频</summary>
public sealed record SystemAudioSnapshot(bool Enabled, SystemAudioCaptureStatus Status,
    string DeviceName = "", float Peak = 0, float Rms = 0, ulong Revision = 0, AudioFeatures Features = default);

/// <summary>归一化频段与起音强度；Spectrum 是独立快照，按低频到高频排列，不含原始音频</summary>
public readonly record struct AudioFeatures(float Bass = 0, float Mid = 0, float Treble = 0,
    float Onset = 0, uint OnsetSequence = 0, bool IsAvailable = false, IReadOnlyList<float>? Spectrum = null) {
    public const int SpectrumBandCount = 32;
    public const double SpectrumMinFrequency = 20;
    public const double SpectrumMaxFrequency = 12000;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AudioFeatures))]
public partial class AudioFeaturesContext : JsonSerializerContext { }
