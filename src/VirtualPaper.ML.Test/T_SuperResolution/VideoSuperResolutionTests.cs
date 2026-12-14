using OpenCvSharp;
using System.Diagnostics;
using System.Text.RegularExpressions;
using VirtualPaper.ML.FrameInterpolation;
using VirtualPaper.ML.FrameInterpolation.Interfaces;
using VirtualPaper.ML.Inference;
using VirtualPaper.ML.SuperResolution;
using VirtualPaper.ML.SuperResolution.Video;
using VirtualPaper.ML.SuperResolution.Interfaces;

namespace VirtualPaper.ML.Test.T_SuperResolution;

[TestClass]
[DoNotParallelize]
[TestCategory("Integration")]
public partial class VideoSuperResolutionTests {
    private readonly VideoEnhancementPipeline _video = new();
    public TestContext TestContext { get; set; } = null!;
    private string _root = null!;
    [TestInitialize]
    public void Setup() => _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-video-中文 🎬 空格-" + Guid.NewGuid().ToString("N"))).FullName;
    [TestCleanup]
    public void Cleanup() {
        if (TestContext.CurrentTestOutcome == UnitTestOutcome.Failed) {
            string evidence = Directory.CreateDirectory(Path.Combine(TestContext.TestRunResultsDirectory!, "video-failed-" + Guid.NewGuid().ToString("N"))).FullName;
            foreach (string file in Directory.GetFiles(_root)) File.Copy(file, Path.Combine(evidence, Path.GetFileName(file)));
            TestContext.WriteLine("Video failure evidence: " + evidence);
        }
        Directory.Delete(_root, recursive: true);
    }

