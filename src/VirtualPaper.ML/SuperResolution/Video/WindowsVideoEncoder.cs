using OpenCvSharp;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using VirtualPaper.Common.Logging;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;

namespace VirtualPaper.ML.SuperResolution.Video;

/// <summary>OpenCV/MSMF 不接受目标参数时，直接向 Windows 转码管线提供增强帧</summary>
internal static class WindowsVideoEncoder {
    internal static Task<bool> CanEncodeAsync(string output, uint width, uint height, double fps, CancellationToken token, bool hevc = false) =>
        EncodeAsync(output, width, height, fps, null, token, hevc);

    internal static Task<bool> TryWriteAsync(string output, uint width, uint height, double fps,
        IEnumerable<Mat> frames, CancellationToken token, bool hevc = false) =>
        EncodeAsync(output, width, height, fps, frames, token, hevc);

    internal static async Task WriteAsync(string output, uint width, uint height, double fps,
        IEnumerable<Mat> frames, CancellationToken token) {
        if (!await TryWriteAsync(output, width, height, fps, frames, token).ConfigureAwait(false))
            throw new NotSupportedException(FormattableString.Invariant($"The Windows H.264 encoding paths do not support {width}x{height} at {fps:0.###} fps."));
    }

    private static async Task<bool> EncodeAsync(string output, uint width, uint height, double fps,
        IEnumerable<Mat>? frames, CancellationToken token, bool hevc) {
        token.ThrowIfCancellationRequested();
        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
        if (hevc) {
            profile.Video = VideoEncodingProperties.CreateHevc();
            profile.Video.ProfileId = 1; // HEVC Main，8-bit 4:2:0
        }
        profile.Audio = null;
        profile.Video.Width = width; profile.Video.Height = height;
        profile.Video.FrameRate.Numerator = checked((uint)Math.Round(fps * 1_000_000));
        profile.Video.FrameRate.Denominator = 1_000_000;
        profile.Video.PixelAspectRatio.Numerator = 1;
        profile.Video.PixelAspectRatio.Denominator = 1;
        profile.Video.Bitrate = (uint)Math.Clamp(width * (double)height * fps * 0.15, 500_000, 100_000_000);
        using var source = new FrameSource(width, height, fps, profile.Video.FrameRate, frames, token);
        using var file = new FileStream(output, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var destination = file.AsRandomAccessStream();
        bool encodingStarted = false;
        try {
            var preparation = new MediaTranscoder { HardwareAccelerationEnabled = true }
                .PrepareMediaStreamSourceTranscodeAsync(source.Stream, destination, profile);
            Windows.Media.Transcoding.PrepareTranscodeResult prepared;
            try { prepared = await preparation.AsTask(token).ConfigureAwait(false); }
            finally { if (preparation.Status != Windows.Foundation.AsyncStatus.Started) preparation.Close(); }
            source.ThrowIfFailed();
            if (!prepared.CanTranscode) return false;
            // 预检只协商格式，不读取素材、运行模型或编码画面
            if (frames == null) return true;
            encodingStarted = true;
            var operation = prepared.TranscodeAsync();
            try { await operation.AsTask(token).ConfigureAwait(false); }
            finally { if (operation.Status != Windows.Foundation.AsyncStatus.Started) operation.Close(); }
            source.ThrowIfFailed();
            token.ThrowIfCancellationRequested();
            return true;
        }
        catch (COMException ex) when (hevc && !encodingStarted && IsUnsupportedFormat(ex.HResult)) {
            // 仅将已知格式协商错误视为不支持；素材读取、推理及正式编码异常仍原样上抛
            source.ThrowIfFailed();
            token.ThrowIfCancellationRequested();
            ArcLog.GetLogger(typeof(WindowsVideoEncoder)).Warn($"Windows HEVC negotiation failed: 0x{ex.HResult:X8}");
            return false;
        }
        catch { source.ThrowIfFailed(); throw; }
        finally {
            // WinRT 取消可能先于推理回调返回；先等待回调退出，再允许调用方释放模型和删除中间文件
            source.Dispose();
        }
    }

    private static bool IsUnsupportedFormat(int result) => (uint)result is
        0xC00D6D60 // MF_E_TRANSFORM_TYPE_NOT_SET
        or 0xC00D36B4 // MF_E_INVALIDMEDIATYPE
        or 0xC00D5212; // MF_E_TOPO_CODEC_NOT_FOUND

    private sealed class FrameSource : IDisposable {
        private readonly Lock _gate = new();
        private readonly IEnumerator<Mat>? _frames;
        private readonly CancellationToken _token;
        private readonly double _fps;
        private readonly uint _width, _height;
        private readonly Mat _bgra = new();
        private ExceptionDispatchInfo? _failure;
        private long _frameIndex;
        private bool _disposed;
        internal MediaStreamSource Stream { get; }

        internal FrameSource(uint width, uint height, double fps, MediaRatio rate, IEnumerable<Mat>? frames, CancellationToken token) {
            _width = width; _height = height; _fps = fps; _token = token; _frames = frames?.GetEnumerator();
            var properties = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, width, height);
            properties.FrameRate.Numerator = rate.Numerator; properties.FrameRate.Denominator = rate.Denominator;
            Stream = new MediaStreamSource(new VideoStreamDescriptor(properties)) { CanSeek = false, BufferTime = TimeSpan.Zero };
            Stream.Starting += OnStarting;
            Stream.SampleRequested += OnSampleRequested;
        }

        private void OnStarting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args) =>
            args.Request.SetActualStartPosition(TimeSpan.Zero);

