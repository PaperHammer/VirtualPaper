using OpenCvSharp;
using VirtualPaper.ML.Inference;
using VirtualPaper.ML.SuperResolution;
using VirtualPaper.ML.SuperResolution.Image;

namespace VirtualPaper.ML.Test.T_SuperResolution;

[TestClass]
public class SuperResolutionTilingTests {
    private const string IdentityGraph = "CAgSElZpcnR1YWxQYXBlciB0ZXN0czp9ChkKBWlucHV0EgZvdXRwdXQiCElkZW50aXR5EhlWaXJ0dWFsUGFwZXIuVGlsZUlkZW50aXR5WiEKBWlucHV0EhgKFggBEhIKAggBCgIIAwoDCIAECgMIgARiIgoGb3V0cHV0EhgKFggBEhIKAggBCgIIAwoDCIAECgMIgARCAhAN";

    private const string DynamicFourGraph = "CAgSElZpcnR1YWxQYXBlciB0ZXN0czqYAgqAAQoFaW5wdXQKAAoGc2NhbGVzEgZvdXRwdXQiBlJlc2l6ZSoSCgRtb2RlIgduZWFyZXN0oAEDKi8KHmNvb3JkaW5hdGVfdHJhbnNmb3JtYXRpb25fbW9kZSIKYXN5bW1ldHJpY6ABAyoYCgxuZWFyZXN0X21vZGUiBWZsb29yoAEDEhpWaXJ0dWFsUGFwZXIuQWRhcHRpdmVUaWxlcyoeCAQQAUIGc2NhbGVzShAAAIA/AACAPwAAgEAAAIBAWioKBWlucHV0EiEKHwgBEhsKAggBCgIIAwoIEgZoZWlnaHQKBxIFd2lkdGhiKwoGb3V0cHV0EiEKHwgBEhsKAggBCgIIAwoIEgZoZWlnaHQKBxIFd2lkdGhCAhAN";
    private const string FixedFourGraph = "CAgSElZpcnR1YWxQYXBlciB0ZXN0czqPAgqAAQoFaW5wdXQKAAoGc2NhbGVzEgZvdXRwdXQiBlJlc2l6ZSoSCgRtb2RlIgduZWFyZXN0oAEDKi8KHmNvb3JkaW5hdGVfdHJhbnNmb3JtYXRpb25fbW9kZSIKYXN5bW1ldHJpY6ABAyoYCgxuZWFyZXN0X21vZGUiBWZsb29yoAEDEhpWaXJ0dWFsUGFwZXIuQWRhcHRpdmVUaWxlcyoeCAQQAUIGc2NhbGVzShAAAIA/AACAPwAAgEAAAIBAWiEKBWlucHV0EhgKFggBEhIKAggBCgIIAwoDCIAECgMIgARiKwoGb3V0cHV0EiEKHwgBEhsKAggBCgIIAwoIEgZoZWlnaHQKBxIFd2lkdGhCAhAN";

