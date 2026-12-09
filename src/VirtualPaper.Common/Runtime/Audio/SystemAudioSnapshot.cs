namespace VirtualPaper.Common.Runtime.Audio;

public enum SystemAudioCaptureStatus {
    Disabled, Starting, Capturing, Silent, NoDevice, Blocked, Unavailable
}

/// <summary>只传递运行状态与归一化音量，不包含原始音频</summary>
public sealed record SystemAudioSnapshot(bool Enabled, SystemAudioCaptureStatus Status,
    string DeviceName = "", float Peak = 0, float Rms = 0, ulong Revision = 0);
