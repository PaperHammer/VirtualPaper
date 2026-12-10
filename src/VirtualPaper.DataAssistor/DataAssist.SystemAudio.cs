using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Grpc.Service.SystemAudio;

namespace VirtualPaper.DataAssistor;

public static partial class DataAssist {
    public static Grpc_SystemAudioState SystemAudioToGrpc(SystemAudioSnapshot value) => new() {
        Enabled = value.Enabled, Status = (int)value.Status, DeviceName = value.DeviceName,
        Peak = value.Peak, Rms = value.Rms, Revision = value.Revision,
        Bass = value.Features.Bass, Mid = value.Features.Mid, Treble = value.Features.Treble,
        Onset = value.Features.Onset, OnsetSequence = value.Features.OnsetSequence, FeaturesAvailable = value.Features.IsAvailable,
        Spectrum = { value.Features.Spectrum is { Count: AudioFeatures.SpectrumBandCount } bands ? bands : [] }
    };

    public static SystemAudioSnapshot GrpcToSystemAudio(Grpc_SystemAudioState value) => new(value.Enabled,
        Enum.IsDefined((SystemAudioCaptureStatus)value.Status) ? (SystemAudioCaptureStatus)value.Status : SystemAudioCaptureStatus.Unavailable,
        value.DeviceName, value.Peak, value.Rms, value.Revision,
        new(value.Bass, value.Mid, value.Treble, value.Onset, value.OnsetSequence, value.FeaturesAvailable,
            value.Spectrum.Count == AudioFeatures.SpectrumBandCount ? value.Spectrum.ToArray() : null));
}
