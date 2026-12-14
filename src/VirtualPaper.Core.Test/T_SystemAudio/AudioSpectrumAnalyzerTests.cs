using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.Wave;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Cores.SystemAudio;
using VirtualPaper.DataAssistor;
using VirtualPaper.Grpc.Service.SystemAudio;

namespace VirtualPaper.Core.Test.T_SystemAudio;

[TestClass]
public partial class AudioSpectrumAnalyzerTests {
    [TestMethod]
    [DataRow(48000, 100, 0)]
    [DataRow(48000, 1000, 1)]
    [DataRow(48000, 6000, 2)]
    [DataRow(44100, 100, 0)]
    [DataRow(96000, 6000, 2)]
    [DataRow(8000, 3000, 2)]
    public void EqualVolumeTones_AreSeparatedByFrequency(int sampleRate, int frequency, int band) {
        var analyzer = new AudioSpectrumAnalyzer(sampleRate, 1);
        var data = Tone(sampleRate, frequency, 1);
        AudioLevelAnalyzer.Read(data, WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1), analyzer);
        var value = analyzer.Current;
        Assert.IsTrue(value.IsAvailable);
        float[] levels = [value.Bass, value.Mid, value.Treble];
        Assert.IsGreaterThan(.3f, levels[band]);
        for (int i = 0; i < levels.Length; i++) if (i != band) Assert.IsLessThan(levels[band] * .15f, levels[i]);
    }

    [TestMethod]
    public void OppositeStereoChannels_DoNotCancel_AndChunkingPreservesResults() {
        var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        byte[] data = Tone(48000, 1000, 2, opposite: true);
        var complete = new AudioSpectrumAnalyzer(48000, 2);
        var chunked = new AudioSpectrumAnalyzer(48000, 2);
        AudioLevelAnalyzer.Read(data, format, complete);
        for (int offset = 0; offset < data.Length; offset += 37 * 8)
            AudioLevelAnalyzer.Read(data.AsSpan(offset, Math.Min(37 * 8, data.Length - offset)), format, chunked);
        Assert.IsGreaterThan(.3f, complete.Current.Mid);
        Assert.AreEqual(complete.Current, chunked.Current);
    }

    [TestMethod]
    public void SustainedTone_DoesNotRepeatedlyTrigger_AndResetClearsSignalHistory() {
        var analyzer = new AudioSpectrumAnalyzer(48000, 1);
        var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 1);
        byte[] data = Tone(48000, 1000, 1);
        AudioLevelAnalyzer.Read(data, format, analyzer);
        uint first = analyzer.Current.OnsetSequence;
        Assert.IsGreaterThan(0u, first);
        AudioLevelAnalyzer.Read(data, format, analyzer);
        Assert.AreEqual(first, analyzer.Current.OnsetSequence);
        Assert.IsLessThan(.02f, analyzer.Current.Onset);
        analyzer.Reset();
        Assert.IsFalse(analyzer.Current.IsAvailable);
        Assert.AreEqual(0f, analyzer.Current.Mid);
        Assert.AreEqual(0f, analyzer.Current.Onset);
        AudioLevelAnalyzer.Read(new byte[data.Length], format, analyzer);
        Assert.AreEqual(0f, analyzer.Current.Bass + analyzer.Current.Mid + analyzer.Current.Treble);
        Assert.AreEqual(first, analyzer.Current.OnsetSequence);
        AudioLevelAnalyzer.Read(data.AsSpan(0, AudioSpectrumAnalyzer.WindowSize * 4), format, analyzer);
        Assert.IsGreaterThan(first, analyzer.Current.OnsetSequence);
        Assert.IsGreaterThan(.15f, analyzer.Current.Onset);
    }

    [TestMethod]
    [DataRow(1, false)]
    [DataRow(2, false)]
    [DataRow(2, true)]
    [DataRow(8, true)]
    public void ToneRms_IsCalibrated_AndDoesNotGrowWithChannelCount(int channels, bool opposite) {
        var analyzer = new AudioSpectrumAnalyzer(48000, channels);
        AudioLevelAnalyzer.Read(Tone(48000, 1000, channels, opposite),
            WaveFormat.CreateIeeeFloatWaveFormat(48000, channels), analyzer);
        // 纯正弦 RMS 为峰值 / √2；固定数值作为独立预期，不能遗漏镜像功率或重复累加声道
        float expected = (float)(.3 / Math.Sqrt(2) * 2.2);
        Assert.AreEqual(expected, analyzer.Current.Mid, .002f);
    }

    [TestMethod]
    public void OnsetSequenceWrap_DoesNotBypassTheCooldown() {
        var analyzer = new AudioSpectrumAnalyzer(48000, 1);
        // 直接模拟回绕边界，不必实际产生数十亿个瞬态
        typeof(AudioSpectrumAnalyzer).GetField("_sequence", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(analyzer, uint.MaxValue);
        var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 1);
        AudioLevelAnalyzer.Read(Tone(48000, 1000, 1).AsSpan(0, AudioSpectrumAnalyzer.WindowSize * 4), format, analyzer);
        Assert.AreEqual(0u, analyzer.Current.OnsetSequence);
        Assert.IsGreaterThan(.15f, analyzer.Current.Onset);
        AudioLevelAnalyzer.Read(Tone(48000, 6000, 1).AsSpan(0, AudioSpectrumAnalyzer.WindowSize / 2 * 4), format, analyzer);
        Assert.AreEqual(0u, analyzer.Current.OnsetSequence, "回绕后仍处于 120ms 冷却内，不能再次触发");
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(8)]
    public void Processing_ReusesBuffers_AndHasNoAllocatingCalls(int channels) {
        var analyzer = new AudioSpectrumAnalyzer(48000, channels);
        var samples = new float[48000 * channels];
        for (int i = 0; i < samples.Length; i++) samples[i] = (float)Math.Sin(i / channels * .1) * .3f;
        var buffers = CaptureBuffers(analyzer);
        Assert.IsNotEmpty(buffers);
        for (int pass = 0; pass < 3; pass++) {
            foreach (float sample in samples) analyzer.AddSample(sample);
            Assert.IsTrue(analyzer.Current.IsAvailable);
            AssertSameBuffers();
            analyzer.Reset();
            AssertSameBuffers();
        }
        AssertAllocationFree(typeof(AudioSpectrumAnalyzer).GetMethod(nameof(AudioSpectrumAnalyzer.AddSample))!);

        void AssertSameBuffers() {
            var current = CaptureBuffers(analyzer);
            CollectionAssert.AreEquivalent(buffers.Keys.ToArray(), current.Keys.ToArray());
            foreach (var pair in buffers) Assert.AreSame(pair.Value, current[pair.Key], $"Buffer was replaced: {pair.Key}");
        }
    }

    [TestMethod]
    [DataRow(48000, 100)]
    [DataRow(48000, 1000)]
    [DataRow(48000, 6000)]
    [DataRow(44100, 1000)]
    [DataRow(8000, 3000)]
    public void Spectrum_UsesOrderedLogBands_AndPreservesToneEnergy(int sampleRate, int frequency) {
        var analyzer = new AudioSpectrumAnalyzer(sampleRate, 2);
        AudioLevelAnalyzer.Read(Tone(sampleRate, frequency, 2, opposite: true),
            WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2), analyzer);
        float[] bands = analyzer.GetSpectrum();
        Assert.HasCount(AudioFeatures.SpectrumBandCount, bands);
        Assert.IsTrue(bands.All(value => float.IsFinite(value) && value is >= 0 and <= 1));
        int peak = Array.IndexOf(bands, bands.Max());
        int expected = (int)(32 * Math.Log(frequency / 20d) / Math.Log(12000d / 20));
        Assert.IsLessThanOrEqualTo(1, Math.Abs(peak - expected));
        Assert.AreEqual(Math.Pow(.3 / Math.Sqrt(2) * 2.2, 2), bands.Sum(value => value * (double)value), .002);
        if (sampleRate == 8000) Assert.IsTrue(bands.Skip(28).All(value => value == 0));
    }

    [TestMethod]
    public void SpectrumSnapshots_DoNotChangeWhenAnalysisContinuesOrResets() {
        var analyzer = new AudioSpectrumAnalyzer(48000, 1);
        var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 1);
        AudioLevelAnalyzer.Read(Tone(48000, 1000, 1), format, analyzer);
        float[] snapshot = analyzer.GetSpectrum(), expected = (float[])snapshot.Clone();
        AudioLevelAnalyzer.Read(Tone(48000, 6000, 1), format, analyzer);
        CollectionAssert.AreEqual(expected, snapshot);
        CollectionAssert.AreNotEqual(snapshot, analyzer.GetSpectrum());
        analyzer.Reset();
        CollectionAssert.AreEqual(expected, snapshot);
        Assert.IsTrue(analyzer.GetSpectrum().All(value => value == 0));
    }

    [TestMethod]
    public void Spectrum_RoundTripsWithoutSharingBuffers_AndRejectsIncompleteWireBands() {
        float[] bands = Enumerable.Range(0, 32).Select(i => i / 31f).ToArray();
        var state = new SystemAudioSnapshot(true, SystemAudioCaptureStatus.Capturing,
            Features: new(IsAvailable: true, Spectrum: bands));
        var wire = DataAssist.SystemAudioToGrpc(state);
        var rpc = DataAssist.GrpcToSystemAudio(wire);
        var rpcBands = rpc.Features.Spectrum!;
        CollectionAssert.AreEqual(bands, rpcBands.ToArray());
        bands[0] = .8f;
        Assert.AreEqual(0f, rpcBands[0]);
        IpcMessage message = new VirtualPaperAudioState { State = state };
        var ipc = (VirtualPaperAudioState)JsonSerializer.Deserialize(
            JsonSerializer.Serialize(message, IpcMessageContext.Default.IpcMessage), IpcMessageContext.Default.IpcMessage)!;
        CollectionAssert.AreEqual(bands, ipc.State.Features.Spectrum!.ToArray());
        wire.Spectrum.RemoveAt(0);
        Assert.IsNull(DataAssist.GrpcToSystemAudio(wire).Features.Spectrum);
        Assert.IsNull(DataAssist.GrpcToSystemAudio(new Grpc_SystemAudioState()).Features.Spectrum);
        var oversized = state with { Features = new(IsAvailable: true, Spectrum: new float[33]) };
        Assert.HasCount(0, DataAssist.SystemAudioToGrpc(oversized).Spectrum);
    }

    [TestMethod]
    public void Features_RoundTripThroughRpcAndIpc_AndOldMessagesHaveNoSpectrum() {
        var state = new SystemAudioSnapshot(true, SystemAudioCaptureStatus.Capturing, Peak: .5f, Rms: .2f,
            Features: new(.6f, .4f, .2f, .8f, uint.MaxValue, true));
        var wire = DataAssist.SystemAudioToGrpc(state);
        Assert.AreEqual(state, DataAssist.GrpcToSystemAudio(wire));
        Assert.IsFalse(DataAssist.GrpcToSystemAudio(new Grpc_SystemAudioState { Enabled = true }).Features.IsAvailable);
        IpcMessage message = new VirtualPaperAudioState { State = state };
        var restored = (VirtualPaperAudioState)JsonSerializer.Deserialize(
            JsonSerializer.Serialize(message, IpcMessageContext.Default.IpcMessage), IpcMessageContext.Default.IpcMessage)!;
        Assert.AreEqual(state, restored.State);
    }

    private static byte[] Tone(int sampleRate, int frequency, int channels, bool opposite = false) {
        var samples = new float[sampleRate * channels];
        for (int frame = 0; frame < sampleRate; frame++)
            for (int channel = 0; channel < channels; channel++)
                samples[frame * channels + channel] = (float)Math.Sin(frame * (2 * Math.PI * frequency / sampleRate)) * .3f
                    * (opposite && channel % 2 == 1 ? -1 : 1);
        return MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
    }
}
