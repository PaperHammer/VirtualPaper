using OpenCvSharp;
using VirtualPaper.ML.StyleTransfer;
using VirtualPaper.ML.SuperResolution;

namespace VirtualPaper.ML.Test.T_StyleTransfer;

[TestClass]
[TestCategory("Integration")]
public class StyleTransferPipelineIntegrationTests {
    [TestMethod]
    public void BundledCpuModel_StrengthChangesPixelsAndFinalizationPreservesAlpha() {
        string model = FindBundledModel("StyleTransfer", "adain_style_transfer.onnx");
        string root = Path.Combine(Path.GetTempPath(), "vp-style-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            string sourcePath = Path.Combine(root, "source.png"), stylePath = Path.Combine(root, "style.png");
            using var source = new Mat(64, 128, MatType.CV_8UC4);
            using var style = new Mat(96, 96, MatType.CV_8UC3);
            for (int y = 0; y < source.Height; y++) for (int x = 0; x < source.Width; x++)
                source.Set(y, x, new Vec4b((byte)(30 + x), (byte)(60 + y), (byte)(90 + x / 2), (byte)(x * 2)));
            for (int y = 0; y < style.Height; y++) for (int x = 0; x < style.Width; x++)
                style.Set(y, x, new Vec3b((byte)(x * 2), (byte)(220 - y), (byte)((x / 12 % 2) * 150 + 30)));
            source.ImWrite(sourcePath); style.ImWrite(stylePath);
            using var engine = new AdaIn(); engine.LoadModel(model);
            string weakPath = Path.Combine(root, "weak.png"), strongPath = Path.Combine(root, "strong.png");
            engine.RunAndSave(sourcePath, stylePath, weakPath, alpha: 0.25f, contentSize: 128, styleSize: 128);
            engine.RunAndSave(sourcePath, stylePath, strongPath, alpha: 1f, contentSize: 128, styleSize: 128);
            using var weak = Cv2.ImRead(weakPath); using var strong = Cv2.ImRead(strongPath);
            Assert.AreEqual(new Size(256, 128), strong.Size(), "The original short-edge scaling must remain unchanged.");
            Assert.IsGreaterThan(0.1, Cv2.Norm(weak, strong, NormTypes.L1) / strong.Total() / 3);
            string final = StyleTransferImageProcessing.SaveResult(sourcePath, strongPath, Path.Combine(root, "result.png"), true);
            using var actual = Cv2.ImRead(final, ImreadModes.Unchanged);
            Assert.AreEqual(source.Size(), actual.Size(), "Finalization must restore the original dimensions after enlarged inference.");
            using var expectedAlpha = new Mat(); using var actualAlpha = new Mat();
            Cv2.ExtractChannel(source, expectedAlpha, 3); Cv2.ExtractChannel(actual, actualAlpha, 3);
            Assert.AreEqual(0d, Cv2.Norm(expectedAlpha, actualAlpha, NormTypes.INF));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public void BundledCpuModels_RestoreOriginalSizeAndAlphaAfterEnhancement() {
        string styleModel = FindBundledModel("StyleTransfer", "adain_style_transfer.onnx");
        string enhancementModel = FindBundledModel("SuperResolution", "realesrgan_x4plus_dynamic.onnx");
        string root = Path.Combine(Path.GetTempPath(), "vp-style-enhancement-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            string sourcePath = Path.Combine(root, "source.png"), styled = Path.Combine(root, "styled.png"), enhanced = Path.Combine(root, "enhanced.png");
            using var source = new Mat(48, 64, MatType.CV_8UC4, new Scalar(90, 120, 150, 75));
            source.ImWrite(sourcePath);
            using var style = new AdaIn(); style.LoadModel(styleModel);
            style.RunAndSave(sourcePath, sourcePath, styled, contentSize: 32, styleSize: 32);
            using var enhancement = new Realesrgan(); enhancement.LoadModel(enhancementModel);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            VirtualPaper.ML.SuperResolution.Image.ImageSuperResolution.RunAndSave(enhancement, styled, enhanced, 64, 48, timeout.Token);
            string output = StyleTransferImageProcessing.SaveResult(sourcePath, enhanced, Path.Combine(root, "result.png"), true, timeout.Token);
            using var actual = Cv2.ImRead(output, ImreadModes.Unchanged);
            Assert.AreEqual(source.Size(), actual.Size());
            Assert.AreEqual(4, actual.Channels());
            using var alpha = new Mat(); Cv2.ExtractChannel(actual, alpha, 3);
            Assert.AreEqual(75d, Cv2.Mean(alpha).Val0);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string FindBundledModel(string feature, string file) {
        string path = Path.Combine(AppContext.BaseDirectory, "Plugins", "ML", feature, "ai_models", file);
        if (!File.Exists(path)) Assert.Inconclusive($"The bundled model is required for the CPU integration check: {file}");
        return path;
    }
}
