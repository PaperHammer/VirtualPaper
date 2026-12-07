using OpenCvSharp;
using System.Text.Json;
using VirtualPaper.ML.FrameInterpolation.Interfaces;
using VirtualPaper.ML.Inference;
using VirtualPaper.ML.Test.Infrastructure;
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
    [DataRow("acquire-failure")]
    [DataRow("load-failure")]
    [DataRow("cancel-acquire")]
    [DataRow("cancel-load")]
    public async Task InterpolationFailureOrCancellation_ReturnsEveryAcquiredLease(string outcome) {
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var model = new Model();
        using var interpolator = new Interpolator {
            FailLoading = outcome == "load-failure", CancelAfterLoad = outcome == "cancel-load" ? lifetime : null
        };
        var models = new ModelProvider<ISuperResolutionModel>(model);
        var interpolators = new ModelProvider<IFrameInterpolator>(interpolator);
        var unavailable = new UnavailableInterpolatorProvider(outcome == "cancel-acquire");
        bool acquisitionFails = outcome is "acquire-failure" or "cancel-acquire";
        IInferenceModelProvider<IFrameInterpolator> provider = acquisitionFails ? unavailable : interpolators;
        var reader = new Reader(); var encoder = new Encoder();
        string input = Path.Combine(_root, "source.mp4"), output = Path.Combine(_root, "output.mp4");
        File.WriteAllText(input, "original source");
        var service = new MediaEnhancementService(models, provider, new(reader, new([encoder])));
        var operation = service.RunAsync(new(input, output, 8, 4) { UseFrameInterpolation = true }, token: lifetime.Token);
        if (outcome == "cancel-acquire") {
            await unavailable.Started.Task.WaitAsync(lifetime.Token);
            Assert.AreEqual(1, models.Acquisitions); Assert.AreEqual(0, models.Releases);
            lifetime.Cancel();
        }
        if (outcome is "cancel-acquire" or "cancel-load") await Assert.ThrowsAsync<OperationCanceledException>(() => operation);
        else await Assert.ThrowsAsync<IOException>(() => operation);

        Assert.AreEqual(1, models.Acquisitions); Assert.AreEqual(1, models.Releases);
        Assert.AreEqual(acquisitionFails ? 0 : 1, interpolators.Releases);
        Assert.AreEqual(acquisitionFails ? 0 : 1, model.Loads);
        Assert.AreEqual(acquisitionFails ? 0 : 1, interpolator.Loads);
        Assert.AreEqual(0, model.Runs); Assert.AreEqual(0, interpolator.Runs); Assert.AreEqual(0, encoder.Calls);
        Assert.IsFalse(model.IsDisposed); Assert.IsFalse(interpolator.IsDisposed);
        Assert.AreEqual(reader.Opens, reader.Disposals);
        Assert.AreEqual("original source", File.ReadAllText(input));
        Assert.IsFalse(File.Exists(output)); Assert.HasCount(1, Directory.GetFileSystemEntries(_root));
    }

    [TestMethod]
    public async Task EnhanceVideo_LoadsCallerModelsAndReusesConfiguredPipelineAndSourceInfo() {
        var reader = new Reader { ValidResult = true }; var encoder = new Encoder { Succeed = true };
        var pipeline = new VideoEnhancementPipeline(reader, new([encoder]), allowHardwareAcceleration: false);
        using var model = new Model(); using var interpolator = new Interpolator();
        string source = Path.Combine(_root, "source.mp4"); File.WriteAllText(source, "original");
        var models = new ModelProvider<ISuperResolutionModel>(model);
        var interpolators = new ModelProvider<IFrameInterpolator>(interpolator);
        string output = Path.Combine(_root, "enhanced.mp4");

        await new MediaEnhancementService(models, interpolators, pipeline).RunAsync(new(source, output, 8, 4) { UseFrameInterpolation = true });

        Assert.AreEqual(1, model.Loads); Assert.AreEqual(1, interpolator.Loads);
        Assert.AreEqual(2, model.Runs);
        Assert.IsFalse(model.IsDisposed); Assert.IsFalse(interpolator.IsDisposed);
        Assert.AreEqual(1, models.Releases); Assert.AreEqual(1, interpolators.Releases);
        Assert.IsFalse(encoder.EncodingOptions!.AllowHardwareAcceleration);
        CollectionAssert.AreEqual(new[] { false, true }, reader.PacketChecks);
        Assert.AreEqual(reader.Opens, reader.Disposals);
        Assert.AreEqual("complete", File.ReadAllText(output));
        Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EnhanceVideo_CancellationBeforeOrDuringLoad_DoesNotEncode(bool beforeLoad) {
        using var lifetime = new CancellationTokenSource();
        using var model = new Model { CancelAfterLoad = beforeLoad ? null : lifetime };
        using var interpolator = new Interpolator();
        var reader = new Reader(); var encoder = new Encoder();
        var pipeline = new VideoEnhancementPipeline(reader, new([encoder]));
        string source = Path.Combine(_root, "source.mp4"); File.WriteAllText(source, "original");
        if (beforeLoad) lifetime.Cancel();

        var service = new MediaEnhancementService(new ModelProvider<ISuperResolutionModel>(model), new ModelProvider<IFrameInterpolator>(interpolator), pipeline);
        await Assert.ThrowsAsync<OperationCanceledException>(() => service.RunAsync(new(source,
            Path.Combine(_root, "canceled.mp4"), 8, 4) { UseFrameInterpolation = true }, token: lifetime.Token));

        Assert.AreEqual(beforeLoad ? 0 : 1, model.Loads);
        Assert.AreEqual(0, interpolator.Loads); Assert.AreEqual(0, model.Runs); Assert.AreEqual(0, encoder.Calls);
        Assert.IsFalse(model.IsDisposed); Assert.IsFalse(interpolator.IsDisposed);
        Assert.AreEqual(reader.Opens, reader.Disposals);
        Assert.HasCount(1, Directory.GetFileSystemEntries(_root));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EnhanceVideo_SourceOrModelFailure_DoesNotEncodeOrTakeOwnership(bool failLoading) {
        using var model = new Model { FailLoading = failLoading }; using var interpolator = new Interpolator();
        var reader = new Reader { InfoError = failLoading ? null : new IOException("unreadable source") };
        var encoder = new Encoder(); var pipeline = new VideoEnhancementPipeline(reader, new([encoder]));
        string source = Path.Combine(_root, "source.mp4"); File.WriteAllText(source, "original");

        var service = new MediaEnhancementService(new ModelProvider<ISuperResolutionModel>(model), new ModelProvider<IFrameInterpolator>(interpolator), pipeline);
        await Assert.ThrowsAsync<IOException>(() => service.RunAsync(new(source, Path.Combine(_root, "failed.mp4"),
            8, 4) { UseFrameInterpolation = true }));

        Assert.AreEqual(failLoading ? 1 : 0, model.Loads);
        Assert.AreEqual(0, interpolator.Loads); Assert.AreEqual(0, model.Runs); Assert.AreEqual(0, encoder.Calls);
        Assert.IsFalse(model.IsDisposed); Assert.IsFalse(interpolator.IsDisposed);
        Assert.AreEqual(reader.Opens, reader.Disposals);
        Assert.HasCount(1, Directory.GetFileSystemEntries(_root));
    }

    [TestMethod]
    public async Task EnhanceVideo_WithoutSuperResolution_StillInterpolatesAtSourceSize() {
        using var interpolator = new Interpolator();
        var reader = new Reader { ValidResult = true, ResultWidth = 4, ResultFrameRate = 60, ResultFrameCount = 4 };
        var encoder = new Encoder { Succeed = true }; var pipeline = new VideoEnhancementPipeline(reader, new([encoder]));
        string output = Path.Combine(_root, "interpolated.mp4");
        string source = Path.Combine(_root, "source.mp4"); File.WriteAllText(source, "original");

        var service = new MediaEnhancementService(interpolators: new ModelProvider<IFrameInterpolator>(interpolator), video: pipeline);
        await service.RunAsync(new(source, output, 4, 2) { UseSuperResolution = false, UseFrameInterpolation = true, OutputFrameRate = 60 });

        Assert.AreEqual(1, interpolator.Loads); Assert.AreEqual(1, interpolator.Runs);
        Assert.IsFalse(interpolator.IsDisposed);
        Assert.AreEqual(new Size(4, 2), encoder.LastSize);
        Assert.AreEqual(60d, encoder.EncodingOptions!.FrameRate);
        Assert.AreEqual("complete", File.ReadAllText(output));
        Assert.AreEqual(reader.Opens, reader.Disposals);
    }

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
        if (unifiedEntry) await new MediaEnhancementService(new ModelProvider<ISuperResolutionModel>(model), video: pipeline).RunAsync(new(source, output, 8, 4));
        else await pipeline.RunAsync(model, source, output, 8, 4, sourceInfo: sourceInfo);
        Assert.AreEqual("original", File.ReadAllText(source)); Assert.AreEqual("complete", File.ReadAllText(output));
        Assert.IsEmpty(Directory.GetDirectories(_root)); Assert.HasCount(2, Directory.GetFiles(_root));
        Assert.AreEqual(2, model.Runs); Assert.AreEqual(unifiedEntry ? 2 : 1, reader.Opens); Assert.AreEqual(reader.Opens, reader.Disposals);
        CollectionAssert.AreEqual(unifiedEntry && reuseSourceInfo ? new[] { false, false, true } : new[] { false, true }, reader.PacketChecks);
    }

    private sealed class Reader : IVideoReader {
        public Exception? InfoError { get; init; }
        public bool ValidResult { get; init; }
        public int ResultWidth { get; init; } = 8;
        public int ResultFrameRate { get; init; } = 30;
        public int ResultFrameCount { get; init; } = 2;
        public bool Empty { get; init; }
        public bool WrongSize { get; init; }
        public int Reads { get; private set; }
        public List<bool> PacketChecks { get; } = [];
        public int Opens { get; private set; }
        public int Disposals { get; private set; }
        public Task<VideoResolutionInfo> ReadInfoAsync(string path, string? previewPath = null, CancellationToken token = default, bool countPackets = false) {
            PacketChecks.Add(countPackets);
            if (InfoError != null) return Task.FromException<VideoResolutionInfo>(InfoError);
            bool result = countPackets && ValidResult;
            int width = result ? ResultWidth : 4;
            var media = JsonSerializer.SerializeToElement(new {
                streams = new[] { new { index = 0, codec_type = "video", width, height = width / 2,
                    avg_frame_rate = result ? $"{ResultFrameRate}/1" : "30/1",
                    nb_frames = result ? ResultFrameCount.ToString() : "2", duration = "0.0666667" } }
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

    private sealed class Model : ISuperResolutionModel {
        public int Loads { get; private set; }
        public bool IsDisposed { get; private set; }
        public bool FailLoading { get; init; }
        public CancellationTokenSource? CancelAfterLoad { get; init; }
        public int Runs { get; private set; }
        public Size LastSize { get; private set; }
        public void LoadModel(string? path = null) {
            Loads++;
            if (FailLoading) throw new IOException("Controlled model loading failure.");
            CancelAfterLoad?.Cancel();
        }
        public Mat Run(Mat source, uint width, uint height, CancellationToken ct = default) {
            ct.ThrowIfCancellationRequested(); Runs++; LastSize = new Size(width, height);
            return new Mat((int)height, (int)width, MatType.CV_8UC3, new Scalar(20, 70, 150));
        }
        public void Dispose() => IsDisposed = true;
    }

    private sealed class Interpolator : IFrameInterpolator {
        public int Loads { get; private set; }
        public int Runs { get; private set; }
        public bool IsDisposed { get; private set; }
        public bool FailLoading { get; init; }
        public CancellationTokenSource? CancelAfterLoad { get; init; }
        public void LoadModel(string? path = null) {
            Loads++;
            if (FailLoading) throw new IOException("Controlled interpolation loading failure.");
            CancelAfterLoad?.Cancel();
        }
        public Mat Interpolate(Mat before, Mat after, float time, CancellationToken token = default) {
            token.ThrowIfCancellationRequested(); Runs++;
            return before.Clone();
        }
        public void Dispose() => IsDisposed = true;
    }

    private sealed class UnavailableInterpolatorProvider(bool waitForCancellation) : IInferenceModelProvider<IFrameInterpolator> {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<InferenceModelLease<IFrameInterpolator>> _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<InferenceModelLease<IFrameInterpolator>> AcquireAsync(bool useGpu, CancellationToken token = default) {
            Started.TrySetResult();
            return waitForCancellation ? _pending.Task.WaitAsync(token)
                : Task.FromException<InferenceModelLease<IFrameInterpolator>>(new IOException("Controlled interpolation acquisition failure."));
        }
    }
}
