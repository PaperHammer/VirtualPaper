using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.Audio;

namespace VirtualPaper.Cores.SystemAudio;

/// <summary>
/// 通过 WASAPI 共享模式回环读取默认多媒体播放设备，处理设备变化和暂时故障，并输出音量快照
/// 只读取系统播放声音，不打开麦克风或保存原始音频；用户同意与会话启停由采集服务管理
/// </summary>
public sealed class WasapiSystemAudioBackend : ISystemAudioBackend {
    /// <inheritdoc/>
    public event EventHandler<SystemAudioSnapshot>? StateChanged;

    /// <inheritdoc/>
    public async Task RunAsync(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        using var enumerator = new MMDeviceEnumerator();
        var notifications = new DeviceNotifications();
        enumerator.RegisterEndpointNotificationCallback(notifications);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        MMDevice? device = null;
        AudioClient? client = null;
        AudioCaptureClient? reader = null;
        WaveFormat? format = null;
        AudioSpectrumAnalyzer? spectrum = null;
        SystemAudioSnapshot? previous = null;
        var status = SystemAudioCaptureStatus.Starting;
        string deviceName = string.Empty;
        long retryAt = 0, publishAt = 0, samples = 0;
        double squares = 0;
        float peak = 0;

        // 先停止读取，再依次释放缓冲客户端、音频客户端和设备，某一步失败仍继续后续释放
        void CloseDevice() {
            notifications.DeviceId = null;
            spectrum?.Reset();
            spectrum = null;
            try { client?.Stop(); }
            catch (Exception ex) { ArcLog.GetLogger<WasapiSystemAudioBackend>().Warn($"Could not stop the unavailable audio device: {ex.Message}"); }
            finally {
                try { reader?.Dispose(); }
                finally {
                    try { client?.Dispose(); }
                    finally { device?.Dispose(); reader = null; client = null; device = null; }
                }
            }
        }

        try {
            do {
                token.ThrowIfCancellationRequested();
                long now = Environment.TickCount64;
                try {
                    // 设备通知只标记变化，实际重连统一在采集循环中执行；暂时失败按重试时间恢复
                    if (Interlocked.Exchange(ref notifications.Dirty, 0) != 0 || client == null && now >= retryAt) {
                        CloseDevice();
                        deviceName = string.Empty;
                        squares = 0; samples = 0; peak = 0;
                        device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                        notifications.DeviceId = device.ID;
                        deviceName = device.FriendlyName;
                        client = device.AudioClient;
                        format = client.MixFormat;
                        AudioLevelAnalyzer.Read([], format); // 用空缓冲验证采样格式，此处尚未读取声音
                        spectrum = new AudioSpectrumAnalyzer(format.SampleRate, format.Channels);
                        client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback,
                            TimeSpan.FromMilliseconds(200).Ticks, 0, format, Guid.Empty);
                        reader = client.AudioCaptureClient;
                        token.ThrowIfCancellationRequested();
                        client.Start();
                        status = SystemAudioCaptureStatus.Silent;
                    }
                    if (reader != null && format != null) {
                        // 同步解码一次，同时统计音量；频谱仅复用内存中的固定短窗口
                        while (reader.GetNextPacketSize() > 0) {
                            token.ThrowIfCancellationRequested();
                            // 取得和归还缓冲必须成对，分析期间不跨越 await
                            nint buffer = reader.GetBuffer(out int frames, out var flags);
                            try {
                                int count = checked(frames * format.Channels);
                                AudioLevels levels = (flags & AudioClientBufferFlags.Silent) != 0 ? default
                                    : ReadBuffer(buffer, checked(count * (format.BitsPerSample / 8)), format, spectrum);
                                if ((flags & AudioClientBufferFlags.Silent) != 0) spectrum?.Reset();
                                samples += count;
                                // 各包长度可能不同，按采样数合并平方和，不能直接平均各包的 RMS
                                squares += levels.Rms * (double)levels.Rms * count;
                                peak = Math.Max(peak, levels.Peak);
                            }
                            finally { reader.ReleaseBuffer(frames); }
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex) {
                    CloseDevice();
                    squares = 0; samples = 0; peak = 0;
                    status = ex.HResult == unchecked((int)0x80070490) ? SystemAudioCaptureStatus.NoDevice
                        : ex is UnauthorizedAccessException || ex.HResult == unchecked((int)0x80070005)
                            ? SystemAudioCaptureStatus.Blocked : SystemAudioCaptureStatus.Unavailable;
                    retryAt = now + 5000;
                    publishAt = 0;
                    if (previous?.Status != status)
                        ArcLog.GetLogger<WasapiSystemAudioBackend>().Warn($"System audio is unavailable: {ex.Message}");
                }
                if (now < publishAt) continue;
                if (client != null) status = peak > 0.0001f ? SystemAudioCaptureStatus.Capturing : SystemAudioCaptureStatus.Silent;
                if (status != SystemAudioCaptureStatus.Capturing) spectrum?.Reset();
                var state = new SystemAudioSnapshot(true, status, deviceName, peak, samples == 0 ? 0 : (float)Math.Sqrt(squares / samples),
                    Features: spectrum is { Current.IsAvailable: true }
                        ? spectrum.Current with { Spectrum = spectrum.GetSpectrum() } : default);
                if (state != previous) { StateChanged?.Invoke(this, state); previous = state; }
                squares = 0; samples = 0; peak = 0;
                publishAt = now + 40; // 约每 40ms 发布一次，慢客户端的通知合并由 RPC 层负责
            } while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }
        finally {
            try { enumerator.UnregisterEndpointNotificationCallback(notifications); }
            finally { CloseDevice(); }
        }
    }

    /// <summary>直接同步分析设备内存，仅在缓冲归还给 WASAPI 之前使用此视图</summary>
    private static unsafe AudioLevels ReadBuffer(nint buffer, int bytes, WaveFormat format, AudioSpectrumAnalyzer? spectrum) =>
        AudioLevelAnalyzer.Read(new ReadOnlySpan<byte>(buffer.ToPointer(), bytes), format, spectrum);

    /// <summary>将系统设备回调转换为重连标记，避免在回调线程上释放正在读取的设备</summary>
    internal sealed class DeviceNotifications : IMMNotificationClient {
        // 初始为 1，让采集循环首次执行时连接默认设备
        public int Dirty = 1;
        // 当前播放端点的 ID，空值表示尚未连接，用于过滤无关设备通知
        public volatile string? DeviceId;
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string deviceId) {
            // 只跟随默认多媒体输出，通信设备或麦克风的变化不触发重连
            if (flow == DataFlow.Render && role == Role.Multimedia) Interlocked.Exchange(ref Dirty, 1);
        }
        public void OnDeviceStateChanged(string deviceId, DeviceState state) { if (deviceId == DeviceId) Interlocked.Exchange(ref Dirty, 1); }
        public void OnDeviceAdded(string deviceId) { if (DeviceId == null) Interlocked.Exchange(ref Dirty, 1); }
        public void OnDeviceRemoved(string deviceId) { if (deviceId == DeviceId) Interlocked.Exchange(ref Dirty, 1); }
        public void OnPropertyValueChanged(string deviceId, PropertyKey key) { }
    }
}
