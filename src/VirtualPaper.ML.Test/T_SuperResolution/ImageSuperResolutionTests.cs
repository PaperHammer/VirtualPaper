using OpenCvSharp;
using VirtualPaper.ML.Test.Infrastructure;
using VirtualPaper.ML.Inference;
using VirtualPaper.ML.SuperResolution;
using VirtualPaper.ML.SuperResolution.Image;
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.Common.Utils.Files;

namespace VirtualPaper.ML.Test.T_SuperResolution;

[TestClass]
public class ImageSuperResolutionTests {
    private string _root = null!;
    [TestInitialize]
    public void Setup() => _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-scale-" + Guid.NewGuid().ToString("N"))).FullName;
    [TestCleanup]
    public async Task Cleanup() {
        // 隔离目录清理允许一次短重试；持续占用仍失败，不改变各用例的资源释放断言
        Assert.IsTrue(await FileUtil.TryDeleteDirectoryAsync(_root, initialDelay: 0, retryDelay: 200),
            "The image test directory is still in use after cleanup retry.");
    }

    [TestMethod]
    [DataRow("success")]
    [DataRow("load-failure")]
    [DataRow("inference-failure")]
    [DataRow("cancel")]
    public async Task TaskOwnedModel_IsDisposedWhenTheOperationEnds(string outcome) {
        using var lifetime = new CancellationTokenSource();
        FrameModel? created = null;
        var provider = new InferenceModelProvider<ISuperResolutionModel>(new(true), _ => created = new FrameModel {
            FailLoading = outcome == "load-failure", FailOnSecond = outcome == "inference-failure",
            CancelAfterFirst = outcome == "cancel" ? lifetime : null
        });
        var operation = new MediaEnhancementService(provider).RunAsync(
            new(Source(), Path.Combine(_root, "result.png"), 256, 192), token: lifetime.Token);
        if (outcome == "success") await operation;
        else if (outcome == "cancel") await Assert.ThrowsAsync<OperationCanceledException>(() => operation);
        else await Assert.ThrowsAsync<IOException>(() => operation);

        Assert.IsNotNull(created);
        Assert.AreEqual(1, created.LoadCount);
        Assert.IsTrue(created.IsDisposed, "The task must release native resources on every completion path.");
    }

    [TestMethod]
    public async Task ImageAlwaysUsesQuality_EvenWhenTheRequestSpecifiesFast() {
        using var quality = new FrameModel(); using var fast = new FrameModel();
        var qualityModels = new ModelProvider<ISuperResolutionModel>(quality);
        var fastModels = new ModelProvider<ISuperResolutionModel>(fast);
        await new MediaEnhancementService(qualityModels, fastModels: fastModels).RunAsync(
            new(Source(), Path.Combine(_root, "image.png"), 64, 48) { Quality = EnhancementQuality.Fast });
        Assert.AreEqual(1, qualityModels.Acquisitions); Assert.AreEqual(1, qualityModels.Releases);
        Assert.AreEqual(0, fastModels.Acquisitions); Assert.IsEmpty(fast.Calls);
    }