    private const string FixedContextGraph = "CAgSElZpcnR1YWxQYXBlciB0ZXN0czrpAwpUCgVpbnB1dAoHd2VpZ2h0cxIHc2hpZnRlZCIEQ29udioRCgRwYWRzQEBAQEBAQECgAQcqEgoJZGlsYXRpb25zQEBAQKABByoMCgVncm91cBgDoAECCoIBCgdzaGlmdGVkCgAKBnNjYWxlcxIGb3V0cHV0IgZSZXNpemUqEgoEbW9kZSIHbmVhcmVzdKABAyovCh5jb29yZGluYXRlX3RyYW5zZm9ybWF0aW9uX21vZGUiCmFzeW1tZXRyaWOgAQMqGAoMbmVhcmVzdF9tb2RlIgVmbG9vcqABAxIYVmlydHVhbFBhcGVyLkVkZ2VDb250ZXh0KoEBCAMIAQgDCAMQAUIHd2VpZ2h0c0psAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIA/AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIA/AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIA/Kh4IBBABQgZzY2FsZXNKEAAAgD8AAIA/AACAQAAAgEBaIQoFaW5wdXQSGAoWCAESEgoCCAEKAggDCgMIgAQKAwiABGIrCgZvdXRwdXQSIQofCAESGwoCCAEKAggDCggSBmhlaWdodAoHEgV3aWR0aEICEA0=";
    private const string DynamicContextGraph = "CAgSElZpcnR1YWxQYXBlciB0ZXN0czryAwpUCgVpbnB1dAoHd2VpZ2h0cxIHc2hpZnRlZCIEQ29udioRCgRwYWRzQEBAQEBAQECgAQcqEgoJZGlsYXRpb25zQEBAQKABByoMCgVncm91cBgDoAECCoIBCgdzaGlmdGVkCgAKBnNjYWxlcxIGb3V0cHV0IgZSZXNpemUqEgoEbW9kZSIHbmVhcmVzdKABAyovCh5jb29yZGluYXRlX3RyYW5zZm9ybWF0aW9uX21vZGUiCmFzeW1tZXRyaWOgAQMqGAoMbmVhcmVzdF9tb2RlIgVmbG9vcqABAxIYVmlydHVhbFBhcGVyLkVkZ2VDb250ZXh0KoEBCAMIAQgDCAMQAUIHd2VpZ2h0c0psAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIA/AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIA/AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIA/Kh4IBBABQgZzY2FsZXNKEAAAgD8AAIA/AACAQAAAgEBaKgoFaW5wdXQSIQofCAESGwoCCAEKAggDCggSBmhlaWdodAoHEgV3aWR0aGIrCgZvdXRwdXQSIQofCAESGwoCCAEKAggDCggSBmhlaWdodAoHEgV3aWR0aEICEA0=";

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void NonContinuousBgrInput_PreservesChannelsAndRemainsOwnedByTheCaller(int scale) {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-roi-" + Guid.NewGuid().ToString("N"))).FullName;
        try {
            string modelPath = Path.Combine(root, "identity.onnx");
            File.WriteAllBytes(modelPath, Convert.FromBase64String(IdentityGraph));
            using var model = new Realesrgan(new InferenceDevicePolicy(false));
            model.LoadModel(modelPath);
            using var parent = new Mat(64, 640, MatType.CV_8UC3, new Scalar(11, 71, 211));
            using var source = new Mat(parent, new Rect(17, 7, 481, 33));
            Assert.IsFalse(source.IsContinuous());
            using (var result = model.Run(source, (uint)(source.Width * scale), (uint)(source.Height * scale))) {
                Assert.AreEqual(new Size(source.Width * scale, source.Height * scale), result.Size());
                Assert.AreNotEqual(source.Data, result.Data);
                using var expected = new Mat(result.Size(), MatType.CV_8UC3, new Scalar(11, 71, 211));
                Assert.IsLessThanOrEqualTo(1d, Cv2.Norm(expected, result, NormTypes.INF));
            }
            Assert.AreEqual(new Vec3b(11, 71, 211), source.At<Vec3b>(0, 0), "Disposing the result must not release or overwrite the borrowed input.");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    [DataRow(1, 1)]
    [DataRow(479, 33)]
    [DataRow(480, 480)]
    [DataRow(481, 33)]
    [DataRow(496, 35)]
    [DataRow(497, 33)]
    [DataRow(961, 49)]
    [DataRow(33, 481)]
    [DataRow(35, 496)]
    [DataRow(49, 961)]
    [DataRow(481, 496)]
    [DataRow(961, 961)]
    public void OutputRegions_OwnEveryPixelExactlyOnce(int width, int height) {
        var owners = new byte[width * height];
        foreach (var tile in Realesrgan.BuildTiles(width, height)) {
            Assert.IsGreaterThan(0, tile.OutputWidth);
            Assert.IsGreaterThan(0, tile.OutputHeight);
            Assert.IsTrue(tile.OutputX >= 0 && tile.OutputY >= 0
                && tile.OutputX + tile.OutputWidth <= width && tile.OutputY + tile.OutputHeight <= height);
            for (int y = tile.OutputY; y < tile.OutputY + tile.OutputHeight; y++)
                for (int x = tile.OutputX; x < tile.OutputX + tile.OutputWidth; x++) owners[y * width + x]++;
        }
        Assert.AreEqual(0, owners.Count(count => count != 1), "Output regions must have no holes or overlapping writes.");
    }

    [TestMethod]
    [DataRow(481, 33)]
    [DataRow(496, 35)]
    [DataRow(961, 49)]
    [DataRow(33, 481)]
    [DataRow(35, 496)]
    [DataRow(49, 961)]
    [DataRow(481, 496)]
    public void IdentityGraph_TiledOutputPreservesPatternAndIsRepeatable(int width, int height) {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-tile-" + Guid.NewGuid().ToString("N"))).FullName;
        try {
            // Self-authored float[1,3,512,512] Identity graph, IR 8/opset 13; no downloaded model weights.
            string modelPath = Path.Combine(root, "identity.onnx");
            File.WriteAllBytes(modelPath, Convert.FromBase64String(IdentityGraph));
            string input = Path.Combine(root, "pattern.png"), output = Path.Combine(root, "output.png");
            using var pattern = new Mat(height, width, MatType.CV_8UC3);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++) pattern.Set(y, x,
                    new Vec3b((byte)((x * 17 + y * 13) % 256), (byte)((x + y * 7) % 256), (byte)((x * 3 + y) % 256)));
            pattern.SaveImage(input);
            byte[] original = File.ReadAllBytes(input);
            byte[]? previousOutput = null;
            using var model = new Realesrgan(new InferenceDevicePolicy(false));
            model.LoadModel(modelPath);
            for (int run = 0; run < 3; run++) {
                Assert.AreEqual(output, ImageSuperResolution.RunAndSave(model, input, output, (uint)width, (uint)height));
                using var result = Cv2.ImRead(output);
                Assert.AreEqual(pattern.Size(), result.Size());
                using var difference = new Mat();
                Cv2.Absdiff(pattern, result, difference);
                using var channels = difference.Reshape(1);
                Cv2.MinMaxLoc(channels, out _, out double maxDifference);
                Assert.IsLessThanOrEqualTo(1d, maxDifference, "Tiling shifted, dropped or changed source pixels.");
                byte[] current = File.ReadAllBytes(output);
                if (previousOutput != null) CollectionAssert.AreEqual(previousOutput, current);
                previousOutput = current;
            }
            CollectionAssert.AreEqual(original, File.ReadAllBytes(input));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
    [TestMethod]
    public void DynamicEdges_ReducePaddingWithoutIncreasingTheLargestTile() {
        var tiles = Realesrgan.BuildTiles(1280, 720);
        int adaptivePixels = tiles.Sum(tile => Realesrgan.GetTileInputLength(tile.ExClamped - tile.SxClamped)
            * Realesrgan.GetTileInputLength(tile.EyClamped - tile.SyClamped));
        Assert.AreEqual(1198080, adaptivePixels);
        Assert.IsLessThan(tiles.Length * 512 * 512, adaptivePixels);
        foreach (var tile in tiles) {
            int context = tile.ExClamped - tile.SxClamped;
            int adaptive = Realesrgan.GetTileInputLength(context);
            Assert.IsTrue(adaptive >= context && adaptive <= 512 && adaptive % 32 == 0);
            Assert.AreEqual(512, Realesrgan.GetTileInputLength(context, 512), "A fixed model keeps its declared shape.");
        }
    }

    [TestMethod]
    [DataRow(961, 49, 1, 1)]
    [DataRow(961, 49, 17, 3)]
    [DataRow(481, 497, 721, 733)]
    [DataRow(497, 33, 994, 66)]
    public void TargetRegions_OwnEverySampleExactlyOnce(int width, int height, int targetWidth, int targetHeight) {
        var owners = new byte[targetWidth * targetHeight];
        foreach (var tile in Realesrgan.BuildTiles(width, height)) {
            var region = Realesrgan.GetOutputRegion(tile, width, height, targetWidth, targetHeight);
            for (int y = region.Y; y < region.Bottom; y++)
                for (int x = region.X; x < region.Right; x++) owners[y * targetWidth + x]++;
        }
        Assert.IsTrue(owners.All(count => count == 1), "Noninteger scales and tiny targets must not leave holes or overlapping writes.");
    }

    [TestMethod]
    [DataRow(1, 1, 2, 3)]
    [DataRow(481, 33, 481, 33)]
    [DataRow(497, 35, 994, 70)]
    [DataRow(33, 497, 65, 733)]
    [DataRow(481, 49, 1924, 196)]
    [DataRow(961, 33, 1, 1)]
    [DataRow(481, 497, 721, 733)]
    public void TargetSampling_MatchesFullFourTimesResizeAcrossSeams(int width, int height, int targetWidth, int targetHeight) {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-sample-" + Guid.NewGuid().ToString("N"))).FullName;
        try {
            using var parent = new Mat(height + 4, width + 8, MatType.CV_8UC3);
            using var input = new Mat(parent, new Rect(3, 2, width, height));
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++) input.Set(y, x,
                    new Vec3b((byte)((x * 17 + y * 13) % 256), (byte)((x + y * 7) % 256), (byte)((x * 3 + y) % 256)));
            using var original = input.Clone();
            Mat? fixedOutput = null;
            try {
                // Self-authored nearest-neighbor 4× graphs exercise actual native inference, padding and float-to-byte conversion
                foreach (string graph in new[] { FixedFourGraph, DynamicFourGraph }) {
                    string path = Path.Combine(root, "four.onnx");
                    File.WriteAllBytes(path, Convert.FromBase64String(graph));
                    using var model = new Realesrgan(new(false)); model.LoadModel(path);
                    // The old pipeline resized its complete, quantized 4× output; retain that as the reference
                    using var native = model.Run(input, (uint)(width * 4), (uint)(height * 4));
                    using var expected = new Mat();
                    Cv2.Resize(native, expected, new Size(targetWidth, targetHeight), 0, 0, InterpolationFlags.Linear);
                    using var actual = model.Run(input, (uint)targetWidth, (uint)targetHeight);
                    Assert.AreEqual(expected.Size(), actual.Size());
                    Assert.IsLessThanOrEqualTo(1d, Cv2.Norm(expected, actual, NormTypes.INF), "Global sampling must not shift at a tile boundary.");
                    if (fixedOutput == null) fixedOutput = actual.Clone();
                    else Assert.AreEqual(0d, Cv2.Norm(fixedOutput, actual, NormTypes.INF), "Dynamic input padding must retain the same sampled pixels.");
                    using var repeated = model.Run(input, (uint)targetWidth, (uint)targetHeight);
                    Assert.AreEqual(0d, Cv2.Norm(actual, repeated));
                    using var canceled = new CancellationTokenSource(); canceled.Cancel();
                    Assert.Throws<OperationCanceledException>(() => model.Run(input, (uint)targetWidth, (uint)targetHeight, canceled.Token));
                }
                Assert.AreEqual(0d, Cv2.Norm(input, original), "Output disposal must not affect a borrowed, non-contiguous source.");
            }
            finally { fixedOutput?.Dispose(); }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public void DynamicEdges_KeepTheReplicatedContextNeededByTheModel() {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-context-" + Guid.NewGuid().ToString("N"))).FullName;
        try {
            using var input = new Mat(65, 97, MatType.CV_8UC3, new Scalar(40, 100, 200));
            Mat? baseline = null;
            try {
                // A self-authored depthwise convolution reads 64 pixels ahead, exposing missing right/bottom edge replication
                foreach (string graph in new[] { FixedContextGraph, DynamicContextGraph }) {
                    string path = Path.Combine(root, "context.onnx");
                    File.WriteAllBytes(path, Convert.FromBase64String(graph));
                    using var model = new Realesrgan(new(false)); model.LoadModel(path);
                    using var actual = model.Run(input, 194, 130);
                    if (baseline == null) baseline = actual.Clone();
                    else Assert.AreEqual(0d, Cv2.Norm(baseline, actual, NormTypes.INF), "Shrinking an edge tile must retain the model's replicated context.");
                }
            }
            finally { baseline?.Dispose(); }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    [DataRow(1280, 720, 1280, 720, true)]
    [DataRow(1280, 720, 2560, 1440, true)]
    [DataRow(1920, 1080, 2560, 1440, true)]
    [DataRow(1280, 720, 2500, 1406, false)]
    [DataRow(481, 497, 721, 733, false)]
    public void FractionalSampling_UsesNativeStitchingWhenASampleCrossesATileBoundary(int width, int height, int targetWidth, int targetHeight, bool direct) =>
        Assert.AreEqual(direct, Realesrgan.CanSampleTilesDirectly(width, height, targetWidth, targetHeight));

    [TestMethod]
    public void FractionalOutput_PreservesNeighboringTilesDistinctPredictions() {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-seam-" + Guid.NewGuid().ToString("N"))).FullName;
        try {
            string path = Path.Combine(root, "context.onnx");
            File.WriteAllBytes(path, Convert.FromBase64String(FixedContextGraph));
            using var model = new Realesrgan(new(false)); model.LoadModel(path);
            using var input = new Mat(65, 481, MatType.CV_8UC3, new Scalar(40, 100, 200));
            // The sparse convolution produces different predictions on either side of the seam
            // A fractional target sample must mix those two owned pixels, not take both from one tile's context
            using var native = model.Run(input, 1924, 260);
            using var expected = new Mat(); Cv2.Resize(native, expected, new Size(721, 97), 0, 0, InterpolationFlags.Linear);
            using var actual = model.Run(input, 721, 97);
            Assert.AreEqual(0d, Cv2.Norm(expected, actual, NormTypes.INF));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

}
