using OpenCvSharp;
using VirtualPaper.ML.StyleTransfer;

namespace VirtualPaper.ML.Test.T_StyleTransfer;

[TestClass]
public class StyleTransferImageProcessingTests {
    private string _root = null!;
    [TestInitialize]
    public void Setup() { _root = Path.Combine(Path.GetTempPath(), "vp-style-processing-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(_root); }
    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    [DataRow(".bmp", ".png")]
    [DataRow(".png", ".png")]
    [DataRow(".webp", ".webp")]
    [DataRow(".tif", ".tif")]
    [DataRow(".tiff", ".tiff")]
    public void Result_RestoresExactAlphaAndOriginalSizeAfterRgbEnhancement(string requestedExtension, string expectedExtension) {
        string sourcePath = Path.Combine(_root, "source.png"), styledPath = Path.Combine(_root, "styled.png");
        using var source = new Mat(2, 4, MatType.CV_8UC4, new Scalar(30, 80, 140, 255));
        byte[] alpha = [0, 32, 128, 255];
        for (int x = 0; x < 4; x++) source.Set(0, x, new Vec4b(30, 80, 140, alpha[x]));
        source.ImWrite(sourcePath);
        using var styled = new Mat(1, 2, MatType.CV_8UC3, new Scalar(100, 110, 120));
        styled.ImWrite(styledPath);
        string output = StyleTransferImageProcessing.SaveResult(sourcePath, styledPath, Path.Combine(_root, "out" + requestedExtension), false);
        Assert.AreEqual(expectedExtension, Path.GetExtension(output));
        using var actual = Cv2.ImRead(output, ImreadModes.Unchanged);
        Assert.AreEqual(source.Size(), actual.Size()); Assert.AreEqual(4, actual.Channels());
        for (int x = 0; x < 4; x++) Assert.AreEqual(alpha[x], actual.At<Vec4b>(0, x).Item3);
    }

    [TestMethod]
    [DataRow(".png", ".png")]
    [DataRow(".tif", ".tif")]
    [DataRow(".tiff", ".tiff")]
    [DataRow(".webp", ".png")]
    public void Result_PreservesSixteenBitAlpha(string requestedExtension, string expectedExtension) {
        string sourcePath = Path.Combine(_root, "source16.png"), styledPath = Path.Combine(_root, "styled.png");
        using var source = new Mat(1, 3, MatType.CV_16UC4, new Scalar(10000, 20000, 30000, 65535));
        ushort[] alpha = [0, 12345, 65535];
        for (int x = 0; x < 3; x++) source.Set(0, x, new Vec4w(10000, 20000, 30000, alpha[x]));
        source.ImWrite(sourcePath);
        using var styled = new Mat(1, 3, MatType.CV_8UC3, new Scalar(80, 100, 120)); styled.ImWrite(styledPath);
        string output = StyleTransferImageProcessing.SaveResult(sourcePath, styledPath, Path.Combine(_root, "out" + requestedExtension), false);
        Assert.AreEqual(expectedExtension, Path.GetExtension(output));
        using var actual = Cv2.ImRead(output, ImreadModes.Unchanged);
        Assert.AreEqual(MatType.CV_16UC4, actual.Type());
        for (int x = 0; x < 3; x++) Assert.AreEqual(alpha[x], actual.At<Vec4w>(0, x).Item3);
    }

    [TestMethod]
    [DataRow(".jpg", false)]
    [DataRow(".jpeg", false)]
    [DataRow(".png", true)]
    [DataRow(".webp", false)]
    [DataRow(".bmp", true)]
    [DataRow(".tif", true)]
    [DataRow(".tiff", true)]
    public void Output_UsesRequestedEncodingAndRetainsLosslessPixels(string extension, bool lossless) {
        string sourcePath = Path.Combine(_root, "source.png"), styledPath = Path.Combine(_root, "styled.png");
        using var source = new Mat(12, 16, MatType.CV_8UC3, new Scalar(60, 90, 120)); source.ImWrite(sourcePath);
        using var styled = new Mat(12, 16, MatType.CV_8UC3);
        for (int y = 0; y < styled.Height; y++) for (int x = 0; x < styled.Width; x++)
            styled.Set(y, x, new Vec3b((byte)(x * 11), (byte)(y * 17), (byte)(x * 7 + y * 5)));
        styled.ImWrite(styledPath);
        string requested = Path.Combine(_root, "out" + extension);
        string output = StyleTransferImageProcessing.SaveResult(sourcePath, styledPath, requested, false);
        Assert.AreEqual(requested, output);
        byte[] header = File.ReadAllBytes(output);
        bool correctHeader = extension switch {
            ".jpg" or ".jpeg" => header.AsSpan().StartsWith(new byte[] { 0xff, 0xd8, 0xff }),
            ".png" => header.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }),
            ".bmp" => header.AsSpan().StartsWith("BM"u8),
            ".webp" => header.AsSpan().StartsWith("RIFF"u8) && header.AsSpan(8, 4).SequenceEqual("WEBP"u8),
            ".tif" or ".tiff" => header.AsSpan().StartsWith(new byte[] { 0x49, 0x49, 0x2a, 0 })
                || header.AsSpan().StartsWith(new byte[] { 0x4d, 0x4d, 0, 0x2a }),
            _ => false
        };
        Assert.IsTrue(correctHeader, "The saved bytes must match the requested file format.");
        using var actual = Cv2.ImRead(output, ImreadModes.Unchanged);
        Assert.AreEqual(styled.Size(), actual.Size());
        Assert.AreEqual(3, actual.Channels());
        if (lossless) Assert.AreEqual(0d, Cv2.Norm(styled, actual, NormTypes.INF));
    }

