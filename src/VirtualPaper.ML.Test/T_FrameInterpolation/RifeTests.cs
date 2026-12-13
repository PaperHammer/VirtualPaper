using OpenCvSharp;
using VirtualPaper.ML.FrameInterpolation;
using VirtualPaper.ML.Inference;

namespace VirtualPaper.ML.Test.T_FrameInterpolation;

[TestClass]
public class RifeTests {
    [TestMethod]
    public void DisposedModel_CannotBeReloadedOrUsedEvenForEndpoints() {
        var model = new Rife(); model.Dispose(); model.Dispose();
        using var frame = new Mat(32, 32, MatType.CV_8UC3);
        Assert.Throws<ObjectDisposedException>(() => model.Interpolate(frame, frame, 0));
        Assert.Throws<ObjectDisposedException>(() => model.LoadModel("missing.onnx"));
    }

    [TestMethod]
    public void Endpoints_ReturnIndependentFramesWithoutLoadingAModel() {
        using var model = new Rife();
        using var before = new Mat(17, 23, MatType.CV_8UC3, new Scalar(20, 80, 160));
        using var after = new Mat(17, 23, MatType.CV_8UC3, new Scalar(160, 80, 20));
        using var first = model.Interpolate(before, after, 0);
        using var last = model.Interpolate(before, after, 1);
        Assert.AreEqual(0d, Cv2.Norm(before, first, NormTypes.INF));
        Assert.AreEqual(0d, Cv2.Norm(after, last, NormTypes.INF));
        before.SetTo(Scalar.Black);
        Assert.AreEqual(new Vec3b(20, 80, 160), first.At<Vec3b>(0, 0));
    }

    [TestMethod]
    [DataRow(-0.1f)]
    [DataRow(1.1f)]
    [DataRow(float.NaN)]
    public void InvalidTime_IsRejectedWithoutLoading(float time) {
        using var model = new Rife(); using var image = new Mat(32, 32, MatType.CV_8UC3);
        Assert.Throws<ArgumentOutOfRangeException>(() => model.Interpolate(image, image, time));
    }

    [TestMethod]
    public void Cancellation_IsObservedBeforeReadingFramesOrLoadingTheModel() {
        using var model = new Rife(); using var image = new Mat();
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => model.Interpolate(image, image, 0.5f, cancel.Token));
    }

    [TestMethod]
    public void IncompatibleFrames_AreRejectedBeforeNativeInference() {
        using var model = new Rife(); using var first = new Mat(32, 32, MatType.CV_8UC3);
        using var other = new Mat(31, 32, MatType.CV_8UC3);
        Assert.Throws<ArgumentException>(() => model.Interpolate(first, other, 0.5f));
    }

    [TestMethod]
    [TestCategory("Integration")]
    [DoNotParallelize]
    [DataRow(false)]
    [DataRow(true)]
    public void BundledModel_GeneratesMotionBetweenFrames_AndPreservesOddDimensions(bool gpu) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var model = new Rife(new(gpu));
        string path = Path.Combine(AppContext.BaseDirectory, "Plugins", "ML", "FrameInterpolation", "ai_models", "rife_v4.25.onnx");
        Assert.IsTrue(File.Exists(path), "The bundled, checksum-verified model is required.");
        model.LoadModel(path);
        using var before = new Mat(45, 67, MatType.CV_8UC3, Scalar.Black);
        using var after = before.Clone();
        using (var patch = new Mat(before, new Rect(8, 12, 16, 20))) patch.SetTo(Scalar.White);
        using (var patch = new Mat(after, new Rect(24, 12, 16, 20))) patch.SetTo(Scalar.White);
        byte[] original = before.ToBytes(".png");
        using var middle = model.Interpolate(before, after, 0.5f, timeout.Token);
        Assert.AreEqual(before.Size(), middle.Size());
        double position = Center(middle);
        Assert.IsGreaterThan(18d, position); Assert.IsLessThan(29d, position);
        Assert.IsGreaterThan(5d, Cv2.Norm(before, middle, NormTypes.INF));
        Assert.IsGreaterThan(5d, Cv2.Norm(after, middle, NormTypes.INF));
        CollectionAssert.AreEqual(original, before.ToBytes(".png"));
        if (!gpu) Assert.AreEqual(InferenceDevice.Cpu, model.InferenceState.Device);
        Console.WriteLine($"RIFE backend={model.InferenceState.Device}; center={position:0.###}");

        static double Center(Mat frame) {
            using var gray = new Mat(); Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
            var moments = Cv2.Moments(gray);
            return moments.M10 / moments.M00;
        }
    }
}