    [TestMethod]
    public async Task ConcurrentThumbnails_ForTheSameVideoRemainReadable_WhenOneRequestIsCanceled() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = await CreateVideoAsync(false, timeout.Token);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => _video.ReadThumbnailAsync(source, 96, canceled.Token));
        var images = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => _video.ReadThumbnailAsync(source, 96, timeout.Token)));
        foreach (byte[] bytes in images) {
            using var image = Cv2.ImDecode(bytes, ImreadModes.Color);
            Assert.IsFalse(image.Empty()); Assert.AreEqual(96, image.Width);
            CollectionAssert.AreEqual(images[0], bytes);
        }
    }

    [TestMethod]
    [DataRow(".png")]
    [DataRow(".jpg")]
    public async Task SavedPreview_SupportsUnicodePathsAndPreservesFormatAndPixels(string extension) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        string source = await CreateVideoAsync(false, timeout.Token);
        byte[] original = File.ReadAllBytes(source);
        string preview = Path.Combine(_root, "预览 🎨" + extension);
        var info = await _video.ReadInfoAsync(source, preview, timeout.Token);
        byte[] bytes = File.ReadAllBytes(preview);
        byte[] signature = extension == ".png" ? [137, 80, 78, 71] : [255, 216];
        CollectionAssert.AreEqual(signature, bytes[..signature.Length]);
        using var image = Cv2.ImDecode(bytes, ImreadModes.Color);
        Assert.AreEqual(new Size(info.Width, info.Height), image.Size());
        var pixel = Cv2.Mean(image);
        Assert.AreEqual(30d, pixel.Val0, 8); Assert.AreEqual(70d, pixel.Val1, 8); Assert.AreEqual(150d, pixel.Val2, 8);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(source));
        using (File.Open(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        using (File.Open(preview, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
    }

    [TestMethod]
    [DataRow(1u)]
    [DataRow(2u)]
    public async Task FastVideoModel_CompletesRestoreOrUpscaleAndPreservesAudioAndFrames(uint scale) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        string source = await CreateVideoAsync(true, timeout.Token), output = Path.Combine(_root, "fast-output.mp4");
        byte[] original = File.ReadAllBytes(source);
        var before = await _video.ValidateSourceAsync(source, timeout.Token);
        string modelPath = Path.Combine(AppContext.BaseDirectory, "Plugins", "ML", "SuperResolution", "ai_models", SuperResolution.Utils.Fields.FastModelName);
        var models = new InferenceModelProvider<ISuperResolutionModel>(new(true), policy => {
            var model = new Realesrgan(policy, SuperResolution.Utils.Fields.FastModelName);
            try {
                model.LoadModel(modelPath);
                TestContext.WriteLine($"Fast video {scale}x: {model.InferenceState.Device}");
                return model;
            }
            catch { model.Dispose(); throw; }
        });
        var service = new MediaEnhancementService(fastModels: models);
        await service.RunAsync(new(source, output, before.Width * scale, before.Height * scale) {
            Quality = EnhancementQuality.Fast
        }, token: timeout.Token);
        var after = await _video.ValidateSourceAsync(output, timeout.Token);
        Assert.AreEqual((before.Width * scale, before.Height * scale), (after.Width, after.Height));
        Assert.AreEqual(before.FrameCount, after.FrameCount);
        Assert.AreEqual(before.FramesPerSecond, after.FramesPerSecond, 0.01);
        Assert.IsTrue(after.HasAudio);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(source));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RawFrameEncoding_PreservesBt709ColorTags(bool hardware) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string original = await CreateVideoAsync(false, timeout.Token);
        string source = Path.Combine(_root, "bt709-source.mp4"), output = Path.Combine(_root, "bt709-enhanced.mp4");
        await RunMediaToolAsync(["-color_primaries", "bt709", "-color_trc", "bt709", "-i", original,
            "-an", "-c:v", "libx264", "-color_primaries", "bt709", "-color_trc", "bt709",
            "-colorspace", "bt709", "-color_range", "tv", source], timeout.Token);
        var pipeline = new VideoEnhancementPipeline(allowHardwareAcceleration: hardware);
        var before = await pipeline.ValidateSourceAsync(source, timeout.Token);
        Assert.AreEqual("bt709", VideoResolutionInfo.Text(before.PrimaryVideo, "color_primaries"));
        using var model = new ResizeModel();
        await pipeline.RunAsync(model, source, output, 640, 480, outputFrameRate: 60, sourceInfo: before, token: timeout.Token);
        var after = await pipeline.ReadInfoAsync(output, token: timeout.Token);
        foreach (string field in new[] { "color_primaries", "color_transfer", "color_space", "color_range" })
            Assert.AreEqual(VideoResolutionInfo.Text(before.PrimaryVideo, field), VideoResolutionInfo.Text(after.PrimaryVideo, field), field);
        Assert.AreEqual(before.FrameCount * 2, after.FrameCount);
    }

    [TestMethod]
    [DataRow(".mp4")]
    [DataRow(".mov")]
    public async Task ObsStyleTrackNames_ArePreservedWhenCopied(string extension) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string original = await CreateVideoAsync(true, timeout.Token);
        string source = Path.Combine(_root, "named-source" + extension), output = Path.Combine(_root, "named-enhanced" + extension);
        await RunMediaToolAsync(["-i", original, "-map", "0", "-c", "copy",
            "-metadata:s:v:0", "title=simple_video_stream", "-metadata:s:a:0", "title=simple_aac", source], timeout.Token);
        var before = await _video.ValidateSourceAsync(source, timeout.Token);
        Assert.AreEqual("simple_aac", VideoResolutionInfo.Text(VideoResolutionInfo.Child(before.CopiedStreams[0], "tags"), "name"));
        using var model = new ResizeModel();
        await _video.RunAsync(model, source, output, 640, 480, token: timeout.Token, sourceInfo: before);
        var after = await _video.ReadInfoAsync(output, token: timeout.Token);
        Assert.AreEqual("simple_aac", VideoResolutionInfo.Text(VideoResolutionInfo.Child(after.CopiedStreams[0], "tags"), "name"));
    }

    [TestMethod]
    [DataRow(null, false, 18, 0)]
    [DataRow(60, false, 36, 0)]
    [DataRow(60, true, 36, 17)]
    public async Task OneTimesVideo_ChangesFpsWithoutSuperResolutionAndKeepsSizeAudioAndReadableThumbnail(
        int? fps, bool interpolate, int frames, int interpolations) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = await CreateVideoAsync(true, timeout.Token), output = Path.Combine(_root, "one-times.mp4");
        byte[] original = File.ReadAllBytes(source);
        using var middle = new ControlledInterpolator();
        await _video.RunAsync(null, source, output, 320, 240, token: timeout.Token,
            outputFrameRate: fps, interpolator: interpolate ? middle : null);
        var info = await _video.ReadInfoAsync(output, token: timeout.Token);
        Assert.AreEqual((320u, 240u), (info.Width, info.Height));
        Assert.AreEqual((double)(fps ?? 30), info.FramesPerSecond, 0.01);
        Assert.AreEqual(frames, info.FrameCount); Assert.AreEqual(interpolations, middle.Calls);
        Assert.IsTrue(info.HasAudio);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(source));
        byte[] thumbnail = await _video.ReadThumbnailAsync(source, 192, timeout.Token);
        using var decoded = Cv2.ImDecode(thumbnail, ImreadModes.Color);
        Assert.AreEqual(new Size(192, 144), decoded.Size());
        Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    [TestMethod]
    public async Task BundledRife_InTheVideoPipeline_GeneratesAnIntermediateMotionFrame() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = Path.Combine(_root, "moving.mp4");
        await WriteVideoFixtureAsync(source, MovingFrames(), 30, timeout.Token);
        static IEnumerable<Mat> MovingFrames() {
            for (int i = 0; i < 6; i++) {
                using var image = new Mat(64, 96, MatType.CV_8UC3, Scalar.Black);
                using (var patch = new Mat(image, new Rect(8 + 4 * i, 20, 16, 24))) patch.SetTo(Scalar.White);
                yield return image;
            }
        }
        using var rife = new Rife(new(true));
        rife.LoadModel(Path.Combine(AppContext.BaseDirectory, "Plugins", "ML", "FrameInterpolation", "ai_models", "rife_v4.25.onnx"));
        using var model = new ResizeModel();
        string output = Path.Combine(_root, "moving-60.mp4");
        await _video.RunAsync(model, source, output, 192, 128, token: timeout.Token, outputFrameRate: 60, interpolator: rife);
        var info = await _video.ReadInfoAsync(output, token: timeout.Token);
        using var capture = ReadOutputFrames(output, new(192, 128), timeout.Token).GetEnumerator();
        var centers = new List<double>();
        for (int i = 0; i < 3; i++) {
            Assert.IsTrue(capture.MoveNext());
            var frame = capture.Current;
            using var gray = new Mat(); Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
            var mass = Cv2.Moments(gray); centers.Add(mass.M10 / mass.M00);
        }
        Assert.IsGreaterThan(centers[0] + 0.5, centers[1]);
        Assert.IsLessThan(centers[2] - 0.5, centers[1]);
        Assert.AreEqual(60d, info.FramesPerSecond, 0.01); Assert.AreEqual(12, info.FrameCount);
        Assert.AreEqual(11, model.Runs);
        Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    [TestMethod]
    [DataRow(null, false, 18, 18, 0)]
    [DataRow(24, true, 15, 15, 0)]
    [DataRow(30, true, 18, 18, 0)]
    [DataRow(60, false, 36, 18, 0)]
    [DataRow(60, true, 36, 35, 17)]
    public async Task Interpolation_UsesIntermediateTimesOnlyWhenRaisingFps_AndPreservesAudio(
        int? fps, bool interpolate, int frames, int runs, int interpolations) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = await CreateVideoAsync(true, timeout.Token);
        string output = Path.Combine(_root, "interpolation.mp4");
        using var model = new ResizeModel(); using var middle = new ControlledInterpolator();
        await _video.RunAsync(model, source, output, 640, 480, token: timeout.Token,
            outputFrameRate: fps, interpolator: interpolate ? middle : null);
        var info = await _video.ReadInfoAsync(output, token: timeout.Token);
        Assert.AreEqual((double)(fps ?? 30), info.FramesPerSecond, 0.01);
        Assert.AreEqual(frames, info.FrameCount); Assert.AreEqual(runs, model.Runs);
        Assert.AreEqual(interpolations, middle.Calls);
        Assert.IsTrue(info.HasAudio);
        Assert.AreEqual(0.6, info.Duration.TotalSeconds, 0.05);
        Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    [TestMethod]
    [DataRow(2, false, false)]
    [DataRow(3, false, false)]
    [DataRow(2, true, false)]
    [DataRow(2, false, true)]
    public async Task Video_PreservesAllAudioTracksAndTheirLanguages(int audioTracks, bool softwareOnly, bool reuseSourceInfo) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string original = await CreateVideoAsync(true, timeout.Token);
        string source = Path.Combine(_root, "multi-audio.mp4");
        string[] languages = ["eng", "jpn", "fra"];
        var arguments = new List<string> { "-i", original, "-map", "0:v:0" };
        // 重复已编码的 AAC 音轨并分别标注语言，夹具不依赖额外的音频编码器
        for (int i = 0; i < audioTracks; i++) arguments.AddRange(["-map", "0:a:0"]);
        for (int i = 0; i < audioTracks; i++)
            arguments.AddRange([$"-metadata:s:a:{i}", $"language={languages[i]}", $"-disposition:a:{i}", i == 1 ? "default" : "0"]);
        arguments.AddRange(["-c", "copy", source]);
        await RunMediaToolAsync(arguments, timeout.Token);
        byte[] sourceBytes = File.ReadAllBytes(source);
        using var model = new ResizeModel();
        string output = Path.Combine(_root, "enhanced-multi-audio.mp4");
        var pipeline = softwareOnly ? new VideoEnhancementPipeline(new VirtualPaper.ML.SuperResolution.Video.Readers.FfmpegVideoReader(),
            new VideoEncoderSelector([new VirtualPaper.ML.SuperResolution.Video.Encoders.FfmpegVideoEncoder(VirtualPaper.ML.SuperResolution.Video.Encoders.FfmpegEncoderBackend.Software)]), allowHardwareAcceleration: false) : _video;
        var sourceInfo = reuseSourceInfo ? await pipeline.ReadInfoAsync(source, token: timeout.Token) : null;
        await pipeline.RunAsync(model, source, output, 640, 480, token: timeout.Token, sourceInfo: sourceInfo);

        var before = await ReadAudioTracksAsync(source, "source-inspect.mp4", timeout.Token);
        var after = await ReadAudioTracksAsync(output, "output-inspect.mp4", timeout.Token);
        Assert.HasCount(audioTracks, before);
        Assert.HasCount(audioTracks, after);
        CollectionAssert.AreEqual(languages.Take(audioTracks).ToArray(), before.Select(track => track.Language).ToArray());
        StringAssert.Contains(before[1].Description, "(default)");
        // 读取实际文件中的每条音轨，核对数量、顺序、语言、编码参数及默认标记
        CollectionAssert.AreEqual(before, after);
        CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(source));
        Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InterruptedInterpolation_RemovesWorkAndDoesNotAdvanceTheQueue(bool cancel) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var lifetime = new CancellationTokenSource();
        string source = await CreateVideoAsync(false, timeout.Token), output = Path.Combine(_root, "broken-middle.mp4");
        using var model = new ResizeModel();
        using var middle = new ControlledInterpolator { Cancel = cancel ? lifetime : null, Fail = !cancel };
        var task = _video.RunAsync(model, source, output, 641, 481, token: lifetime.Token, outputFrameRate: 60, interpolator: middle);
        if (cancel) await Assert.ThrowsAsync<OperationCanceledException>(() => task.WaitAsync(timeout.Token));
        else await Assert.ThrowsAsync<IOException>(() => task.WaitAsync(timeout.Token));
        Assert.AreEqual(1, model.Runs); Assert.AreEqual(1, middle.Calls);
        Assert.IsFalse(File.Exists(output)); Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    [TestMethod]
    public void SceneCut_DoesNotInterpolateAcrossACompleteFrameChange() {
        using var first = new Mat(67, 113, MatType.CV_8UC3, Scalar.Black);
        using var cut = new Mat(67, 113, MatType.CV_8UC3, Scalar.White);
        using var motion = first.Clone();
        using (var patch = new Mat(motion, new Rect(10, 10, 10, 10))) patch.SetTo(Scalar.White);
        Assert.IsTrue(VideoEnhancementRules.IsSceneCut(first, cut));
        Assert.IsFalse(VideoEnhancementRules.IsSceneCut(first, motion));
    }

    [TestMethod]
    [DataRow(321u, 240u, null, false)]
    [DataRow(320u, 241u, null, false)]
    [DataRow(321u, 241u, null, false)]
    [DataRow(321u, 241u, 60, false)]
    [DataRow(321u, 241u, 60, true)]
    public async Task OddTarget_EnhancesAtRequestedSizeAndEncodesPaddedFramesWithAudio(uint width, uint height, int? fps, bool interpolate) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = await CreateVideoAsync(true, timeout.Token), output = Path.Combine(_root, "padded.mp4");
        byte[] original = File.ReadAllBytes(source);
        Assert.IsTrue(await _video.CanEncodeAsync(width, height, fps ?? 30, token: timeout.Token));
        using var model = new ResizeModel(); using var middle = new ControlledInterpolator();
        await _video.RunAsync(model, source, output, width, height, token: timeout.Token,
            outputFrameRate: fps, interpolator: interpolate ? middle : null);
        var info = await _video.ReadInfoAsync(output, token: timeout.Token);
        Assert.AreEqual(width + (width & 1), info.Width); Assert.AreEqual(height + (height & 1), info.Height);
        Assert.AreEqual(new Size(width, height), model.LastTargetSize);
        Assert.AreEqual(interpolate ? 35 : 18, model.Runs);
        Assert.AreEqual(interpolate ? 17 : 0, middle.Calls);
        Assert.AreEqual(fps == 60 ? 36 : 18, info.FrameCount);
        Assert.AreEqual((double)(fps ?? 30), info.FramesPerSecond, 0.01); Assert.AreEqual(0.6, info.Duration.TotalSeconds, 0.05);
        Assert.IsTrue(info.HasAudio); CollectionAssert.AreEqual(original, File.ReadAllBytes(source));
        using var capture = ReadOutputFrames(output, new(info.Width, info.Height), timeout.Token).GetEnumerator();
        Assert.IsTrue(capture.MoveNext());
        var frame = capture.Current;
        var corner = frame.At<Vec3b>(frame.Height - 1, frame.Width - 1);
        Assert.IsGreaterThan((byte)40, corner.Item1); Assert.IsGreaterThan((byte)100, corner.Item2);
        double firstBlue = Cv2.Mean(frame).Val0, lastBlue = firstBlue;
        int decoded = 1;
        while (capture.MoveNext()) { lastBlue = Cv2.Mean(capture.Current).Val0; decoded++; }
        Assert.AreEqual(info.FrameCount, decoded);
        Assert.IsGreaterThan(firstBlue + 40, lastBlue, "Reused padding must contain the latest enhanced frame.");
        Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    [TestMethod]
    public async Task EightK60_UsesTheBundledHevcEncoder_AndPreservesOriginalContainer() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        string source = Path.Combine(_root, "source-8k.mp4");
        await WriteVideoFixtureAsync(source, ColorFrames(4, new(960, 540), identical: true), 60, timeout.Token);
        Assert.IsTrue(await _video.CanEncodeAsync(7680, 4320, 60, token: timeout.Token));
        using var model = new ResizeModel();
        string output = Path.Combine(_root, "8k60.mp4");
        await _video.RunAsync(model, source, output, 7680, 4320, token: timeout.Token, outputFrameRate: 60);
        var info = await _video.ReadInfoAsync(output, token: timeout.Token);
        Assert.AreEqual(7680u, info.Width); Assert.AreEqual(4320u, info.Height);
        Assert.AreEqual(60d, info.FramesPerSecond, 0.01); Assert.AreEqual(4, info.FrameCount);
        // 四帧完全相同，只增强第一帧；8× 仍完成两级处理，成品保持四帧
        Assert.AreEqual(2, model.Runs);
        int decoded = 0; foreach (var frame in ReadOutputFrames(output, new(7680, 4320), timeout.Token)) decoded++;
        Assert.AreEqual(4, decoded); Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    [TestMethod]
    [DataRow(false, 2)]
    [DataRow(true, 2)]
    [DataRow(false, 8)]
    public async Task Video_PreservesFramesDurationAndAudio(bool audio, int scale) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = await CreateVideoAsync(audio, timeout.Token);
        byte[] original = File.ReadAllBytes(source);
        using var model = new ResizeModel();
        string output = Path.Combine(_root, "result.mp4");
        await _video.RunAsync(model, source, output, (uint)(320 * scale), (uint)(240 * scale), token: timeout.Token);
        var info = await _video.ReadInfoAsync(output, token: timeout.Token);
        Assert.AreEqual((uint)(320 * scale), info.Width); Assert.AreEqual((uint)(240 * scale), info.Height);
        Assert.AreEqual(scale == 8 ? 36 : 18, model.Runs); Assert.AreEqual(18, info.FrameCount);
        Assert.AreEqual(30d, info.FramesPerSecond, 0.1);
        Assert.AreEqual(600d, info.Duration.TotalMilliseconds, 150);
        Assert.AreEqual(audio, info.HasAudio);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(source));
        Assert.IsEmpty(Directory.GetDirectories(_root), "Per-frame intermediates must not survive completion.");
    }

    [TestMethod]
    public async Task SupportedEncoderCheck_DoesNotRunInference() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Assert.IsTrue(await _video.CanEncodeAsync(320, 240, 30, token: timeout.Token));
        Assert.IsFalse(await _video.CanEncodeAsync(16384, 8640, 30, token: timeout.Token));
    }

    [TestMethod]
    public async Task FourK60_UsesTheAvailableEncodingPathAndPreservesTheTimeline() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = Path.Combine(_root, "source-60.mp4");
        await WriteVideoFixtureAsync(source, ColorFrames(4, new(960, 540), identical: true), 60, timeout.Token);
        Assert.IsTrue(await _video.CanEncodeAsync(3840, 2160, 60, token: timeout.Token));
        using var model = new ResizeModel();
        string output = Path.Combine(_root, "4k60.mp4");
        await _video.RunAsync(model, source, output, 3840, 2160, token: timeout.Token, outputFrameRate: 60);
        var info = await _video.ReadInfoAsync(output, token: timeout.Token);
        Assert.AreEqual(3840u, info.Width); Assert.AreEqual(2160u, info.Height);
        Assert.AreEqual(60d, info.FramesPerSecond, 0.01);
        Assert.AreEqual(4, info.FrameCount); Assert.AreEqual(1, model.Runs, "Identical source frames reuse the first enhanced result.");
        Assert.AreEqual(4 / 60d, info.Duration.TotalSeconds, 0.02);
        Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    [TestMethod]
    [DataRow(30d, 60, false, 36, 18)]
    [DataRow(30d, 60, true, 36, 18)]
    [DataRow(60d, 30, false, 9, 9)]
    public async Task SelectedFrameRate_PreservesDurationAndAudioWithoutRedundantInference(
        double sourceFps, int targetFps, bool audio, int expectedFrames, int expectedRuns) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = await CreateVideoAsync(audio, timeout.Token, sourceFps);
        var before = await _video.ReadInfoAsync(source, token: timeout.Token);
        using var model = new ResizeModel();
        string output = Path.Combine(_root, "frame-rate.mp4");
        await _video.RunAsync(model, source, output, 640, 480, token: timeout.Token, outputFrameRate: targetFps);
        var after = await _video.ReadInfoAsync(output, token: timeout.Token);
        Assert.AreEqual((double)targetFps, after.FramesPerSecond, 0.1);
        Assert.AreEqual(expectedFrames, after.FrameCount);
        Assert.AreEqual(expectedRuns, model.Runs);
        Assert.AreEqual(before.Duration.TotalMilliseconds, after.Duration.TotalMilliseconds, 100);
        Assert.AreEqual(audio, after.HasAudio);
        int decoded = 0;
        foreach (var frame in ReadOutputFrames(output, new(640, 480), timeout.Token)) decoded++;
        Assert.AreEqual(expectedFrames, decoded);
    }

    [TestMethod]
    [DataRow(16384u, 8640u)]
    [DataRow(8192u, 8192u)]
    public async Task OversizedVideo_IsRejectedBeforeOpeningFilesOrRunningTheModel(uint width, uint height) {
        using var model = new ResizeModel();
        string output = Path.Combine(_root, "result.mp4");
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _video.RunAsync(model, "missing.mp4", output, width, height));
        Assert.AreEqual(0, model.Runs);
        Assert.IsFalse(File.Exists(output));
        Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    [TestMethod]
    public async Task CancelDuringFrame_DrainsInferenceAndRemovesPartialVideo() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = await CreateVideoAsync(false, timeout.Token);
        using var cancel = new CancellationTokenSource();
        using var model = new ResizeModel { CancelOnRun = cancel };
        string output = Path.Combine(_root, "cancelled.mp4");
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            _video.RunAsync(model, source, output, 640, 480, token: cancel.Token).WaitAsync(timeout.Token));
        Assert.AreEqual(1, model.Runs);
        Assert.IsFalse(File.Exists(output));
        Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    [TestMethod]
    [DataRow(".mov", "mp4v", false)]
    [DataRow(".mkv", "mp4v", false)]
    [DataRow(".avi", "MJPG", false)]
    [DataRow(".wmv", "WMV2", false)]
    [DataRow(".asf", "WMV2", false)]
    [DataRow(".3gp", "mp4v", false)]
    [DataRow(".3g2", "mp4v", false)]
    [DataRow(".wmv", "WMV2", true)]
    [DataRow(".avi", "MJPG", true)]
    public async Task CommonContainer_DecodesEnhancesAndPreservesSource(string extension, string codec, bool softwareOnly) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = Path.Combine(_root, "source" + extension);
        string fixture = codec switch { "mp4v" => "mpeg4.mp4", "MJPG" => "mjpeg.avi", "WMV2" => "wmv2.wmv", _ => throw new ArgumentException(codec) };
        await RunMediaToolAsync(["-i", Fixture(fixture), "-map", "0:v:0", "-c", "copy", source], timeout.Token);
        byte[] original = File.ReadAllBytes(source);
        string preview = Path.Combine(_root, "preview.png");
        var input = await _video.ReadInfoAsync(source, preview, timeout.Token);
        Assert.AreEqual(codec switch { "mp4v" => "mpeg4", "MJPG" => "mjpeg", _ => "wmv2" }, input.PrimaryVideo.GetProperty("codec_name").GetString());
        Assert.AreEqual(160u, input.Width); Assert.AreEqual(120u, input.Height);
        Assert.AreEqual(6, input.FrameCount); Assert.IsFalse(input.HasAudio);
        using (var image = Cv2.ImDecode(File.ReadAllBytes(preview), ImreadModes.Color)) Assert.AreEqual(new Size(160, 120), image.Size());
        byte[] thumbnail = await _video.ReadThumbnailAsync(source, 96, timeout.Token);
        using (var image = Cv2.ImDecode(thumbnail, ImreadModes.Color)) Assert.AreEqual(new Size(96, 72), image.Size());
        using var model = new ResizeModel();
        string output = Path.Combine(_root, "result" + extension);
        await (softwareOnly ? new VideoEnhancementPipeline(allowHardwareAcceleration: false) : _video).RunAsync(model, source, output, 320, 240, token: timeout.Token);
        var result = await _video.ReadInfoAsync(output, token: timeout.Token);
        Assert.AreEqual(320u, result.Width); Assert.AreEqual(240u, result.Height);
        Assert.AreEqual(6, result.FrameCount); Assert.AreEqual(6, model.Runs);
        int count = 0;
        foreach (var frame in ReadOutputFrames(output, new(320, 240), timeout.Token)) count++;
        Assert.AreEqual(6, count, "All frames must remain decodable after packaging.");
        if (extension is ".wmv" or ".asf") {
            // ASF 使用毫秒时间基，33ms 的单帧间隔可能被报告为 30.303fps
            Assert.IsLessThanOrEqualTo(0.001, Math.Abs(1 / 30d - 1 / result.FramesPerSecond));
        }
        else Assert.AreEqual(30d, result.FramesPerSecond, 0.1);
        Assert.AreEqual(input.Duration.TotalMilliseconds, result.Duration.TotalMilliseconds, 100);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(source));
        Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    [TestMethod]
    public async Task M4vInput_PreservesItsSourceAndAudio() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string mp4 = await CreateVideoAsync(true, timeout.Token);
        // M4V 与 MP4 同属 MPEG-4 容器；保留原始容器字节，只使用其另一常见扩展名
        string source = Path.Combine(_root, "source.m4v");
        File.Copy(mp4, source);
        byte[] original = File.ReadAllBytes(source);
        string output = Path.Combine(_root, "m4v-result.m4v");
        using var model = new ResizeModel();
        await _video.RunAsync(model, source, output, 640, 480, token: timeout.Token);
        Assert.IsTrue((await _video.ReadInfoAsync(output, token: timeout.Token)).HasAudio);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(source));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task WmvInput_PreservesAudioDuringEnhancement(bool softwareOnly) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = Path.Combine(_root, "with-audio.wmv");
        File.Copy(Fixture("wmv2-wma.wmv"), source);
        CheckReleased("fixture");
        // ASF 的快速元数据帧数可能由时长估算，实际帧数使用完整解码统计验证
        var input = await _video.ValidateSourceAsync(source, timeout.Token);
        CheckReleased("metadata");
        Assert.IsTrue(input.HasAudio);
        byte[] original = File.ReadAllBytes(source);
        using var model = new ResizeModel();
        string output = Path.Combine(_root, "wmv-result.wmv");
        await (softwareOnly ? new VideoEnhancementPipeline(allowHardwareAcceleration: false) : _video).RunAsync(model, source, output, 640, 480, token: timeout.Token);
        CheckReleased("enhancement");
        var result = await _video.ValidateSourceAsync(output, timeout.Token);
        Assert.IsTrue(result.HasAudio);
        static string AudioCodec(VideoResolutionInfo info) => info.Streams.Single(stream => stream.GetProperty("codec_type").GetString() == "audio").GetProperty("codec_name").GetString()!;
        Assert.AreEqual("wmav2", AudioCodec(input));
        Assert.AreEqual(AudioCodec(input), AudioCodec(result), "Original-container export must not transcode WMA to AAC.");
        Assert.AreEqual(18, result.FrameCount);
        Assert.AreEqual(18, model.Runs);
        Assert.AreEqual(input.Duration.TotalMilliseconds, result.Duration.TotalMilliseconds, 100);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(source));

        void CheckReleased(string stage) {
            try { using var check = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.None); }
            catch (IOException ex) { throw new IOException($"Video source is still locked after {stage}.", ex); }
        }
    }

    [TestMethod]
    public async Task FailedFrame_RemovesPartialVideoAndAllowsRetry() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = await CreateVideoAsync(false, timeout.Token);
        string output = Path.Combine(_root, "retry.mp4");
        using (var broken = new ResizeModel { FailOnRun = 2 })
            await Assert.ThrowsAsync<IOException>(() => _video.RunAsync(broken, source, output, 640, 480, token: timeout.Token));
        Assert.IsFalse(File.Exists(output));
        Assert.IsEmpty(Directory.GetDirectories(_root));
        using var model = new ResizeModel();
        await _video.RunAsync(model, source, output, 640, 480, token: timeout.Token);
        Assert.AreEqual(18, model.Runs);
        Assert.AreEqual(640u, (await _video.ReadInfoAsync(output, token: timeout.Token)).Width);
    }

    [TestMethod]
    public async Task ExistingOutput_IsNeverOverwritten() {
        string output = Path.Combine(_root, "existing.mp4");
        File.WriteAllText(output, "existing");
        using var model = new ResizeModel();
        await Assert.ThrowsAsync<IOException>(() => _video.RunAsync(model, "missing.mp4", output, 128, 96));
        Assert.AreEqual("existing", File.ReadAllText(output));
        Assert.AreEqual(0, model.Runs);
    }

    [TestMethod]
    public async Task OutputCreatedDuringEnhancement_IsNotOverwrittenOrDeleted() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string source = await CreateVideoAsync(false, timeout.Token);
        string output = Path.Combine(_root, "race.mp4");
        using var model = new ResizeModel { CreateConflictingOutput = output };
        await Assert.ThrowsAsync<IOException>(() => _video.RunAsync(model, source, output, 640, 480, token: timeout.Token));
        Assert.AreEqual("Created by another operation", await File.ReadAllTextAsync(output, timeout.Token));
        Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    [TestMethod]
    [DataRow(".mp4")]
    [DataRow(".mkv")]
    public async Task UnifiedOutput_PreservesChaptersSubtitlesAttachmentsAndMetadata(string extension) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string original = await CreateVideoAsync(true, timeout.Token);
        string metadata = Path.Combine(_root, "chapters.ffmeta"), subtitle = Path.Combine(_root, "captions.srt"), attachment = Path.Combine(_root, "notes.txt");
        await File.WriteAllTextAsync(metadata, ";FFMETADATA1\ntitle=Keep this title\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=600\ntitle=Introduction\n", timeout.Token);
        await File.WriteAllTextAsync(subtitle, "1\n00:00:00,050 --> 00:00:00,550\nHello world\n", timeout.Token);
        await File.WriteAllTextAsync(attachment, "Keep this attachment", timeout.Token);
        string source = Path.Combine(_root, "rich" + extension), output = Path.Combine(_root, "rich-enhanced" + extension);
        var args = new List<string> { "-i", original, "-i", metadata };
        if (extension == ".mkv") args.AddRange(["-i", subtitle]);
        args.AddRange(["-map", "0", "-map_metadata", "1", "-map_chapters", "1", "-c", "copy"]);
        if (extension == ".mkv") args.AddRange(["-map", "2:s:0", "-metadata:s:s:0", "language=eng", "-disposition:s:0", "forced", "-attach", attachment, "-metadata:s:t:0", "mimetype=text/plain"]);
        args.Add(source); await RunMediaToolAsync(args, timeout.Token);
        byte[] bytes = File.ReadAllBytes(source); using var model = new ResizeModel();
        await _video.RunAsync(model, source, output, 640, 480, token: timeout.Token);
        var before = await _video.ReadInfoAsync(source, token: timeout.Token); var after = await _video.ReadInfoAsync(output, token: timeout.Token);
        Assert.HasCount(1, VideoResolutionInfo.Items(after.Media, "chapters"));
        Assert.AreEqual("Keep this title", VideoResolutionInfo.Text(VideoResolutionInfo.Child(VideoResolutionInfo.Child(after.Media, "format"), "tags"), "title"));
        Assert.HasCount(before.CopiedStreams.Length, after.CopiedStreams);
        if (extension == ".mkv") {
            Assert.IsTrue(after.CopiedStreams.Any(stream => VideoResolutionInfo.Text(stream, "codec_type") == "subtitle"));
            Assert.IsTrue(after.CopiedStreams.Any(stream => VideoResolutionInfo.Text(stream, "codec_type") == "attachment"));
        }
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(source));
        Assert.IsEmpty(Directory.GetDirectories(_root)); Assert.IsEmpty(Directory.GetFiles(_root, "*.png"));
    }

    [TestMethod]
    [DataRow("rotation")]
    [DataRow("offset")]
    [DataRow("aspect")]
    public async Task UnifiedOutput_PreservesDisplayAndTrackTiming(string change) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string original = await CreateVideoAsync(true, timeout.Token);
        string source = Path.Combine(_root, "display.mp4"), output = Path.Combine(_root, "display-enhanced.mp4");
        var args = new List<string>();
        if (change == "rotation") args.AddRange(["-display_rotation:v:0", "90"]);
        args.AddRange(["-i", original]);
        if (change == "offset") args.AddRange(["-itsoffset", "0.2", "-i", original, "-map", "1:v:0", "-map", "0:a:0"]);
        else args.AddRange(["-map", "0"]);
        args.AddRange(["-c", "copy"]);
        if (change == "aspect") args.AddRange(["-aspect:v:0", "2"]);
        args.Add(source); await RunMediaToolAsync(args, timeout.Token);
        var before = await _video.ReadInfoAsync(source, token: timeout.Token);
        if (change == "rotation") { Assert.AreEqual(240u, before.Width); Assert.AreEqual(320u, before.Height); }
        if (change == "offset") Assert.AreEqual(0.2, before.StartOffset, 0.002);
        if (change == "aspect") Assert.AreEqual(1.5, before.PixelAspectRatio, 0.002);
        using var model = new ResizeModel();
        await _video.RunAsync(model, source, output, before.Width * 2, before.Height * 2, token: timeout.Token);
        var after = await _video.ReadInfoAsync(output, token: timeout.Token);
        Assert.AreEqual(before.Width * 2, after.Width); Assert.AreEqual(before.Height * 2, after.Height);
        Assert.AreEqual(before.FrameCount, after.FrameCount);
        Assert.AreEqual(before.PixelAspectRatio, after.PixelAspectRatio, 0.002);
        Assert.AreEqual(before.StartOffset, after.StartOffset, 0.002);
        Assert.IsEmpty(Directory.GetDirectories(_root));
    }

    private async Task<(string Language, string Description)[]> ReadAudioTracksAsync(string input, string probeName, CancellationToken token) {
        // 独立读取 FFmpeg 的输入清单核对音轨，不依赖被测 FFprobe 清单解析逻辑
        string details = await RunMediaToolAsync(["-i", input, "-map", "0:v:0", "-c", "copy", Path.Combine(_root, probeName)], token);
        string inputDetails = details.Split("Output #0", StringSplitOptions.None)[0];
        return Regex.Matches(inputDetails, @"Stream #0:\d+[^\r\n]*?\((?<language>eng|jpn|fra)\): Audio: (?<description>[^\r\n]+)")
            .Select(match => (match.Groups["language"].Value, match.Groups["description"].Value)).ToArray();
    }

    private static async Task<string> RunMediaToolAsync(IEnumerable<string> arguments, CancellationToken token) {
        var start = new ProcessStartInfo(FfmpegTools.ExecutablePath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string argument in new[] { "-nostdin", "-hide_banner", "-n" }.Concat(arguments)) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("The media fixture tool could not be started.");
        var errors = process.StandardError.ReadToEndAsync();
        try {
            await process.WaitForExitAsync(token);
            string details = await errors;
            Assert.AreEqual(0, process.ExitCode, details);
            return details;
        }
        finally {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync();
            await errors;
        }
    }

    private async Task<string> CreateVideoAsync(bool audio, CancellationToken token, double frameRate = 30) {
        string videoPath = Path.Combine(_root, "video.mp4");
        await WriteVideoFixtureAsync(videoPath, ColorFrames(18, new(320, 240)), frameRate, token);
        if (!audio) return videoPath;
        string output = Path.Combine(_root, "source.mp4");
        await RunMediaToolAsync(["-i", videoPath, "-i", Fixture("tone.m4a"), "-map", "0:v:0", "-map", "1:a:0", "-c", "copy", "-shortest", output], token);
        return output;
    }

    private sealed class ControlledInterpolator : IFrameInterpolator {
        public int Calls { get; private set; }
        public CancellationTokenSource? Cancel { get; init; }
        public bool Fail { get; init; }
        public void LoadModel(string? path = null) { }
        public Mat Interpolate(Mat before, Mat after, float time, CancellationToken token = default) {
            Calls++;
            if (Fail) throw new IOException("Controlled interpolation failure");
            Cancel?.Cancel(); token.ThrowIfCancellationRequested();
            var frame = new Mat(); Cv2.AddWeighted(before, 1 - time, after, time, 0, frame); return frame;
        }
        public void Dispose() { }
    }

    private sealed class ResizeModel : ISuperResolutionModel {
        public int Runs { get; private set; }
        public Size LastTargetSize { get; private set; }
        public CancellationTokenSource? CancelOnRun { get; init; }
        public int FailOnRun { get; init; }
        public string? CreateConflictingOutput { get; init; }
        public void LoadModel(string? path = null) { }
        public Mat Run(Mat source, uint width, uint height, CancellationToken ct = default) {
            ct.ThrowIfCancellationRequested(); Runs++;
            LastTargetSize = new Size(width, height);
            if (Runs == 1 && CreateConflictingOutput != null) File.WriteAllText(CreateConflictingOutput, "Created by another operation");
            if (Runs == FailOnRun) throw new IOException("Controlled frame failure.");
            var resized = new Mat(); Cv2.Resize(source, resized, new Size(width, height));
            CancelOnRun?.Cancel(); return resized;
        }
        public void Dispose() { }
    }
}
