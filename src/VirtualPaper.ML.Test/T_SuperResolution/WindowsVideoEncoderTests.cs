using OpenCvSharp;
using VirtualPaper.ML.SuperResolution.Video;

namespace VirtualPaper.ML.Test.T_SuperResolution;

[TestClass]
[DoNotParallelize]
[TestCategory("Integration")]
public class WindowsVideoEncoderTests {
    public TestContext TestContext { get; set; } = null!;
    private string _root = null!;

    [TestInitialize]
    public void Setup() => _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-native-encoder-" + Guid.NewGuid().ToString("N"))).FullName;

    [TestCleanup]
    public void Cleanup() {
        if (TestContext.CurrentTestOutcome == UnitTestOutcome.Failed) {
            string evidence = Directory.CreateDirectory(Path.Combine(TestContext.TestRunResultsDirectory!, "native-encoder-" + Guid.NewGuid().ToString("N"))).FullName;
            foreach (string file in Directory.GetFiles(_root)) File.Copy(file, Path.Combine(evidence, Path.GetFileName(file)));
            TestContext.WriteLine("Native encoder failure evidence: " + evidence);
        }
        Directory.Delete(_root, true);
    }

    [TestMethod]
    public async Task SystemHevc_NegotiationMatchesActualEncoding_WithoutReadingRejectedFrames() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        string output = Path.Combine(_root, "native-hevc.mp4");
        bool supported;
        try { supported = await WindowsVideoEncoder.CanEncodeAsync(output, 320, 240, 30, timeout.Token, hevc: true); }
        catch (System.Runtime.InteropServices.COMException ex) {
            TestContext.WriteLine($"System HEVC negotiation HRESULT: 0x{ex.HResult:X8}");
            throw;
        }
        bool read = false;
        bool written = await WindowsVideoEncoder.TryWriteAsync(output, 320, 240, 30, Frames(), timeout.Token, hevc: true);
        Assert.AreEqual(supported, written); Assert.AreEqual(supported, read);
        if (written) {
            using var capture = new VideoCapture(output); using var frame = new Mat();
            Assert.IsTrue(capture.Read(frame)); Assert.AreEqual(new Size(320, 240), frame.Size());
        }

        IEnumerable<Mat> Frames() {
            using var frame = new Mat(240, 320, MatType.CV_8UC3, Scalar.Black);
            read = true; yield return frame;
        }
    }

    [TestMethod]
    [DataRow(320u, 240u, 30d)]
    [DataRow(320u, 240u, 60d)]
    [DataRow(320u, 240u, 29.97)]
    [DataRow(3840u, 2160u, 60d)]
    public async Task NativeEncoding_PreservesResolutionFrameRateAndFrameCount(uint width, uint height, double fps) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string output = Path.Combine(_root, "video.mp4");
        Assert.IsTrue(await WindowsVideoEncoder.CanEncodeAsync(output, width, height, fps, timeout.Token));
        bool disposed = false;
        await WindowsVideoEncoder.WriteAsync(output, width, height, fps, Frames(), timeout.Token);
        Assert.IsTrue(disposed);
        using var capture = new VideoCapture(output);
        using var decoded = new Mat();
        Assert.IsTrue(capture.IsOpened());
        Assert.AreEqual(fps, capture.Fps, 0.01);
        int count = 0;
        while (capture.Read(decoded) && !decoded.Empty()) {
            Assert.AreEqual(new Size(width, height), decoded.Size()); count++;
        }
        Assert.AreEqual(6, count);
        Assert.AreEqual(6, capture.FrameCount);

        IEnumerable<Mat> Frames() {
            try {
                using var frame = new Mat((int)height, (int)width, MatType.CV_8UC3, new Scalar(30, 70, 150));
                for (int i = 0; i < 6; i++) yield return frame;
            }
            finally { disposed = true; }
        }
    }

    [TestMethod]
    public async Task NativeEncoding_PreservesOrientationAndColorChannels() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        string output = Path.Combine(_root, "colors.mp4");
        using var frame = new Mat(240, 320, MatType.CV_8UC3, new Scalar(200, 20, 20));
        using (var bottom = new Mat(frame, new Rect(0, 120, 320, 120))) bottom.SetTo(new Scalar(20, 200, 20));
        await WindowsVideoEncoder.WriteAsync(output, 320, 240, 30, [frame], timeout.Token);
        using var capture = new VideoCapture(output);
        using var decoded = new Mat();
        Assert.IsTrue(capture.Read(decoded));
        var topPixel = decoded.At<Vec3b>(60, 160);
        var bottomPixel = decoded.At<Vec3b>(180, 160);
        Assert.IsGreaterThan(180, (int)topPixel.Item0); Assert.IsLessThan(40, (int)topPixel.Item2);
        Assert.IsLessThan(40, (int)bottomPixel.Item0); Assert.IsGreaterThan(180, (int)bottomPixel.Item1);
    }

    [TestMethod]
    public async Task FailedFrame_PropagatesOriginalErrorAndReleasesTheOutput() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        string output = Path.Combine(_root, "failed.mp4");
        bool disposed = false;
        var error = await Assert.ThrowsAsync<IOException>(() => WindowsVideoEncoder.WriteAsync(output, 320, 240, 30, Frames(), timeout.Token));
        Assert.AreEqual("Controlled frame failure", error.Message);
        Assert.IsTrue(disposed);
        using var check = File.Open(output, FileMode.Open, FileAccess.Read, FileShare.None);

        IEnumerable<Mat> Frames() {
            try {
                using var frame = new Mat(240, 320, MatType.CV_8UC3, Scalar.Black);
                yield return frame;
                throw new IOException("Controlled frame failure");
            }
            finally { disposed = true; }
        }
    }

    [TestMethod]
    public async Task Cancellation_WaitsForActiveFrameBeforeDisposingItsResources() {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var cancel = new CancellationTokenSource();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        string output = Path.Combine(_root, "cancelled.mp4");
        bool disposed = false;
        var encoding = Task.Run(() => WindowsVideoEncoder.WriteAsync(output, 320, 240, 30, Frames(), cancel.Token));
        try {
            Assert.IsTrue(await Task.Run(() => entered.Wait(TimeSpan.FromSeconds(10), timeout.Token)));
            cancel.Cancel();
            await Task.Delay(100, timeout.Token);
            Assert.IsFalse(encoding.IsCompleted, "Cancellation must not release resources while a frame is still being processed.");
        }
        finally { release.Set(); }
        await Assert.ThrowsAsync<OperationCanceledException>(() => encoding.WaitAsync(timeout.Token));
        Assert.IsTrue(disposed);
        using var check = File.Open(output, FileMode.Open, FileAccess.Read, FileShare.None);

        IEnumerable<Mat> Frames() {
            try {
                using var frame = new Mat(240, 320, MatType.CV_8UC3, Scalar.Black);
                entered.Set();
                release.Wait(timeout.Token);
                yield return frame;
            }
            finally { disposed = true; }
        }
    }
}
