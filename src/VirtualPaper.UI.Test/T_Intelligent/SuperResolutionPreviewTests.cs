using VirtualPaper.IntelligentPanel.Models;
using VirtualPaper.UIComponent.Converters;

namespace VirtualPaper.UI.Test.T_Intelligent;

[TestClass]
public class SuperResolutionPreviewTests {
    [TestMethod]
    [DataRow("result.png", true)]
    [DataRow("result.MP4", true)]
    [DataRow("result.mkv", false)]
    [DataRow("result.mov", false)]
    [DataRow("result.wmv", false)]
    public void OriginalContainerOutput_DoesNotOfferUnsupportedLibraryImport(string path, bool expected) =>
        Assert.AreEqual(expected, VirtualPaper.IntelligentPanel.ViewModels.SuperResolutionViewModel.CanImportResult(path));
    private string _root = null!;
    [TestInitialize]
    public void Setup() => _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-media-preview-" + Guid.NewGuid().ToString("N"))).FullName;
    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    [DataRow(".png")]
    [DataRow(".mp4")]
    public void ReplacingResult_KeepsOriginalMediaAndUpdatesOutput(string extension) {
        var data = CreateData(extension);
        string source = data.SourceFilePath;
        data.SetResult(Write("old" + extension));
        string output = Write("new" + extension);
        data.SetResult(output);
        Assert.AreEqual(source, data.SourceFilePath);
        Assert.AreEqual(output, data.ResultFilePath);
        Assert.AreEqual(extension, data.ResultFileExt);
        Assert.IsNotNull(data.ResultFileSize);
    }

    [TestMethod]
    [DataRow(".MP4")]
    [DataRow(".webm")]
    public void BitmapConverter_DoesNotDecodeVideoWithoutAnIndependentPreview(string extension) {
        var converter = new StringToImageSourceConverter();
        Assert.IsNull(converter.Convert(Path.Combine(_root, "source" + extension), typeof(object), null!, "en-US"));
    }

    private SuperResolutionData CreateData(string extension) => new(Write("source" + extension), "source", extension,
        320, 240, EnhanceMode.SuperResolution, 2, 640, 480, false);

    private string Write(string name) {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, "fixture"); return path;
    }
}
