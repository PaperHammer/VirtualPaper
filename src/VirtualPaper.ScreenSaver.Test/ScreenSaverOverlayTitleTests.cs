using System.Text.Json;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.ScreenSaver.Runtime;

namespace VirtualPaper.ScreenSaver.Test;

[TestClass]
public class ScreenSaverOverlayTitleTests {
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "VirtualPaper.OverlayTitle." + Guid.NewGuid().ToString("N"));
    [TestInitialize] public void Initialize() => Directory.CreateDirectory(_folder);
    [TestCleanup] public void Cleanup() => Directory.Delete(_folder, recursive: true);

    [TestMethod]
    public async Task Title_IsReadOncePerContent_AndReloadedAfterDisablingOrChangingContent() {
        string metadata = Path.Combine(_folder, "basic.json");
        var data = new StartArgsWeb { FilePath = Path.Combine(_folder, "fallback.jpg"), WpBasicDataFilePath = metadata };
        var reader = new ScreenSaverOverlayTitle();
        await File.WriteAllTextAsync(metadata, "{\"Title\":\"  First\\nline  \"}");
        Assert.AreEqual("First line", await reader.GetAsync(data, true, default));
        await File.WriteAllTextAsync(metadata, "{\"Title\":\"Second\"}");
        Assert.AreEqual("First line", await reader.GetAsync(data, true, default));
        Assert.AreEqual("", await reader.GetAsync(data, false, default));
        Assert.AreEqual("Second", await reader.GetAsync(data, true, default));
        await File.WriteAllTextAsync(metadata, "{\"Title\":\"Third\"}");
        Assert.AreEqual("Third", await reader.GetAsync(new() { FilePath = data.FilePath, WpBasicDataFilePath = metadata }, true, default));
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("{")]
    [DataRow("null")]
    [DataRow("{\"Title\":null}")]
    [DataRow("{\"Title\":1}")]
    [DataRow("{\"Title\":\" \"}")]
    [DataRow("{}")]
    public async Task MissingOrUnreadableTitle_UsesFileNameWithoutChangingMetadata(string json) {
        string metadata = Path.Combine(_folder, "basic.json");
        if (json != "missing") await File.WriteAllTextAsync(metadata, json);
        var data = new StartArgsWeb { WpBasicDataFilePath = metadata, FilePath = Path.Combine(_folder, "图片 #1.jpg") };
        Assert.AreEqual("图片 #1.jpg", await new ScreenSaverOverlayTitle().GetAsync(data, true, default));
        if (json != "missing") Assert.AreEqual(json, await File.ReadAllTextAsync(metadata));
        else Assert.IsFalse(File.Exists(metadata));
    }

    [TestMethod]
    public async Task DisabledTitle_DoesNotReadLockedMetadata_AndLargeMetadataUsesFallback() {
        string metadata = Path.Combine(_folder, "basic.json");
        await File.WriteAllTextAsync(metadata, new string(' ', 1024 * 1024 + 1));
        var data = new StartArgsWeb { WpBasicDataFilePath = metadata, FilePath = "fallback.mp4" };
        var reader = new ScreenSaverOverlayTitle();
        using (File.Open(metadata, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.AreEqual("", await reader.GetAsync(data, false, default));
        Assert.AreEqual("fallback.mp4", await reader.GetAsync(data, true, default));
    }

    [TestMethod]
    public async Task CancelledRead_IsNotReplacedWithFallback_AndTitleSwitchIsIndependent() {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => new ScreenSaverOverlayTitle().GetAsync(new(), true, cancellation.Token));
        var options = new ScreenSaverOverlayOptions { ShowTitle = true };
        var text = ScreenSaverOverlayText.Create(options, DateTimeOffset.Now, System.Globalization.CultureInfo.GetCultureInfo("en-US"), "Wallpaper title");
        Assert.IsTrue(options.IsEnabled);
        Assert.AreEqual("Wallpaper title", text.Title);
        Assert.AreEqual("", text.Clock);
        Assert.AreEqual("", text.Date);
        Assert.AreEqual("", ScreenSaverOverlayText.Create(new(), DateTimeOffset.Now, System.Globalization.CultureInfo.InvariantCulture, "Wallpaper title").Title);
    }
}
