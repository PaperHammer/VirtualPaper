using System.Text.Json.Serialization;

namespace VirtualPaper.Common.Runtime.Audio;

public enum SystemAudioCaptureStatus {
    Disabled, Starting, Capturing, Silent, NoDevice, Blocked, Unavailable
}

/// <summary>只传递运行状态与归一化音量，不包含原始音频</summary>
public sealed record SystemAudioSnapshot(bool Enabled, SystemAudioCaptureStatus Status,
    string DeviceName = "", float Peak = 0, float Rms = 0, ulong Revision = 0, AudioFeatures Features = default);

/// <summary>三个频段的归一化能量及短时起音强度；序号只用于判断新瞬态，不代表节拍或 BPM</summary>
public readonly record struct AudioFeatures(float Bass = 0, float Mid = 0, float Treble = 0,
    float Onset = 0, uint OnsetSequence = 0, bool IsAvailable = false);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AudioFeatures))]
public partial class AudioFeaturesContext : JsonSerializerContext { }
