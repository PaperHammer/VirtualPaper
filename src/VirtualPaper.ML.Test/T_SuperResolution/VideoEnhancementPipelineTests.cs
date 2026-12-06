using OpenCvSharp;
using System.Text.Json;
using VirtualPaper.ML.SuperResolution;
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.ML.SuperResolution.Video;
using VirtualPaper.ML.SuperResolution.Video.Interfaces;

namespace VirtualPaper.ML.Test.T_SuperResolution;

[TestClass]
public class VideoEnhancementPipelineTests {
    private string _root = null!;
    [TestInitialize] public void Setup() => _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-pipeline-" + Guid.NewGuid().ToString("N"))).FullName;
    [TestCleanup] public void Cleanup() => Directory.Delete(_root, true);

    [TestMethod]
    public async Task MissingModel_CannotSilentlyBypassAnEnlargementRequest() {
        var reader = new Reader(); var encoder = new Encoder { Succeed = true };
        var pipeline = new VideoEnhancementPipeline(reader, new([encoder]));
        await Assert.ThrowsAsync<ArgumentException>(() => pipeline.RunAsync(null, "source.mp4", Path.Combine(_root, "output.mp4"), 8, 4));
        Assert.AreEqual(0, encoder.Calls); Assert.AreEqual(0, reader.Opens);
        Assert.IsEmpty(Directory.GetFileSystemEntries(_root));
    }

