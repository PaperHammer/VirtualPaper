using OpenCvSharp;
using VirtualPaper.ML.SuperResolution;
using VirtualPaper.ML.SuperResolution.Image;
using VirtualPaper.ML.SuperResolution.Interfaces;

namespace VirtualPaper.ML.Test.T_SuperResolution;

[TestClass]
public class ImageSuperResolutionTests {
    private string _root = null!;
    [TestInitialize]
    public void Setup() => _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-scale-" + Guid.NewGuid().ToString("N"))).FullName;
    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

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
        ImageSuperResolution.RunAndSave(engine, input, output, 32, 24, 640, 480);
        Assert.HasCount(3, engine.Calls);
        using var actual = Cv2.ImRead(output);
        Assert.AreEqual(new Size(640, 480), actual.Size());
        Assert.HasCount(2, Directory.GetFiles(_root));
    }

    [TestMethod]
    [DataRow(1, 1)]
    [DataRow(2, 1)]
    [DataRow(4, 1)]
    [DataRow(8, 2)]
    public void Scale_UsesModelStagesAndKeepsSourceUnchanged(int scale, int stages) {
        string input = Source(), output = Path.Combine(_root, "result.png");
        byte[] original = File.ReadAllBytes(input);
        using var engine = new FrameModel();
        ImageSuperResolution.RunAndSave(engine, input, output, 32, 24, (uint)(32 * scale), (uint)(24 * scale));
        Assert.HasCount(stages, engine.Calls);
        if (scale == 8) {
            Assert.AreEqual(new Size(64, 48), engine.Calls[0].Size);
            Assert.AreEqual(engine.Calls[0].Output, engine.Calls[1].Input);
            Assert.AreEqual(new Size(256, 192), engine.Calls[1].Size);
            Assert.IsFalse(File.Exists(engine.Calls[0].Output));
        }
        using var actual = Cv2.ImRead(output);
        Assert.AreEqual(new Size(32 * scale, 24 * scale), actual.Size());
        CollectionAssert.AreEqual(original, File.ReadAllBytes(input));
        Assert.HasCount(2, Directory.GetFiles(_root));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void InterruptedHighScale_RemovesIntermediateAndDoesNotStartExtraWork(bool cancel) {
        string input = Source(), output = Path.Combine(_root, "result.png");
        using var lifetime = new CancellationTokenSource();
        using var engine = new FrameModel { CancelAfterFirst = cancel ? lifetime : null, FailOnSecond = !cancel };
        if (cancel) Assert.Throws<OperationCanceledException>(() =>
            ImageSuperResolution.RunAndSave(engine, input, output, 32, 24, 256, 192, lifetime.Token));
        else Assert.Throws<IOException>(() => ImageSuperResolution.RunAndSave(engine, input, output, 32, 24, 256, 192));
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
        ImageSuperResolution.RunAndSave(model, source, output, 32, 24, 256, 192, timeout.Token);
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

    private string Source() {
        string path = Path.Combine(_root, "source.png");
        using var image = new Mat(24, 32, MatType.CV_8UC3, new Scalar(60, 100, 140));
        image.ImWrite(path); return path;
    }

    private sealed class FrameModel : ISuperResolution {
        public string ModelPath => "controlled-stage-model";
        public List<(string Input, string Output, Size Size)> Calls { get; } = [];
        public CancellationTokenSource? CancelAfterFirst { get; init; }
        public bool FailOnSecond { get; init; }
        public void LoadModel(string? path = null) { }
        public string RunAndSave(string input, string output, uint width, uint height, CancellationToken ct = default) {
            ct.ThrowIfCancellationRequested();
            Calls.Add((input, output, new Size(width, height)));
            if (Calls.Count == 2 && FailOnSecond) throw new IOException("Controlled second-stage failure.");
            using var source = Cv2.ImRead(input); using var resized = new Mat();
            Cv2.Resize(source, resized, new Size(width, height)); resized.ImWrite(output);
            if (Calls.Count == 1) CancelAfterFirst?.Cancel();
            return output;
        }
        public void Dispose() { }
    }
}
