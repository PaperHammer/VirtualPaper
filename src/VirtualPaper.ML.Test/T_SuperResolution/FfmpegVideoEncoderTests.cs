using OpenCvSharp;
using VirtualPaper.ML.SuperResolution.Video;

namespace VirtualPaper.ML.Test.T_SuperResolution;

[TestClass]
[DoNotParallelize]
[TestCategory("Integration")]
public class FfmpegVideoEncoderTests {
    [TestMethod]
    public async Task HevcEncoder_PreservesOrientationAndColorChannels() {
        string output = Path.Combine(Path.GetTempPath(), "vp-hevc-colors-" + Guid.NewGuid().ToString("N") + ".mp4");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try {
            using var source = new Mat(240, 320, MatType.CV_8UC3, new Scalar(200, 20, 20));
            using (var lower = new Mat(source, new Rect(0, 120, 320, 120))) lower.SetTo(new Scalar(20, 200, 20));
            await FfmpegVideoEncoder.WriteAsync(output, 320, 240, 24, [source], timeout.Token);
            using var capture = new VideoCapture(output); using var frame = new Mat();
            Assert.IsTrue(capture.Read(frame));
            var top = frame.At<Vec3b>(60, 160); var bottom = frame.At<Vec3b>(180, 160);
            Assert.IsGreaterThan(180, (int)top.Item0); Assert.IsLessThan(40, (int)top.Item2);
            Assert.IsLessThan(40, (int)bottom.Item0); Assert.IsGreaterThan(180, (int)bottom.Item1);
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InterruptedFrame_PropagatesFailureAndReleasesTheProcessAndFile(bool cancel) {
        string output = Path.Combine(Path.GetTempPath(), "vp-hevc-stop-" + Guid.NewGuid().ToString("N") + ".mp4");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var cancellation = new CancellationTokenSource();
        try {
            var operation = FfmpegVideoEncoder.WriteAsync(output, 320, 240, 30, Frames(), cancellation.Token);
            if (cancel) await Assert.ThrowsAsync<OperationCanceledException>(() => operation.WaitAsync(timeout.Token));
            else {
                var error = await Assert.ThrowsAsync<IOException>(() => operation.WaitAsync(timeout.Token));
                Assert.AreEqual("Controlled HEVC source failure", error.Message);
            }
            if (File.Exists(output)) { using var check = File.Open(output, FileMode.Open, FileAccess.Read, FileShare.None); }
        }
        finally { if (File.Exists(output)) File.Delete(output); }

        IEnumerable<Mat> Frames() {
            using var frame = new Mat(240, 320, MatType.CV_8UC3, Scalar.Black);
            yield return frame;
            if (!cancel) throw new IOException("Controlled HEVC source failure");
            cancellation.Cancel();
            yield return frame;
        }
    }
}