    [TestMethod]
    public async Task SourceValidation_ReadsOnlyFirstFrameAndReleasesDecoderWithoutSidecars() {
        var reader = new Reader(); var pipeline = new VideoEnhancementPipeline(reader, new([]));
        var info = await pipeline.ValidateSourceAsync("source.mp4");
        Assert.AreEqual(4u, info.Width);
        Assert.AreEqual(1, reader.Reads); Assert.AreEqual(1, reader.Opens); Assert.AreEqual(1, reader.Disposals);
        CollectionAssert.AreEqual(new[] { false }, reader.PacketChecks);
        Assert.IsEmpty(Directory.GetFileSystemEntries(_root));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SourceValidation_RejectsUnreadableOrWrongSizeFrameAndReleasesDecoder(bool wrongSize) {
        var reader = new Reader { Empty = !wrongSize, WrongSize = wrongSize };
        var pipeline = new VideoEnhancementPipeline(reader, new([]));
        await Assert.ThrowsAsync<InvalidDataException>(() => pipeline.ValidateSourceAsync("source.mp4"));
        Assert.AreEqual(1, reader.Disposals);
        Assert.IsEmpty(Directory.GetFileSystemEntries(_root));
    }

    [TestMethod]
    public async Task SourceValidation_CanceledBeforeStartDoesNotOpenSource() {
        using var lifetime = new CancellationTokenSource(); lifetime.Cancel();
        var reader = new Reader(); var pipeline = new VideoEnhancementPipeline(reader, new([]));
        await Assert.ThrowsAsync<OperationCanceledException>(() => pipeline.ValidateSourceAsync("source.mp4", lifetime.Token));
        Assert.AreEqual(0, reader.Opens); Assert.IsEmpty(reader.PacketChecks);
    }

    [TestMethod]
    public async Task ReaderFailure_RemovesWorkWithoutStartingInferenceOrEncoding() {
        var reader = new Reader { InfoError = new IOException("metadata failed") }; var encoder = new Encoder();
        var pipeline = new VideoEnhancementPipeline(reader, new([encoder])); using var model = new Model();
        var error = await Assert.ThrowsAsync<IOException>(() => pipeline.RunAsync(model, "source.mp4", Path.Combine(_root, "output.mp4"), 8, 4));
        Assert.AreSame(reader.InfoError, error);
        Assert.AreEqual(0, model.Runs); Assert.AreEqual(0, encoder.Calls); Assert.AreEqual(0, reader.Opens);
        Assert.IsEmpty(Directory.GetFileSystemEntries(_root));
    }

    [TestMethod]
    public async Task UnsupportedEncoder_ReopensReaderAndReleasesEachAttempt() {
        var reader = new Reader(); var rejected = new Encoder { Unsupported = true };
        var failed = new Encoder(); using var model = new Model();
        var pipeline = new VideoEnhancementPipeline(reader, new([rejected, failed]));
        var error = await Assert.ThrowsAsync<IOException>(() => pipeline.RunAsync(model, "source.mp4", Path.Combine(_root, "output.mp4"), 5, 3));
        Assert.AreSame(failed.Error, error);
        Assert.AreEqual(2, reader.Opens); Assert.AreEqual(2, reader.Disposals);
        Assert.AreEqual(2, model.Runs);
        Assert.AreEqual(new Size(5, 3), model.LastSize);
        Assert.AreEqual(new Size(6, 4), failed.LastSize);
        Assert.IsEmpty(Directory.GetFileSystemEntries(_root));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ProcessingFailureOrCancellation_ReleasesReaderAndDoesNotRetry(bool cancel) {
        using var lifetime = new CancellationTokenSource();
        var reader = new Reader(); var failed = new Encoder { Cancellation = cancel ? lifetime : null }; var unused = new Encoder();
        using var model = new Model(); var pipeline = new VideoEnhancementPipeline(reader, new([failed, unused]));
        string source = Path.Combine(_root, "source.mp4"); File.WriteAllText(source, "original source");
        var operation = pipeline.RunAsync(model, source, Path.Combine(_root, "output.mp4"), 5, 3, token: lifetime.Token);
        if (cancel) await Assert.ThrowsAsync<OperationCanceledException>(() => operation);
        else {
            var error = await Assert.ThrowsAsync<IOException>(() => operation);
            Assert.AreSame(failed.Error, error);
        }
        Assert.AreEqual(1, reader.Opens); Assert.AreEqual(1, reader.Disposals);
        Assert.AreEqual(0, unused.Calls); Assert.AreEqual(1, model.Runs);
        Assert.AreEqual("original source", File.ReadAllText(source));
        Assert.HasCount(1, Directory.GetFileSystemEntries(_root));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EncodingPermission_IsTheSameForPreflightAndActualFrames(bool allowHardware) {
        var reader = new Reader(); var encoder = new Encoder(); using var model = new Model();
        var pipeline = new VideoEnhancementPipeline(reader, new([encoder]), allowHardware);
        Assert.IsTrue(await pipeline.CanEncodeAsync(8, 4, 30));
        Assert.AreEqual(allowHardware, encoder.ProbeOptions!.AllowHardwareAcceleration);
        await Assert.ThrowsAsync<IOException>(() => pipeline.RunAsync(model, "source.mp4", Path.Combine(_root, "policy.mp4"), 8, 4));
        Assert.AreEqual(allowHardware, encoder.EncodingOptions!.AllowHardwareAcceleration);
        Assert.AreEqual(1, reader.Disposals);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task IncompleteFramesOrInvalidResult_AreNeverCommitted(bool stopEarly) {
        var reader = new Reader(); var encoder = new Encoder { Succeed = true, StopEarly = stopEarly }; using var model = new Model();
        var pipeline = new VideoEnhancementPipeline(reader, new([encoder]));
        string source = Path.Combine(_root, "source.mp4"), output = Path.Combine(_root, "output.mp4");
        File.WriteAllText(source, "original");
        await Assert.ThrowsAsync<InvalidDataException>(() => pipeline.RunAsync(model, source, output, 8, 4));
        Assert.AreEqual("original", File.ReadAllText(source)); Assert.IsFalse(File.Exists(output));
        Assert.HasCount(1, Directory.GetFileSystemEntries(_root)); Assert.AreEqual(1, reader.Disposals);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task CompleteFrameStream_ValidatesAndCommitsOnlyFinalOutput(bool reuseSourceInfo, bool unifiedEntry) {
        var reader = new Reader { ValidResult = true }; var encoder = new Encoder { Succeed = true };
        using var model = new Model(); var pipeline = new VideoEnhancementPipeline(reader, new([encoder]));
        string source = Path.Combine(_root, "source.mp4"), output = Path.Combine(_root, "output.mp4");
        File.WriteAllText(source, "original");
        var sourceInfo = reuseSourceInfo ? await pipeline.ReadInfoAsync(source) : null;
        if (unifiedEntry) await new SuperResolutionPipeline(new(), pipeline).RunAsync(model, source, output, 8, 4, sourceInfo: sourceInfo);
        else await pipeline.RunAsync(model, source, output, 8, 4, sourceInfo: sourceInfo);
        Assert.AreEqual("original", File.ReadAllText(source)); Assert.AreEqual("complete", File.ReadAllText(output));
        Assert.IsEmpty(Directory.GetDirectories(_root)); Assert.HasCount(2, Directory.GetFiles(_root));
        Assert.AreEqual(2, model.Runs); Assert.AreEqual(1, reader.Opens); Assert.AreEqual(1, reader.Disposals);
        CollectionAssert.AreEqual(new[] { false, true }, reader.PacketChecks);
    }

    private sealed class Reader : IVideoReader {
        public Exception? InfoError { get; init; }
        public bool ValidResult { get; init; }
        public bool Empty { get; init; }
        public bool WrongSize { get; init; }
        public int Reads { get; private set; }
        public List<bool> PacketChecks { get; } = [];
        public int Opens { get; private set; }
        public int Disposals { get; private set; }
        public Task<VideoResolutionInfo> ReadInfoAsync(string path, string? previewPath = null, CancellationToken token = default, bool countPackets = false) {
            PacketChecks.Add(countPackets);
            if (InfoError != null) return Task.FromException<VideoResolutionInfo>(InfoError);
            int width = countPackets && ValidResult ? 8 : 4;
            var media = JsonSerializer.SerializeToElement(new {
                streams = new[] { new { index = 0, codec_type = "video", width, height = width / 2,
                    avg_frame_rate = "30/1", nb_frames = "2", duration = "0.0666667" } }
            });
            return Task.FromResult(VideoResolutionInfo.Parse(media));
        }
        public Task<byte[]> ReadThumbnailAsync(string path, int maxDimension = 192, CancellationToken token = default) => throw new NotSupportedException();
        public IVideoFrameReader OpenFrames(string path, VideoResolutionInfo info) { Opens++; return new Frames(this); }
        private sealed class Frames(Reader owner) : IVideoFrameReader {
            private int _index;
            public bool Read(Mat destination, CancellationToken token = default) {
                token.ThrowIfCancellationRequested();
                owner.Reads++;
                if (owner.Empty) return false;
                if (_index++ == 2) return false;
                using var frame = new Mat(2, owner.WrongSize ? 2 : 4, MatType.CV_8UC3, new Scalar(20, 70, 150));
                frame.CopyTo(destination); return true;
            }
            public void Dispose() => owner.Disposals++;
        }
    }

    private sealed class Encoder : IVideoEncoder {
        public bool Succeed { get; init; }
        public bool StopEarly { get; init; }
        public bool Unsupported { get; init; }
        public CancellationTokenSource? Cancellation { get; init; }
        public IOException Error { get; } = new("controlled encoding failure");
        public int Calls { get; private set; }
        public Size LastSize { get; private set; }
        public VideoEncodingOptions? ProbeOptions { get; private set; }
        public VideoEncodingOptions? EncodingOptions { get; private set; }
        public bool Supports(VideoEncodingOptions options) => true;
        public Task<bool> CanEncodeAsync(VideoEncodingOptions options, CancellationToken token = default) {
            ProbeOptions = options;
            return Task.FromResult(!Unsupported);
        }
        public Task<bool> TryEncodeAsync(string output, VideoEncodingOptions options, IEnumerable<Mat> frames, CancellationToken token = default) {
            Calls++; EncodingOptions = options;
            using var source = frames.GetEnumerator(); Assert.IsTrue(source.MoveNext());
            LastSize = source.Current.Size();
            Assert.AreEqual(new Size(options.Width, options.Height), LastSize);
            File.WriteAllText(output, Succeed ? "complete" : "partial");
            if (Succeed) { if (!StopEarly) while (source.MoveNext()) { } return Task.FromResult(true); }
            if (Unsupported) return Task.FromResult(false);
            Cancellation?.Cancel(); token.ThrowIfCancellationRequested();
            return Task.FromException<bool>(Error);
        }
    }

    private sealed class Model : ISuperResolution {
        public string ModelPath => "controlled pipeline model";
        public int Runs { get; private set; }
        public Size LastSize { get; private set; }
        public void LoadModel(string? path = null) { }
        public Mat Run(Mat source, uint width, uint height, CancellationToken ct = default) {
            ct.ThrowIfCancellationRequested(); Runs++; LastSize = new Size(width, height);
            return new Mat((int)height, (int)width, MatType.CV_8UC3, new Scalar(20, 70, 150));
        }
        public string RunAndSave(string input, string output, uint width, uint height, CancellationToken ct = default) =>
            VirtualPaper.ML.SuperResolution.Image.ImageSuperResolution.RunAndSave(this, input, output, width, height, ct);
        public void Dispose() { }
    }
}
