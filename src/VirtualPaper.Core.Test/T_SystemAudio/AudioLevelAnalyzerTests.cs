using System.Buffers.Binary;
using NAudio.Wave;
using NAudio.CoreAudioApi;
using VirtualPaper.Cores.SystemAudio;

namespace VirtualPaper.Core.Test.T_SystemAudio;

[TestClass]
public class AudioLevelAnalyzerTests {
    [TestMethod]
    public void FloatSamples_ClampNonFiniteAndOutOfRange_WithoutKeepingTheInputBuffer() {
        var samples = new[] { float.NaN, float.PositiveInfinity, 2f, -.5f };
        byte[] buffer = new byte[samples.Length * sizeof(float)];
        Buffer.BlockCopy(samples, 0, buffer, 0, buffer.Length);
        var levels = AudioLevelAnalyzer.Read(buffer, WaveFormat.CreateIeeeFloatWaveFormat(48000, 2));
        Assert.AreEqual(1f, levels.Peak);
        Assert.AreEqual((float)Math.Sqrt(1.25 / 4), levels.Rms, .000001f);
        Array.Clear(buffer);
        Assert.AreEqual(1f, levels.Peak);
    }

    [TestMethod]
    [DataRow(8)]
    [DataRow(16)]
    [DataRow(24)]
    [DataRow(32)]
    public void IntegerPcm_FullNegativeScale_NormalizesToOne(int bits) {
        byte[] negativeOne = new byte[bits / 8];
        if (bits != 8) negativeOne[^1] = 128;
        var levels = AudioLevelAnalyzer.Read(negativeOne, new WaveFormat(48000, bits, 1));
        Assert.AreEqual(1f, levels.Peak);
        Assert.AreEqual(1f, levels.Rms);
    }

    [TestMethod]
    public void EmptySilenceAndIncompleteSamples_AreFiniteAndSafe() {
        var format = new WaveFormat(48000, 16, 2);
        Assert.AreEqual(new AudioLevels(0, 0), AudioLevelAnalyzer.Read([], format));
        Assert.AreEqual(new AudioLevels(0, 0), AudioLevelAnalyzer.Read(new byte[5], format));
        Assert.ThrowsExactly<NotSupportedException>(() => AudioLevelAnalyzer.Read([], new WaveFormat(48000, 12, 1)));
    }

    [TestMethod]
    [DataRow(16)]
    [DataRow(32)]
    public void ExtensiblePcmAndFloat_UseTheSubtype_AndCombineChannels(int bits) {
        var format = new WaveFormatExtensible(48000, bits, 2);
        Assert.AreEqual(WaveFormatEncoding.Extensible, format.Encoding);
        var buffer = new byte[2 * (bits / 8) + 1];
        if (bits == 16) {
            BinaryPrimitives.WriteInt16LittleEndian(buffer, 16384);
            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(2), -8192);
        }
        else {
            BinaryPrimitives.WriteSingleLittleEndian(buffer, .5f);
            BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(4), -.25f);
        }
        buffer[^1] = 255; // 不完整的尾部字节不能参与音量统计

        var levels = AudioLevelAnalyzer.Read(buffer, format);

        Assert.AreEqual(.5f, levels.Peak);
        Assert.AreEqual((float)Math.Sqrt((.25 + .0625) / 2), levels.Rms, .000001f);
    }

    [TestMethod]
    public void Float64Samples_ClampNonFiniteAndOutOfRange_AndIgnoreTrailingBytes() {
        var format = WaveFormat.CreateCustomFormat(WaveFormatEncoding.IeeeFloat, 48000, 1, 48000 * 8, 8, 64);
        double[] samples = [double.NaN, double.NegativeInfinity, -2, .5];
        var buffer = new byte[samples.Length * sizeof(double) + 3];
        for (int i = 0; i < samples.Length; i++) BinaryPrimitives.WriteDoubleLittleEndian(buffer.AsSpan(i * sizeof(double)), samples[i]);
        Array.Fill<byte>(buffer, 255, samples.Length * sizeof(double), 3);

        var levels = AudioLevelAnalyzer.Read(buffer, format);

        Assert.AreEqual(1f, levels.Peak);
        Assert.AreEqual((float)Math.Sqrt(1.25 / 4), levels.Rms, .000001f);
    }

    [TestMethod]
    public void DeviceNotifications_OnlyRestartTheRelevantPlaybackDevice() {
        var notifications = new WasapiSystemAudioBackend.DeviceNotifications { Dirty = 0, DeviceId = "active" };
        notifications.OnDefaultDeviceChanged(DataFlow.Capture, Role.Multimedia, "microphone");
        notifications.OnDefaultDeviceChanged(DataFlow.Render, Role.Communications, "headset");
        notifications.OnDeviceStateChanged("unrelated", DeviceState.Disabled);
        notifications.OnDeviceAdded("unrelated");
        Assert.AreEqual(0, notifications.Dirty);
        notifications.OnDefaultDeviceChanged(DataFlow.Render, Role.Multimedia, "new-output");
        Assert.AreEqual(1, Interlocked.Exchange(ref notifications.Dirty, 0));
        notifications.OnDeviceRemoved("active");
        Assert.AreEqual(1, Interlocked.Exchange(ref notifications.Dirty, 0));
        notifications.DeviceId = null;
        notifications.OnDeviceAdded("new-output");
        Assert.AreEqual(1, notifications.Dirty);
    }

    [TestMethod]
    [DataRow(DeviceState.Active)]
    [DataRow(DeviceState.Disabled)]
    [DataRow(DeviceState.NotPresent)]
    [DataRow(DeviceState.Unplugged)]
    public void DeviceNotifications_CurrentEndpointStateChangesRequestReconnect(DeviceState state) {
        var notifications = new WasapiSystemAudioBackend.DeviceNotifications { Dirty = 0, DeviceId = "active" };
        notifications.OnDeviceStateChanged("another", state);
        Assert.AreEqual(0, notifications.Dirty);
        notifications.OnDeviceStateChanged("active", state);
        Assert.AreEqual(1, Interlocked.Exchange(ref notifications.Dirty, 0));
        Assert.AreEqual(0, notifications.Dirty);
    }

    [TestMethod]
    public void DeviceNotifications_ChangeBurstCoalesces_AndFormerEndpointCannotRestartNewDevice() {
        var notifications = new WasapiSystemAudioBackend.DeviceNotifications { Dirty = 0, DeviceId = "old" };
        Parallel.For(0, 1000, _ => notifications.OnDefaultDeviceChanged(DataFlow.Render, Role.Multimedia, "new"));
        Assert.AreEqual(1, Interlocked.Exchange(ref notifications.Dirty, 0), "A notification burst must request only one reconnect");

        // 模拟采集循环已绑定新端点，旧设备迟到的断开/状态回调不应再次打断它
        notifications.DeviceId = "new";
        notifications.OnDeviceRemoved("old");
        notifications.OnDeviceStateChanged("old", DeviceState.Unplugged);
        notifications.OnDeviceAdded("old");
        Assert.AreEqual(0, notifications.Dirty);
        notifications.OnDeviceRemoved("new");
        Assert.AreEqual(1, Interlocked.Exchange(ref notifications.Dirty, 0));

        notifications.DeviceId = null;
        notifications.OnDeviceAdded("new");
        Assert.AreEqual(1, notifications.Dirty, "A new endpoint must wake a disconnected capture loop");
    }
}