    [TestMethod]
    public void PreserveColor_UsesOriginalChromaAndStyledLightness() {
        string sourcePath = Path.Combine(_root, "source.png"), styledPath = Path.Combine(_root, "styled.png");
        using var source = new Mat(4, 4, MatType.CV_8UC3, new Scalar(110, 130, 145));
        using var styled = new Mat(4, 4, MatType.CV_8UC3, new Scalar(165, 150, 135));
        source.ImWrite(sourcePath); styled.ImWrite(styledPath);
        string output = StyleTransferImageProcessing.SaveResult(sourcePath, styledPath, Path.Combine(_root, "out.png"), true);
        using var actual = Cv2.ImRead(output);
        using var originalLab = new Mat(); using var styledLab = new Mat(); using var actualLab = new Mat();
        Cv2.CvtColor(source, originalLab, ColorConversionCodes.BGR2Lab);
        Cv2.CvtColor(styled, styledLab, ColorConversionCodes.BGR2Lab);
        Cv2.CvtColor(actual, actualLab, ColorConversionCodes.BGR2Lab);
        var a = actualLab.At<Vec3b>(0, 0); var o = originalLab.At<Vec3b>(0, 0); var s = styledLab.At<Vec3b>(0, 0);
        Assert.AreEqual((double)s.Item0, a.Item0, 2);
        Assert.AreEqual((double)o.Item1, a.Item1, 2);
        Assert.AreEqual((double)o.Item2, a.Item2, 2);
        Assert.IsGreaterThan(5, Math.Abs(a.Item1 - s.Item1) + Math.Abs(a.Item2 - s.Item2));
    }

    [TestMethod]
    public void CancelledFinalization_DoesNotTouchExistingOutput() {
        string output = Path.Combine(_root, "out.png"); File.WriteAllText(output, "existing");
        using var cts = new CancellationTokenSource(); cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => StyleTransferImageProcessing.SaveResult("missing", "missing", output, true, cts.Token));
        Assert.AreEqual("existing", File.ReadAllText(output));
    }

    [TestMethod]
    public void InvalidImages_DoNotReplaceExistingOutput() {
        string valid = Path.Combine(_root, "valid.png"), invalid = Path.Combine(_root, "invalid.png"), output = Path.Combine(_root, "out.png");
        using var image = new Mat(4, 4, MatType.CV_8UC3, new Scalar(40, 80, 120)); image.ImWrite(valid);
        File.WriteAllText(invalid, "not an image"); File.WriteAllText(output, "existing");
        Assert.Throws<InvalidDataException>(() => StyleTransferImageProcessing.SaveResult(invalid, valid, output, false));
        Assert.Throws<InvalidDataException>(() => StyleTransferImageProcessing.SaveResult(valid, invalid, output, false));
        Assert.AreEqual("existing", File.ReadAllText(output));
    }

    [TestMethod]
    [DataRow(".png")]
    [DataRow(".webp")]
    public void OpaqueOrGrayscaleSources_KeepDimensionsAndRequestedFormat(string extension) {
        string sourcePath = Path.Combine(_root, "gray" + extension), styledPath = Path.Combine(_root, "styled.png");
        using var source = new Mat(6, 10, MatType.CV_8UC1, new Scalar(80)); source.ImWrite(sourcePath);
        using var styled = new Mat(3, 5, MatType.CV_8UC3, new Scalar(90, 120, 150)); styled.ImWrite(styledPath);
        string requested = Path.Combine(_root, "out" + extension);
        string output = StyleTransferImageProcessing.SaveResult(sourcePath, styledPath, requested, true);
        Assert.AreEqual(requested, output);
        using var actual = Cv2.ImRead(output, ImreadModes.Unchanged);
        Assert.AreEqual(source.Size(), actual.Size());
        Assert.AreEqual(3, actual.Channels());
    }

    [TestMethod]
    public void JpegOrientation_RestoresUprightDimensions() {
        string sourcePath = Path.Combine(_root, "rotated.jpg"), styledPath = Path.Combine(_root, "styled.png");
        using var source = new Mat(4, 6, MatType.CV_8UC3, new Scalar(90, 120, 150)); source.ImWrite(sourcePath);
        byte[] jpeg = File.ReadAllBytes(sourcePath);
        // JPEG APP1 中写入方向 6（顺时针 90 度），模拟手机拍摄的横向存储照片
        byte[] exif = [0xff, 0xe1, 0, 0x22, 0x45, 0x78, 0x69, 0x66, 0, 0,
            0x49, 0x49, 0x2a, 0, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0];
        File.WriteAllBytes(sourcePath, [.. jpeg.Take(2), .. exif, .. jpeg.Skip(2)]);
        using var styled = new Mat(3, 2, MatType.CV_8UC3, new Scalar(110, 130, 150)); styled.ImWrite(styledPath);
        string output = StyleTransferImageProcessing.SaveResult(sourcePath, styledPath, Path.Combine(_root, "out.jpg"), true);
        using var actual = Cv2.ImRead(output);
        Assert.AreEqual(new Size(4, 6), actual.Size());
    }
}
