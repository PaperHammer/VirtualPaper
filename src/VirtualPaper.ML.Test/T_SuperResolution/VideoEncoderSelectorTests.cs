using OpenCvSharp;
using VirtualPaper.ML.SuperResolution.Video;
using VirtualPaper.ML.SuperResolution.Video.Encoders;
using VirtualPaper.ML.SuperResolution.Video.Interfaces;

namespace VirtualPaper.ML.Test.T_SuperResolution;

[TestClass]
public class VideoEncoderSelectorTests {
    private string _root = null!;
    [TestInitialize] public void Setup() => _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-select-" + Guid.NewGuid().ToString("N"))).FullName;
    [TestCleanup] public void Cleanup() => Directory.Delete(_root, true);

    [TestMethod]
    public async Task Probe_UsesNormalizedOptionsAndStopsAtFirstAvailableBackend() {
        var skipped = new Encoder { Supported = false };
        var rejected = new Encoder { Available = false };
        var selected = new Encoder(); var unused = new Encoder();
        var selector = new VideoEncoderSelector([skipped, rejected, selected, unused]);
        Assert.IsTrue(await selector.CanEncodeAsync(641, 481, 59.94, outputExtension: ".mov"));
        Assert.AreEqual(0, skipped.Probes); Assert.AreEqual(1, rejected.Probes);
        Assert.AreEqual(1, selected.Probes); Assert.AreEqual(0, unused.Probes);
        Assert.AreEqual(new VideoEncodingOptions(642, 482, 59.94, VideoCodec.H264, ".mov"), selected.Options);
    }

    [TestMethod]
    [DataRow(7680u, 4320u, ".mkv", true)]
    [DataRow(7680u, 4320u, ".avi", false)]
    [DataRow(320u, 240u, ".webm", false)]
    [DataRow(8192u, 8192u, ".mp4", false)]
    public async Task Probe_RespectsContainerAndOutputLimits(uint width, uint height, string extension, bool supported) {
        var encoder = new Encoder(); var selector = new VideoEncoderSelector([encoder]);
        Assert.AreEqual(supported, await selector.CanEncodeAsync(width, height, 60, outputExtension: extension));
        Assert.AreEqual(supported ? 1 : 0, encoder.Probes);
        if (supported) Assert.AreEqual(VideoCodec.Hevc, encoder.Options!.Codec);
    }

    [TestMethod]
    public async Task Probe_PropagatesErrorsInsteadOfTryingAnotherBackend() {
        var failed = new Encoder { Error = new IOException("probe IO failure") }; var unused = new Encoder();
        var selector = new VideoEncoderSelector([failed, unused]);
        var error = await Assert.ThrowsAsync<IOException>(() => selector.CanEncodeAsync(320, 240, 30));
        Assert.AreSame(failed.Error, error); Assert.AreEqual(0, unused.Probes);
    }