        private void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args) {
            lock (_gate) {
                if (_disposed || _failure != null || _frames == null) { args.Request.Sample = null; return; }
                try {
                    _token.ThrowIfCancellationRequested();
                    if (!_frames.MoveNext()) { args.Request.Sample = null; return; }
                    _token.ThrowIfCancellationRequested();
                    var frame = _frames.Current;
                    if (frame.Width != _width || frame.Height != _height || frame.Type() != MatType.CV_8UC3)
                        throw new InvalidDataException("The video encoder received an invalid frame.");
                    Cv2.CvtColor(frame, _bgra, ColorConversionCodes.BGR2BGRA);
                    // Media Foundation 的缓冲区 RGB 默认按自底向上的行顺序读取，先翻转行以保留原图方向
                    Cv2.Flip(_bgra, _bgra, FlipMode.X);
                    // 每个样本拥有自己的缓冲区，编码器读取期间下一帧不会覆盖其像素
                    byte[] pixels = new byte[checked((int)(_bgra.Total() * _bgra.ElemSize()))];
                    Marshal.Copy(_bgra.Data, pixels, 0, pixels.Length);
                    long timestamp = (long)Math.Round(_frameIndex * TimeSpan.TicksPerSecond / _fps);
                    long next = (long)Math.Round(++_frameIndex * TimeSpan.TicksPerSecond / _fps);
                    var sample = MediaStreamSample.CreateFromBuffer(pixels.AsBuffer(), TimeSpan.FromTicks(timestamp));
                    sample.Duration = TimeSpan.FromTicks(next - timestamp);
                    args.Request.Sample = sample;
                }
                catch (Exception ex) {
                    // 异常不能跨原生事件边界传播，结束输入后由等待编码的任务原样抛出
                    _failure = ExceptionDispatchInfo.Capture(ex);
                    args.Request.Sample = null;
                }
            }
        }

        internal void ThrowIfFailed() { lock (_gate) _failure?.Throw(); }

        public void Dispose() {
            lock (_gate) {
                if (_disposed) return;
                _disposed = true;
                _frames?.Dispose();
                _bgra.Dispose();
            }
            Stream.SampleRequested -= OnSampleRequested;
            Stream.Starting -= OnStarting;
        }
    }
}
