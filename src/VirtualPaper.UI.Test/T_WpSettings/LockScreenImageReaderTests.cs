using VirtualPaper.WpSettingsPanel.Utils;

namespace VirtualPaper.UI.Test.T_WpSettings;

[TestClass]
public class LockScreenImageReaderTests {
    [TestInitialize]
    public void Initialize() {
        _root = Path.Combine(Path.GetTempPath(), "VirtualPaper-LockScreen-Source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    [DataRow(null)]
    [DataRow("relative.png")]
    [DataRow("https://example.invalid/lock.png")]
    [DataRow("ms-resource:///image")]
    public async Task UnidentifiedSource_IsUnavailable_AndNeverReturnsTheDefaultImage(string? source) {
        Uri? uri = source == null ? null : new Uri(source, UriKind.RelativeOrAbsolute);
        await Assert.ThrowsAsync<InvalidDataException>(() => LockScreenImageReader.OpenFileAsync(uri));
    }

    [TestMethod]
    public async Task ExplicitOriginalFile_ReturnsItsCompleteBytes_AndReleasesTheHandle() {
        string file = Path.Combine(_root, "original.png");
        byte[] expected = Enumerable.Range(0, 200000).Select(i => (byte)i).ToArray();
        await File.WriteAllBytesAsync(file, expected);
        using (var source = await LockScreenImageReader.OpenFileAsync(new Uri(file))) {
            using var copy = new MemoryStream();
            await source.CopyToAsync(copy);
            CollectionAssert.AreEqual(expected, copy.ToArray());
        }
        using var exclusive = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.AreEqual(expected.Length, exclusive.Length);
    }

    [TestMethod]
    public async Task MissingOriginalFile_DoesNotFallBackToTheDefaultImage() {
        await Assert.ThrowsAsync<FileNotFoundException>(() => LockScreenImageReader.OpenFileAsync(new Uri(Path.Combine(_root, "missing.png"))));
    }

    [TestMethod]
    public async Task AnExplicitlySelectedDefaultFileName_IsNotBlacklisted() {
        string file = Path.Combine(_root, "img100.jpg");
        await File.WriteAllBytesAsync(file, [4, 5, 6]);
        using var source = await LockScreenImageReader.OpenFileAsync(new Uri(file));
        Assert.AreEqual(4, source.ReadByte());
        Assert.AreEqual(5, source.ReadByte());
        Assert.AreEqual(6, source.ReadByte());
        Assert.AreEqual(-1, source.ReadByte());
    }

    [TestMethod]
    public async Task CancellationBeforeReading_DoesNotOpenTheFile() {
        string file = Path.Combine(_root, "locked.png");
        await File.WriteAllBytesAsync(file, [1]);
        using var exclusive = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => LockScreenImageReader.OpenFileAsync(new Uri(file), cancellation.Token));
    }

    private string _root = null!;
}