    [TestMethod]
    public async Task UnsupportedBackend_ReleasesFramesAndPartialOutputBeforeFallback() {
        string output = Path.Combine(_root, "video.mp4");
        var rejected = new Encoder { Available = false }; var selected = new Encoder(); var unused = new Encoder();
        var selector = new VideoEncoderSelector([rejected, selected, unused]);
        var frames = new FrameSequence();
        await selector.EncodeAsync(output, new(4, 4, 30), frames);
        Assert.AreEqual(2, frames.Starts); Assert.AreEqual(2, frames.Disposals);
        Assert.AreEqual(1, rejected.Encodes); Assert.AreEqual(1, selected.Encodes); Assert.AreEqual(0, unused.Encodes);
        Assert.IsFalse(selected.FoundExistingOutput);
        Assert.AreEqual("complete", File.ReadAllText(output));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ProcessingFailureOrCancellation_DoesNotFallBack(bool cancel) {
        using var lifetime = new CancellationTokenSource();
        if (cancel) lifetime.Cancel();
        Exception failure = cancel ? new OperationCanceledException(lifetime.Token) : new IOException("frame failed");
        var failed = new Encoder { Error = failure }; var unused = new Encoder();
        var selector = new VideoEncoderSelector([failed, unused]);
        // 这里由后端抛出，验证不会将帧处理取消误判为不支持
        Exception? actual = null;
        try { await selector.EncodeAsync(Path.Combine(_root, "failed.mp4"), new(4, 4, 30), new FrameSequence()); }
        catch (Exception ex) { actual = ex; }
        Assert.AreSame(failure, actual); Assert.AreEqual(0, unused.Encodes);
    }

    [TestMethod]
    public async Task CancelledRequest_DoesNotProbeOrEncode() {
        using var lifetime = new CancellationTokenSource(); lifetime.Cancel();
        var encoder = new Encoder(); var selector = new VideoEncoderSelector([encoder]);
        await Assert.ThrowsAsync<OperationCanceledException>(() => selector.CanEncodeAsync(4, 4, 30, lifetime.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => selector.EncodeAsync(Path.Combine(_root, "cancelled.mp4"), new(4, 4, 30), [], lifetime.Token));
        Assert.AreEqual(0, encoder.Probes); Assert.AreEqual(0, encoder.Encodes);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CancellationDuringBackendResult_IsNotReportedAsAvailabilityOrFallback(bool available) {
        using var lifetime = new CancellationTokenSource();
        var encoder = new Encoder { Available = available, CancelAfterResult = lifetime }; var unused = new Encoder();
        var selector = new VideoEncoderSelector([encoder, unused]);
        await Assert.ThrowsAsync<OperationCanceledException>(() => selector.CanEncodeAsync(4, 4, 30, lifetime.Token));
        Assert.AreEqual(0, unused.Probes);
        using var encodeLifetime = new CancellationTokenSource();
        encoder = new Encoder { Available = available, CancelAfterResult = encodeLifetime };
        selector = new VideoEncoderSelector([encoder, unused]);
        await Assert.ThrowsAsync<OperationCanceledException>(() => selector.EncodeAsync(Path.Combine(_root, "during.mp4"), new(4, 4, 30), new FrameSequence(), encodeLifetime.Token));
        Assert.AreEqual(0, unused.Encodes);
    }

    [TestMethod]
    public async Task ExistingOutput_IsNotOverwritten() {
        string output = Path.Combine(_root, "existing.mp4"); File.WriteAllText(output, "original");
        var encoder = new Encoder(); var selector = new VideoEncoderSelector([encoder]);
        await Assert.ThrowsAsync<IOException>(() => selector.EncodeAsync(output, new(4, 4, 30), []));
        Assert.AreEqual(0, encoder.Encodes); Assert.AreEqual("original", File.ReadAllText(output));
    }

    [TestMethod]
    public async Task NoAvailableEncoder_CleansRejectedOutput() {
        string output = Path.Combine(_root, "unsupported.mp4");
        var selector = new VideoEncoderSelector([new Encoder { Available = false }]);
        await Assert.ThrowsAsync<NotSupportedException>(() => selector.EncodeAsync(output, new(4, 4, 30), new FrameSequence()));
        Assert.IsFalse(File.Exists(output));
        Assert.IsFalse(await new VideoEncoderSelector([]).CanEncodeAsync(4, 4, 30));
    }

    [TestMethod]
    [DataRow(3840u, 2160u, VideoCodec.H264)]
    [DataRow(7680u, 4320u, VideoCodec.Hevc)]
    public async Task DisabledHardware_ProbesAndEncodesWithSoftwareWithoutChangingTarget(uint width, uint height, VideoCodec codec) {
        var hardware = new Encoder { HardwareOnly = true }; var software = new Encoder();
        var selector = new VideoEncoderSelector([hardware, software]);
        Assert.IsTrue(await selector.CanEncodeAsync(width, height, 60, allowHardwareAcceleration: false));
        Assert.AreEqual(0, hardware.Probes); Assert.IsFalse(software.Options!.AllowHardwareAcceleration);
        Assert.AreEqual(codec, software.Options.Codec);
        await selector.EncodeAsync(Path.Combine(_root, "cpu.mp4"), new(width, height, 60, codec, AllowHardwareAcceleration: false), new FrameSequence());
        Assert.AreEqual(0, hardware.Encodes); Assert.AreEqual(1, software.Encodes);
        Assert.AreEqual(width, software.Options.Width); Assert.AreEqual(height, software.Options.Height);
    }

    [TestMethod]
    [DataRow(VideoCodec.H264)]
    [DataRow(VideoCodec.Hevc)]
    public void HardwareAndSoftwareCapabilities_RespectGlobalPermission(VideoCodec codec) {
        var options = new VideoEncodingOptions(320, 240, 30, codec, AllowHardwareAcceleration: false);
        Assert.IsFalse(new VirtualPaper.ML.SuperResolution.Video.Encoders.FfmpegVideoEncoder().Supports(options));
        Assert.IsTrue(new VirtualPaper.ML.SuperResolution.Video.Encoders.FfmpegVideoEncoder(VirtualPaper.ML.SuperResolution.Video.Encoders.FfmpegEncoderBackend.Software).Supports(options));
    }

    [TestMethod]
    [DataRow(FfmpegEncoderBackend.Nvidia)]
    [DataRow(FfmpegEncoderBackend.MediaFoundation)]
    public async Task DisabledHardware_DoesNotProbeToolsOrReadFrames(FfmpegEncoderBackend backend) {
        var encoder = new FfmpegVideoEncoder(backend);
        var options = new VideoEncodingOptions(640, 480, 30, AllowHardwareAcceleration: false);
        Assert.IsFalse(encoder.Supports(options));
        Assert.IsFalse(await encoder.CanEncodeAsync(options));
        Assert.IsFalse(await encoder.TryEncodeAsync(Path.Combine(_root, "unused.mp4"), options, Frames()));
        Assert.IsEmpty(Directory.GetFiles(_root));
        static IEnumerable<Mat> Frames() { Assert.Fail("Disabled hardware must not consume frames."); yield break; }
    }

    private sealed class Encoder : IVideoEncoder {
        public bool HardwareOnly { get; init; }
        public bool Supported { get; init; } = true;
        public bool Available { get; init; } = true;
        public Exception? Error { get; init; }
        public CancellationTokenSource? CancelAfterResult { get; init; }
        public int Probes { get; private set; }
        public int Encodes { get; private set; }
        public VideoEncodingOptions? Options { get; private set; }
        public bool FoundExistingOutput { get; private set; }
        public bool Supports(VideoEncodingOptions options) => Supported && (!HardwareOnly || options.AllowHardwareAcceleration);
        public Task<bool> CanEncodeAsync(VideoEncodingOptions options, CancellationToken token = default) {
            Probes++; Options = options;
            CancelAfterResult?.Cancel();
            return Error != null ? Task.FromException<bool>(Error) : Task.FromResult(Available);
        }
        public Task<bool> TryEncodeAsync(string output, VideoEncodingOptions options, IEnumerable<Mat> frames, CancellationToken token = default) {
            Encodes++; Options = options;
            if (Error != null) return Task.FromException<bool>(Error);
            FoundExistingOutput = File.Exists(output);
            using var reader = frames.GetEnumerator();
            Assert.IsTrue(reader.MoveNext());
            File.WriteAllText(output, Available ? "complete" : "partial");
            CancelAfterResult?.Cancel();
            return Task.FromResult(Available);
        }
    }

    private sealed class FrameSequence : IEnumerable<Mat> {
        public int Starts { get; private set; }
        public int Disposals { get; private set; }
        public IEnumerator<Mat> GetEnumerator() {
            Starts++;
            using var frame = new Mat(4, 4, MatType.CV_8UC3);
            try { yield return frame; }
            finally { Disposals++; }
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
