using OpenCvSharp;
using VirtualPaper.ML.SuperResolution.Video;
using VirtualPaper.ML.SuperResolution.Video.Encoders;

namespace VirtualPaper.ML.Test.T_SuperResolution;

[TestClass]
[DoNotParallelize]
[TestCategory("Integration")]
public class FfmpegVideoEncoderTests {
    // 通用编码/取消用例必须实际读取帧，不依赖测试机有 NVIDIA GPU
    private readonly FfmpegVideoEncoder _encoder = new(FfmpegEncoderBackend.Software);
    [TestMethod]
    [DataRow(VideoCodec.H264)]
    [DataRow(VideoCodec.Hevc)]
    public async Task SoftwareEncoding_WorksWithHardwareDisabledAndPreservesOrientation(VideoCodec codec) {
        var encoder = new FfmpegVideoEncoder(FfmpegEncoderBackend.Software);
        var options = new VideoEncodingOptions(320, 240, 29.97, codec, AllowHardwareAcceleration: false);
        string output = Path.Combine(Path.GetTempPath(), "vp-cpu-colors-" + Guid.NewGuid().ToString("N") + ".mp4");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try {
            Assert.IsTrue(await encoder.CanEncodeAsync(options, timeout.Token));
            using var source = new Mat(240, 320, MatType.CV_8UC3, new Scalar(200, 20, 20));
            using (var lower = new Mat(source, new Rect(0, 120, 320, 120))) lower.SetTo(new Scalar(20, 200, 20));
            Assert.IsTrue(await encoder.TryEncodeAsync(output, options, [source, source], timeout.Token));
            using var capture = new VideoCapture(output); using var frame = new Mat();
            Assert.IsTrue(capture.Read(frame));
            var top = frame.At<Vec3b>(60, 160); var bottom = frame.At<Vec3b>(180, 160);
            Assert.IsGreaterThan(180, (int)top.Item0); Assert.IsLessThan(40, (int)top.Item2);
            Assert.IsGreaterThan(180, (int)bottom.Item1); Assert.IsLessThan(40, (int)bottom.Item0);
            Assert.AreEqual(29.97, capture.Fps, 0.01); Assert.AreEqual(2, capture.FrameCount);
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [TestMethod]
    [DataRow(3840u, 2160u, VideoCodec.H264)]
    [DataRow(7680u, 4320u, VideoCodec.Hevc)]
    public async Task SoftwareEncoding_AcceptsActual4kAnd8kAt60Fps(uint width, uint height, VideoCodec codec) {
        var encoder = new FfmpegVideoEncoder(FfmpegEncoderBackend.Software);
        var options = new VideoEncodingOptions(width, height, 60, codec, AllowHardwareAcceleration: false);
        string output = Path.Combine(Path.GetTempPath(), "vp-cpu-large-" + Guid.NewGuid().ToString("N") + ".mp4");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try {
            Assert.IsTrue(await encoder.CanEncodeAsync(options, timeout.Token));
            using var frame = new Mat((int)height, (int)width, MatType.CV_8UC3, new Scalar(30, 80, 150));
            Assert.IsTrue(await encoder.TryEncodeAsync(output, options, [frame, frame], timeout.Token));
            using var capture = new VideoCapture(output); using var decoded = new Mat();
            Assert.IsTrue(capture.Read(decoded));
            Assert.AreEqual(new Size(width, height), decoded.Size());
            Assert.AreEqual(60d, capture.Fps, 0.01); Assert.AreEqual(2, capture.FrameCount);
        }
        finally { if (File.Exists(output)) File.Delete(output); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SoftwareEncoding_CancellationAndSourceFailureReleaseOutput(bool cancel) {
        string output = Path.Combine(Path.GetTempPath(), "vp-cpu-stop-" + Guid.NewGuid().ToString("N") + ".mp4");
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        bool disposed = false;
        try {
            var operation = new FfmpegVideoEncoder(FfmpegEncoderBackend.Software).TryEncodeAsync(output,
                new(320, 240, 30, VideoCodec.Hevc, AllowHardwareAcceleration: false), Frames(), lifetime.Token);
            if (cancel) await Assert.ThrowsAsync<OperationCanceledException>(() => operation);
            else {
                var error = await Assert.ThrowsAsync<IOException>(() => operation);
                Assert.AreEqual("controlled CPU source failure", error.Message);
            }
            Assert.IsTrue(disposed);
            if (File.Exists(output)) { using var check = File.Open(output, FileMode.Open, FileAccess.Read, FileShare.None); }
        }
        finally { if (File.Exists(output)) File.Delete(output); }
        IEnumerable<Mat> Frames() {
            try {
                using var frame = new Mat(240, 320, MatType.CV_8UC3, Scalar.Black);
                yield return frame;
                if (!cancel) throw new IOException("controlled CPU source failure");
                lifetime.Cancel();
                yield return frame;
            }
            finally { disposed = true; }
        }
    }

    [TestMethod]
    public async Task HevcEncoder_PreservesOrientationAndColorChannels() {
        string output = Path.Combine(Path.GetTempPath(), "vp-hevc-colors-" + Guid.NewGuid().ToString("N") + ".mp4");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try {
            using var source = new Mat(240, 320, MatType.CV_8UC3, new Scalar(200, 20, 20));
            using (var lower = new Mat(source, new Rect(0, 120, 320, 120))) lower.SetTo(new Scalar(20, 200, 20));
            Assert.IsTrue(await _encoder.TryEncodeAsync(output, new(320, 240, 24, VideoCodec.Hevc), [source], timeout.Token));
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
            var operation = _encoder.TryEncodeAsync(output, new(320, 240, 30, VideoCodec.Hevc), Frames(), cancellation.Token);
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
