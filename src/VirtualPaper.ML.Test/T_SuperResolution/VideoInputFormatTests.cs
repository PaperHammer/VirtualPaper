using OpenCvSharp;
using VirtualPaper.ML.SuperResolution.Video;

namespace VirtualPaper.ML.Test.T_SuperResolution;

[TestClass]
public class VideoInputFormatTests {
    private readonly VideoEnhancementPipeline _video = new();
    [TestMethod]
    [DataRow(30d, 60d)]
    [DataRow(60d, 30d)]
    [DataRow(23.976, 30d)]
    [DataRow(29.97, 60d)]
    [DataRow(59.94, 30d)]
    [DataRow(59.94, 59.94)]
    public void FrameSampling_PreservesTimelineWithinOneOutputFrame(double sourceFps, double outputFps) {
        long previous = 0;
        for (int count = 0; count <= 121; count++) {
            long output = VideoEnhancementRules.GetOutputFrameCount(count, sourceFps, outputFps);
            Assert.IsGreaterThanOrEqualTo(previous, output);
            double difference = output / outputFps - count / sourceFps;
            Assert.IsGreaterThanOrEqualTo(-1e-8, difference);
            Assert.IsLessThan(1 / outputFps + 1e-8, difference);
            previous = output;
        }
    }

    [TestMethod]
    [DataRow(4096u, 2304u, true)]
    [DataRow(2304u, 4096u, true)]
    [DataRow(3072u, 3072u, true)]
    [DataRow(3840u, 2160u, true)]
    [DataRow(4096u, 2320u, true)]
    [DataRow(4096u, 4096u, true)]
    [DataRow(8192u, 4320u, true)]
    [DataRow(4094u, 2306u, true)]
    [DataRow(uint.MaxValue, 2u, false)]
    [DataRow(8192u, 8192u, false)]
    [DataRow(16384u, 8640u, false)]
    [DataRow(0u, 480u, false)]
    [DataRow(641u, 480u, true)]
    [DataRow(641u, 481u, true)]
    [DataRow(8191u, 4607u, true)]
    [DataRow(8191u, 4609u, false)]
    public void VideoOutputLimit_AcceptsOddTargetsAndChecksPaddedEncodingBlocks(uint width, uint height, bool expected) =>
        Assert.AreEqual(expected, VideoEnhancementRules.IsOutputSizeSupported(width, height));

    [TestMethod]
    [DataRow(641u, 480u, 642u, 480u)]
    [DataRow(640u, 481u, 640u, 482u)]
    [DataRow(641u, 481u, 642u, 482u)]
    [DataRow(640u, 480u, 640u, 480u)]
    [DataRow(1u, 1u, 2u, 2u)]
    [DataRow(8191u, 4607u, 8192u, 4608u)]
    public void EncodedSize_OnlyExtendsOddEdges(uint width, uint height, uint expectedWidth, uint expectedHeight) {
        Assert.IsTrue(VideoEnhancementRules.TryGetOutputSize(width, height, out uint w, out uint h));
        Assert.AreEqual(expectedWidth, w); Assert.AreEqual(expectedHeight, h);
    }

    [TestMethod]
    [DataRow(0u, 480u)]
    [DataRow(641u, 0u)]
    [DataRow(uint.MaxValue, uint.MaxValue)]
    [DataRow(8191u, 4609u)]
    public void InvalidEncodedSize_IsRejectedWithoutOverflowOrPartialDimensions(uint width, uint height) {
        Assert.IsFalse(VideoEnhancementRules.TryGetOutputSize(width, height, out uint w, out uint h));
        Assert.AreEqual(0u, w); Assert.AreEqual(0u, h);
    }

    [TestMethod]
    [DataRow(5, 3)]
    [DataRow(5, 4)]
    [DataRow(6, 3)]
    [DataRow(6, 4)]
    [DataRow(1, 1)]
    public void Padding_ReplicatesEdgesWithoutStretchingOrChangingTheSource(int width, int height) {
        using var source = new Mat(height, width, MatType.CV_8UC3);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++) source.Set(y, x, new Vec3b((byte)(30 + x), (byte)(70 + y), 200));
        using var original = source.Clone(); using var padded = new Mat();
        VideoEnhancementRules.PadFrameToEvenSize(source, padded);
        Assert.AreEqual(new Size(width + (width & 1), height + (height & 1)), padded.Size());
        Assert.AreEqual(0d, Cv2.Norm(source, original));
        for (int y = 0; y < padded.Height; y++) {
            for (int x = 0; x < padded.Width; x++) {
                var expected = original.At<Vec3b>(Math.Min(y, height - 1), Math.Min(x, width - 1));
                Assert.AreEqual(expected, padded.At<Vec3b>(y, x));
            }
        }
    }

    [TestMethod]
    [DataRow(0d)]
    [DataRow(-1d)]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    public async Task InvalidFrameRate_IsRejectedWithoutOpeningAnEncoder(double fps) =>
        Assert.IsFalse(await _video.CanEncodeAsync(320, 240, fps));

    [TestMethod]
    public async Task CancelledEncoderCheck_DoesNotOpenTheEncoder() {
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => _video.CanEncodeAsync(320, 240, 30, token: cancellation.Token));
    }

    [TestMethod]
    [DataRow("clip.MP4")]
    [DataRow("clip.m4v")]
    [DataRow("clip.mov")]
    [DataRow("clip.MKV")]
    [DataRow("clip.avi")]
    [DataRow("clip.wmv")]
    [DataRow("clip.asf")]
    [DataRow("clip.3gp")]
    [DataRow("clip.3g2")]
    public void CommonVideoExtension_IsRecognized(string path) => Assert.IsTrue(VideoEnhancementRules.IsSupportedInput(path));

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("clip")]
    [DataRow("image.png")]
    [DataRow("audio.mp3")]
    [DataRow("clip.webm")]
    [DataRow("clip.mp4.txt")]
    public void NonVideoPath_IsNotRoutedToTheVideoPipeline(string? path) => Assert.IsFalse(VideoEnhancementRules.IsSupportedInput(path));

    [TestMethod]
    public async Task CancelledVideoRead_DoesNotOpenFilesOrCreatePreviews() {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => _video.ReadInfoAsync("missing.mkv", token: cancellation.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => _video.ReadThumbnailAsync("missing.mkv", token: cancellation.Token));
    }

    [TestMethod]
    [DataRow(18, 18, 600, true)]
    [DataRow(18, 20, 667, true)]
    [DataRow(10, 20, 667, false)]
    [DataRow(0, 20, 667, false)]
    public void DecoderCompletion_AcceptsEstimatedCountsButRejectsTruncation(int decoded, int reported, int milliseconds, bool expected) {
        var info = new VideoResolutionInfo(320, 240, 30, reported, TimeSpan.FromMilliseconds(milliseconds), true);
        Assert.AreEqual(expected, VideoEnhancementRules.HasReadExpectedFrames(decoded, info));
    }
}