    [TestMethod]
    public async Task UnknownQuality_IsRejectedBeforeAcquiringAnyModel() {
        using var model = new FrameModel();
        var models = new ModelProvider<ISuperResolutionModel>(model);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new MediaEnhancementService(models).RunAsync(
            new(Source(), Path.Combine(_root, "image.png"), 64, 48) { Quality = (EnhancementQuality)99 }));
        Assert.AreEqual(0, models.Acquisitions);
    }

    [TestMethod]
    [TestCategory("Integration")]
    [DataRow(false)]
    [DataRow(true)]
    public void FastWeights_RunWithCpuAndRequestedGpu_WithoutChangingTheSource(bool useGpu) {
        string path = Path.Combine(AppContext.BaseDirectory, "Plugins", "ML", "SuperResolution", "ai_models", SuperResolution.Utils.Fields.FastModelName);
        using var model = new Realesrgan(new(useGpu), SuperResolution.Utils.Fields.FastModelName);
        model.LoadModel(path);
        using var input = Cv2.ImRead(Source()); using var original = input.Clone();
        using var result = model.Run(input, 64, 48);
        Assert.AreEqual(new Size(64, 48), result.Size()); Assert.AreEqual(MatType.CV_8UC3, result.Type());
        Assert.AreEqual(0d, Cv2.Norm(input, original));
        Assert.AreEqual(useGpu, model.InferenceState.HardwareAccelerationEnabled);
        Assert.AreNotEqual(InferenceDevice.Uninitialized, model.InferenceState.Device);
        Console.WriteLine($"Fast model: GPU requested={useGpu}; actual backend={model.InferenceState.Device}; reason={model.InferenceState.Reason}");
        if (!useGpu) Assert.AreEqual(InferenceDevice.Cpu, model.InferenceState.Device);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnifiedEntry_RejectsSourceOrExistingOutputBeforeAcquiringModel(bool targetIsSource) {
        string input = Source(), output = targetIsSource ? input : Path.Combine(_root, "existing.png");
        if (!targetIsSource) File.WriteAllBytes(output, [10, 20, 30]);
        byte[] sourceBytes = File.ReadAllBytes(input), outputBytes = File.ReadAllBytes(output);
        using var model = new FrameModel();
        var provider = new ModelProvider<ISuperResolutionModel>(model);

        await Assert.ThrowsAsync<IOException>(() => new MediaEnhancementService(provider).RunAsync(new(input, output, 64, 48)));

        Assert.AreEqual(0, provider.Acquisitions); Assert.AreEqual(0, model.LoadCount);
        Assert.IsEmpty(model.Calls);
        CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(input));
        CollectionAssert.AreEqual(outputBytes, File.ReadAllBytes(output));
        Assert.HasCount(targetIsSource ? 1 : 2, Directory.GetFiles(_root));
    }

    [TestMethod]
    [DataRow("success")]
    [DataRow("load-failure")]
    [DataRow("inference-failure")]
    [DataRow("cancel")]
    public async Task UnifiedEntry_AlwaysReleasesLeaseAndInferenceSubscriptions(string outcome) {
        string input = Source(), output = Path.Combine(_root, "lifetime.png");
        using var lifetime = new CancellationTokenSource();
        using var model = new FrameModel {
            FailLoading = outcome == "load-failure", FailOnSecond = outcome == "inference-failure",
            CancelAfterFirst = outcome == "cancel" ? lifetime : null
        };
        var provider = new ModelProvider<ISuperResolutionModel>(model);
        var progress = new ProgressRecorder();
        var operation = new MediaEnhancementService(provider).RunAsync(new(input, output, 256, 192), progress, lifetime.Token);
        if (outcome == "success") await operation;
        else if (outcome == "cancel") await Assert.ThrowsAsync<OperationCanceledException>(() => operation);
        else await Assert.ThrowsAsync<IOException>(() => operation);
        Assert.AreEqual(1, provider.Acquisitions); Assert.AreEqual(1, provider.Releases);
        Assert.IsFalse(model.IsDisposed);
        Assert.IsNotEmpty(progress.States);
        int count = progress.States.Count;
        model.ChangeState(new(true, InferenceDevice.DirectML, InferenceSelectionReason.GpuPreferred));
        Assert.HasCount(count, progress.States, "A completed operation must unsubscribe from a pooled model.");
        if (outcome != "success") CollectionAssert.DoesNotContain(progress.Values, 100d);
    }

    [TestMethod]
    public async Task EnhanceImage_LoadsModelAndUsesSharedStagesWithoutTakingOwnership() {
        string input = Source(), output = Path.Combine(_root, "enhanced.png");
        byte[] original = File.ReadAllBytes(input);
        using var model = new FrameModel();

        var provider = new ModelProvider<ISuperResolutionModel>(model);
        await new MediaEnhancementService(provider).RunAsync(new(input, output, 256, 192));
        Assert.AreEqual(1, provider.Releases);

        Assert.AreEqual(1, model.LoadCount);
        Assert.HasCount(2, model.Calls);
        Assert.IsTrue(model.Calls.All(call => call.Output.IsDisposed));
        Assert.IsFalse(model.IsDisposed, "The caller retains ownership of the model or its lease.");
        using var actual = Cv2.ImRead(output);
        Assert.AreEqual(new Size(256, 192), actual.Size());
        CollectionAssert.AreEqual(original, File.ReadAllBytes(input));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EnhanceImage_CancellationBeforeOrDuringLoad_DoesNotInferOrWrite(bool beforeLoad) {
        string input = Source(), output = Path.Combine(_root, "canceled.png");
        using var lifetime = new CancellationTokenSource();
        using var model = new FrameModel { CancelAfterLoad = beforeLoad ? null : lifetime };
        if (beforeLoad) lifetime.Cancel();

        var provider = new ModelProvider<ISuperResolutionModel>(model);
        await Assert.ThrowsAsync<OperationCanceledException>(() => new MediaEnhancementService(provider)
            .RunAsync(new(input, output, 64, 48), token: lifetime.Token));
        Assert.AreEqual(beforeLoad ? 0 : 1, provider.Releases);

        Assert.AreEqual(beforeLoad ? 0 : 1, model.LoadCount);
        Assert.IsEmpty(model.Calls);
        Assert.IsFalse(model.IsDisposed);
        Assert.IsFalse(File.Exists(output));
        Assert.HasCount(1, Directory.GetFiles(_root));
    }

    [TestMethod]
    public async Task EnhanceImage_LoadFailure_DoesNotInferWriteOrDisposeCallerModel() {
        string input = Source(), output = Path.Combine(_root, "failed.png");
        byte[] original = File.ReadAllBytes(input);
        using var model = new FrameModel { FailLoading = true };

        var provider = new ModelProvider<ISuperResolutionModel>(model);
        await Assert.ThrowsAsync<IOException>(() => new MediaEnhancementService(provider).RunAsync(new(input, output, 64, 48)));
        Assert.AreEqual(1, provider.Releases);

        Assert.AreEqual(1, model.LoadCount);
        Assert.IsEmpty(model.Calls);
        Assert.IsFalse(model.IsDisposed);
        Assert.IsFalse(File.Exists(output));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(input));
    }

    [TestMethod]
    public async Task OneTimesWithoutModel_CopiesOriginalBytesIncludingAlphaAndPreservesSource() {
        string source = Path.Combine(_root, "transparent.png"), output = Path.Combine(_root, "copied.png");
        using (var image = new Mat(24, 32, MatType.CV_8UC4, new Scalar(40, 70, 150, 80))) image.ImWrite(source);
        byte[] original = File.ReadAllBytes(source);
        await new MediaEnhancementService().RunAsync(new(source, output, 32, 24) { UseSuperResolution = false });
        CollectionAssert.AreEqual(original, File.ReadAllBytes(output));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(source));
        await Assert.ThrowsAsync<ArgumentException>(() => new MediaEnhancementService().RunAsync(new(source,
            Path.Combine(_root, "wrong-size.png"), 64, 48) { UseSuperResolution = false }));
        Assert.HasCount(2, Directory.GetFiles(_root));
    }

    [TestMethod]
    public void FrameWithoutModel_ClonesPixelsAndDoesNotShareSourceLifetime() {
        using var source = new Mat(2, 4, MatType.CV_8UC3, new Scalar(40, 70, 150));
        using var result = ImageSuperResolution.Run(null, source, 4, 2);
        Assert.AreEqual(0d, Cv2.Norm(source, result));
        result.SetTo(Scalar.Black);
        Assert.AreEqual(new Vec3b(40, 70, 150), source.At<Vec3b>(0, 0));
        Assert.Throws<ArgumentException>(() => ImageSuperResolution.Run(null, source, 8, 4));
    }

    [TestMethod]
    [DataRow(1920u, 1080u, 0, 2560u, 1440u)]
    [DataRow(1920u, 1080u, 1, 3840u, 2160u)]
    [DataRow(1920u, 1080u, 2, 6144u, 3456u)]
    [DataRow(1920u, 1080u, 3, 7680u, 4320u)]
    [DataRow(1080u, 1920u, 3, 4320u, 7680u)]
    [DataRow(800u, 600u, 0, 1920u, 1440u)]
    [DataRow(2400u, 1000u, 1, 3840u, 1600u)]
    public void ResolutionPreset_FitsTheBoxWithoutCroppingOrStretching(uint width, uint height, int preset, uint expectedWidth, uint expectedHeight) {
        Assert.IsTrue(SuperResolutionSizing.TryGetPresetTargetSize(width, height, preset, out uint w, out uint h));
        Assert.AreEqual(expectedWidth, w); Assert.AreEqual(expectedHeight, h);
    }

    [TestMethod]
    public void NonPowerOfTwoTarget_UsesBoundedStagesAndRemovesEveryIntermediate() {
        string input = Source(), output = Path.Combine(_root, "preset.png");
        using var engine = new FrameModel();
        ImageSuperResolution.RunAndSave(engine, input, output, 640, 480);
        Assert.HasCount(3, engine.Calls);
        using var actual = Cv2.ImRead(output);
        Assert.AreEqual(new Size(640, 480), actual.Size());
        Assert.HasCount(2, Directory.GetFiles(_root));
    }

    [TestMethod]
    [DataRow(1, 1, false)]
    [DataRow(2, 1, false)]
    [DataRow(4, 1, false)]
    [DataRow(8, 2, false)]
    [DataRow(1, 1, true)]
    [DataRow(2, 1, true)]
    [DataRow(4, 1, true)]
    [DataRow(8, 2, true)]
    public async Task Scale_UsesModelStagesAndKeepsSourceUnchanged(int scale, int stages, bool unifiedEntry) {
        string input = Source(), output = Path.Combine(_root, "result.png");
        byte[] original = File.ReadAllBytes(input);
        using var engine = new FrameModel();
        var progress = new ProgressRecorder();
        if (unifiedEntry) await new MediaEnhancementService(new ModelProvider<ISuperResolutionModel>(engine))
            .RunAsync(new(input, output, (uint)(32 * scale), (uint)(24 * scale)), progress);
        else {
            await Task.Run(() => ImageSuperResolution.RunAndSave(engine, input, output, (uint)(32 * scale), (uint)(24 * scale)));
            progress.Report(new(Percentage: 100));
        }
        CollectionAssert.AreEqual(unifiedEntry ? new[] { 0d, 100d } : new[] { 100d }, progress.Values);
        Assert.HasCount(stages, engine.Calls);
        if (scale == 8) {
            Assert.AreEqual(new Size(64, 48), engine.Calls[0].Size);
            Assert.AreSame(engine.Calls[0].Output, engine.Calls[1].Input);
            Assert.AreEqual(new Size(256, 192), engine.Calls[1].Size);
            Assert.IsTrue(engine.Calls[0].Output.IsDisposed);
        }
        using var actual = Cv2.ImRead(output);
        Assert.AreEqual(new Size(32 * scale, 24 * scale), actual.Size());
        CollectionAssert.AreEqual(original, File.ReadAllBytes(input));
        Assert.HasCount(2, Directory.GetFiles(_root));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task InterruptedHighScale_RemovesIntermediateAndDoesNotReportCompletion(bool cancel, bool unifiedEntry) {
        string input = Source(), output = Path.Combine(_root, "result.png");
        using var lifetime = new CancellationTokenSource();
        using var engine = new FrameModel { CancelAfterFirst = cancel ? lifetime : null, FailOnSecond = !cancel };
        var progress = new ProgressRecorder();
        var processing = unifiedEntry
            ? new MediaEnhancementService(new ModelProvider<ISuperResolutionModel>(engine)).RunAsync(new(input, output, 256, 192), progress, lifetime.Token)
            : Task.Run(() => ImageSuperResolution.RunAndSave(engine, input, output, 256, 192, lifetime.Token), lifetime.Token);
        if (cancel) await Assert.ThrowsAsync<OperationCanceledException>(() => processing);
        else await Assert.ThrowsAsync<IOException>(() => processing);
        CollectionAssert.AreEqual(unifiedEntry ? new[] { 0d } : Array.Empty<double>(), progress.Values);
        Assert.HasCount(cancel ? 1 : 2, engine.Calls);
        Assert.HasCount(1, Directory.GetFiles(_root));
        Assert.IsTrue(File.Exists(input)); Assert.IsFalse(File.Exists(output));
    }

    [TestMethod]
    [TestCategory("Integration")]
    public void BundledCpuModel_ExecutesEightTimesAndRestoresIntermediateLifetime() {
        string path = Path.Combine(AppContext.BaseDirectory, "Plugins", "ML", "SuperResolution", "ai_models", "realesrgan_x4plus_dynamic.onnx");
        if (!File.Exists(path)) Assert.Inconclusive("The bundled Real-ESRGAN model is required.");
        string source = Source(), output = Path.Combine(_root, "real-eight.png");
        byte[] original = File.ReadAllBytes(source);
        using var model = new Realesrgan(); model.LoadModel(path);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        ImageSuperResolution.RunAndSave(model, source, output, 256, 192, timeout.Token);
        using var actual = Cv2.ImRead(output);
        Assert.AreEqual(new Size(256, 192), actual.Size());
        CollectionAssert.AreEqual(original, File.ReadAllBytes(source));
        Assert.HasCount(2, Directory.GetFiles(_root));
    }

    [TestMethod]
    [DataRow(0u, 100u, 8)]
    [DataRow(uint.MaxValue, 100u, 8)]
    [DataRow(2000u, 2000u, 8)]
    [DataRow(100u, 100u, 16)]
    public void InvalidOrOversizedTargets_AreRejectedWithoutOverflow(uint width, uint height, int scale) {
        Assert.IsFalse(SuperResolutionSizing.TryGetTargetSize(width, height, scale, out uint w, out uint h));
        Assert.AreEqual(0u, w); Assert.AreEqual(0u, h);
    }

    [TestMethod]
    [TestCategory("Integration")]
    public async Task MemoryAndFileEntry_ProduceIdenticalPixelsAndDoNotMutateTheInput() {
        string source = Source(), output = Path.Combine(_root, "same.png");
        using var model = new Realesrgan(new(false));
        model.LoadModel(Path.Combine(AppContext.BaseDirectory, "Plugins", "ML", "SuperResolution", "ai_models", "realesrgan_x4plus_dynamic.onnx"));
        using var input = Cv2.ImRead(source); using var original = input.Clone();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var memory = ImageSuperResolution.Run(model, input, 64, 48, timeout.Token);
        var provider = new ModelProvider<ISuperResolutionModel>(model);
        await new MediaEnhancementService(provider).RunAsync(new(source, output, 64, 48) { UseGpu = false }, token: timeout.Token);
        Assert.AreEqual(1, provider.Acquisitions); Assert.AreEqual(1, provider.Releases);
        using var file = Cv2.ImRead(output);
        Assert.AreEqual(0d, Cv2.Norm(input, original)); Assert.AreEqual(0d, Cv2.Norm(memory, file));
        Assert.HasCount(2, Directory.GetFiles(_root));
    }

    [TestMethod]
    [DataRow(".png", false, 1)]
    [DataRow(".png", false, 2)]
    [DataRow(".png", true, 1)]
    [DataRow(".png", true, 2)]
    [DataRow(".tiff", false, 1)]
    [DataRow(".tiff", false, 2)]
    [DataRow(".tiff", true, 1)]
    [DataRow(".tiff", true, 2)]
    public async Task Enhancement_PreservesOriginalAlphaAndReleasesIntermediateImages(string extension, bool sixteenBit, int scale) {
        string input = Path.Combine(_root, "transparent" + extension), output = Path.Combine(_root, "enhanced" + extension);
        using var source = new Mat(24, 32, sixteenBit ? MatType.CV_16UC4 : MatType.CV_8UC4);
        for (int y = 0; y < source.Height; y++) for (int x = 0; x < source.Width; x++) {
            if (sixteenBit) source.Set(y, x, new Vec4w(10000, 30000, 50000, (ushort)(x * 1500 + y * 500)));
            else source.Set(y, x, new Vec4b(40, 120, 200, (byte)(x * 6 + y * 2)));
        }
        source.ImWrite(input);
        byte[] originalBytes = File.ReadAllBytes(input);
        using var model = new FrameModel();
        await new MediaEnhancementService(new ModelProvider<ISuperResolutionModel>(model)).RunAsync(
            new(input, output, (uint)(32 * scale), (uint)(24 * scale)));

        using var actual = Cv2.ImRead(output, ImreadModes.Unchanged);
        Assert.AreEqual(source.Type(), actual.Type());
        using var expectedAlpha = new Mat(); using var actualAlpha = new Mat();
        Cv2.ExtractChannel(source, expectedAlpha, 3);
        if (scale != 1) Cv2.Resize(expectedAlpha, expectedAlpha, actual.Size(), 0, 0, InterpolationFlags.Linear);
        Cv2.ExtractChannel(actual, actualAlpha, 3);
        Assert.AreEqual(0d, Cv2.Norm(expectedAlpha, actualAlpha, NormTypes.INF));
        CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(input));
        Assert.IsTrue(model.InputTypes.All(type => type == MatType.CV_8UC3));
        Assert.IsTrue(model.Calls.All(call => call.Input.IsDisposed && call.Output.IsDisposed));
    }

    [TestMethod]
    [DataRow(6, false)]
    [DataRow(6, true)]
    [DataRow(8, false)]
    [DataRow(8, true)]
    public async Task OrientedPhoto_TargetSizingAndEnhancementUseTheSameUprightDimensions(int orientation, bool enhance) {
        string input = Path.Combine(_root, "rotated.jpg"), output = Path.Combine(_root, enhance ? "enhanced.png" : "copy.jpg");
        using (var source = new Mat(24, 32, MatType.CV_8UC3)) {
            for (int y = 0; y < source.Height; y++) for (int x = 0; x < source.Width; x++)
                source.Set(y, x, new Vec3b((byte)(x * 7), (byte)(y * 9), 120));
            source.ImWrite(input);
        }
        byte[] jpeg = File.ReadAllBytes(input);
        byte[] exif = [0xff, 0xe1, 0, 0x22, 0x45, 0x78, 0x69, 0x66, 0, 0,
            0x49, 0x49, 0x2a, 0, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0, 0, 0, 0, 0];
        File.WriteAllBytes(input, [.. jpeg.Take(2), .. exif, .. jpeg.Skip(2)]);
        var size = await FileUtil.GetImageResolutionAsync(input);
        Assert.AreEqual((24u, 32u), size);
        using var model = new FrameModel();
        var provider = new ModelProvider<ISuperResolutionModel>(model);
        uint scale = enhance ? 2u : 1u;
        await new MediaEnhancementService(provider).RunAsync(new(input, output, size.Width * scale, size.Height * scale) {
            UseSuperResolution = enhance
        });

        using var actual = Cv2.ImRead(output);
        Assert.AreEqual(new Size(24 * scale, 32 * scale), actual.Size());
        if (!enhance) {
            Assert.AreEqual(0, provider.Acquisitions);
            CollectionAssert.AreEqual(File.ReadAllBytes(input), File.ReadAllBytes(output));
        }
        else {
            using var expected = Cv2.ImRead(input);
            Cv2.Resize(expected, expected, actual.Size());
            Assert.AreEqual(0d, Cv2.Norm(expected, actual, NormTypes.INF));
        }
    }

    private string Source() {
        string path = Path.Combine(_root, "source.png");
        using var image = new Mat(24, 32, MatType.CV_8UC3, new Scalar(60, 100, 140));
        image.ImWrite(path); return path;
    }

    private sealed class ProgressRecorder : IProgress<MediaEnhancementProgress> {
        public List<double> Values { get; } = [];
        public List<InferenceState> States { get; } = [];
        public void Report(MediaEnhancementProgress value) {
            if (value.Percentage is { } percentage) Values.Add(percentage);
            if (value.Inference is { } state) States.Add(state);
        }
    }

    private sealed class FrameModel() : InferenceModel(new(true)), ISuperResolutionModel {
        public List<(Mat Input, Mat Output, Size Size)> Calls { get; } = [];
        public List<MatType> InputTypes { get; } = [];
        public int LoadCount { get; private set; }
        public bool IsDisposed { get; private set; }
        public bool FailLoading { get; init; }
        public CancellationTokenSource? CancelAfterLoad { get; init; }
        public CancellationTokenSource? CancelAfterFirst { get; init; }
        public bool FailOnSecond { get; init; }
        public void ChangeState(InferenceState state) => ReportInferenceState(state);
        public void LoadModel(string? path = null) {
            LoadCount++;
            if (FailLoading) throw new IOException("Controlled model loading failure.");
            ChangeState(new(true, InferenceDevice.Cpu, InferenceSelectionReason.CpuPreferred));
            CancelAfterLoad?.Cancel();
        }
        public Mat Run(Mat input, uint width, uint height, CancellationToken ct = default) {
            ct.ThrowIfCancellationRequested(); var output = new Mat();
            Calls.Add((input, output, new Size(width, height)));
            InputTypes.Add(input.Type());
            try {
                if (Calls.Count == 2 && FailOnSecond) throw new IOException("Controlled second-stage failure.");
                Cv2.Resize(input, output, new Size(width, height));
                if (Calls.Count == 1) CancelAfterFirst?.Cancel();
                return output;
            }
            catch { output.Dispose(); throw; }
        }
        public void Dispose() => IsDisposed = true;
    }
}
