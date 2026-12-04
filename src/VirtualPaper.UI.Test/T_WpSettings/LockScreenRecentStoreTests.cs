using System.Text.Json;
using VirtualPaper.WpSettingsPanel.Utils;

namespace VirtualPaper.UI.Test.T_WpSettings;

[TestClass]
public class LockScreenRecentStoreTests {
    [TestInitialize]
    public void Initialize() {
        _root = Path.Combine(Path.GetTempPath(), "VirtualPaper-LockScreen-History-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _cache = Path.Combine(_root, "cache");
        _store = new LockScreenRecentStore(_cache);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    public async Task Remember_PersistsAnIndependentCopy_WithRelativeMetadata() {
        string original = CreateImage("landscape.png", 7);
        await _store.RememberAsync(original);
        File.Delete(original);
        var images = await new LockScreenRecentStore(_cache).ReadAsync();
        Assert.HasCount(1, images);
        Assert.AreEqual("landscape.png", images[0].Name);
        CollectionAssert.AreEqual(new byte[] { 7 }, File.ReadAllBytes(images[0].Path));
        string json = File.ReadAllText(Path.Combine(_cache, "recent.json"));
        Assert.IsFalse(json.Contains(_root, StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(json.Contains("\"Path\"", StringComparison.Ordinal));
        Assert.IsFalse(Path.IsPathRooted(images[0].FileName));
    }

    [TestMethod]
    public async Task Remember_KeepsFiveNewest_AndOnlyDeletesOwnedCopies() {
        for (int i = 0; i < 8; i++) await _store.RememberAsync(CreateImage($"{i}.png", (byte)i));
        var images = await _store.ReadAsync();
        CollectionAssert.AreEqual(new[] { "7.png", "6.png", "5.png", "4.png", "3.png" }, images.Select(item => item.Name).ToArray());
        Assert.HasCount(5, Directory.GetFiles(_cache, "*.png"));
        Assert.HasCount(8, Directory.GetFiles(_root, "*.png"));
    }

    [TestMethod]
    public async Task ReapplyCachedImage_MovesItToFront_WithoutDuplicatesOrCopies() {
        await _store.RememberAsync(CreateImage("first.png", 1));
        await _store.RememberAsync(CreateImage("second.png", 2));
        var before = await _store.ReadAsync();
        await _store.RememberAsync(before[1].Path);
        await _store.RememberAsync(before[1].Path);
        var after = await _store.ReadAsync();
        Assert.HasCount(2, after);
        Assert.AreEqual(before[1], after[0]);
        Assert.AreEqual(before[0], after[1]);
        Assert.HasCount(2, Directory.GetFiles(_cache, "*.png"));
    }

    [TestMethod]
    public async Task ReapplyAtCapacity_ReordersWithoutEvictionOrAnotherCopy() {
        for (int i = 0; i < 5; i++) await _store.RememberAsync(CreateImage($"{i}.png", (byte)i));
        var before = await _store.ReadAsync();
        await _store.RememberAsync(before[^1].Path);
        var after = await new LockScreenRecentStore(_cache).ReadAsync();
        CollectionAssert.AreEqual(before.Take(4).Prepend(before[^1]).ToArray(), after.ToArray());
        Assert.HasCount(5, Directory.GetFiles(_cache, "*.png"));
        Assert.HasCount(5, Directory.GetFiles(_root, "*.png"));
    }

    [TestMethod]
    public async Task ReapplyChangedSource_ReplacesItsCopy_WithoutAnotherHistoryEntry() {
        string original = CreateImage("image.png", 1);
        await _store.RememberAsync(original);
        var old = (await _store.ReadAsync())[0];
        File.WriteAllBytes(original, [2, 3]);
        await _store.RememberAsync(original);
        var updated = await _store.ReadAsync();
        Assert.HasCount(1, updated);
        Assert.AreEqual(old.SourceKey, updated[0].SourceKey);
        Assert.AreNotEqual(old.FileName, updated[0].FileName);
        CollectionAssert.AreEqual(new byte[] { 2, 3 }, File.ReadAllBytes(updated[0].Path));
        Assert.IsFalse(File.Exists(old.Path));
        Assert.IsTrue(File.Exists(original));
    }

    [TestMethod]
    public async Task CopyFailure_LeavesTheCommittedHistoryAndOriginalUntouched() {
        string original = CreateImage("good.png", 1);
        await _store.RememberAsync(original);
        var before = (await _store.ReadAsync()).ToArray();
        byte[] index = File.ReadAllBytes(Path.Combine(_cache, "recent.json"));
        await Assert.ThrowsAsync<FileNotFoundException>(() => _store.RememberAsync(Path.Combine(_root, "missing.png")));
        CollectionAssert.AreEqual(index, File.ReadAllBytes(Path.Combine(_cache, "recent.json")));
        CollectionAssert.AreEqual(before, (await _store.ReadAsync()).ToArray());
        Assert.HasCount(1, Directory.GetFiles(_cache, "*.png"));
        Assert.IsTrue(File.Exists(original));
    }

    [TestMethod]
    public async Task IndexWriteFailure_RemovesUncommittedCopy_AndPreservesPreviousHistory() {
        await _store.RememberAsync(CreateImage("good.png", 1));
        byte[] before = File.ReadAllBytes(Path.Combine(_cache, "recent.json"));
        using (var locked = File.Open(Path.Combine(_cache, "recent.json"), FileMode.Open, FileAccess.Read, FileShare.Read)) {
            await Assert.ThrowsAsync<VirtualPaper.Common.Errors.FileAccessException>(() => _store.RememberAsync(CreateImage("next.png", 2)));
        }
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Path.Combine(_cache, "recent.json")));
        Assert.HasCount(1, await _store.ReadAsync());
        Assert.HasCount(1, Directory.GetFiles(_cache, "*.png"));
    }

    [TestMethod]
    public async Task Read_IgnoresMissingOrUnownedPaths_AndNeverDeletesExternalFiles() {
        string original = CreateImage("outside.png", 9);
        await _store.RememberAsync(original);
        var owned = (await _store.ReadAsync())[0];
        var entries = new object?[] {
            null,
            new { FileName = "../outside.png", Name = "bad", SourceKey = "traversal" },
            new { FileName = original, Name = "bad", SourceKey = "absolute" },
            new { FileName = Guid.NewGuid().ToString("N") + ".png", Name = "missing", SourceKey = "missing" },
            new { owned.FileName, owned.Name, owned.SourceKey }
        };
        File.WriteAllText(Path.Combine(_cache, "recent.json"), JsonSerializer.Serialize(entries));
        var loaded = await _store.ReadAsync();
        Assert.HasCount(1, loaded);
        Assert.AreEqual(owned, loaded[0]);
        await _store.RememberAsync(CreateImage("next.png", 1));
        CollectionAssert.AreEqual(new byte[] { 9 }, File.ReadAllBytes(original));
    }

    [TestMethod]
    [DataRow("{")]
    [DataRow("null")]
    public async Task InvalidHistory_IsEmpty_AndCanBeRebuilt(string json) {
        Directory.CreateDirectory(_cache);
        File.WriteAllText(Path.Combine(_cache, "recent.json"), json);
        Assert.HasCount(0, await _store.ReadAsync());
        await _store.RememberAsync(CreateImage("valid.png", 1));
        Assert.HasCount(1, await _store.ReadAsync());
    }

    [TestMethod]
    public async Task CancelledRead_DoesNotCreateHistoryFiles() {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => _store.ReadAsync(cancellation.Token));
        Assert.IsFalse(Directory.Exists(_cache));
    }

    [TestMethod]
    public async Task OversizedHistory_DoesNotAllocateOrApplyItsContents() {
        Directory.CreateDirectory(_cache);
        File.WriteAllText(Path.Combine(_cache, "recent.json"), new string(' ', 65537));
        Assert.HasCount(0, await _store.ReadAsync());
    }

    [TestMethod]
    public async Task ConcurrentUpdates_KeepAConsistentBoundedIndex() {
        string[] originals = Enumerable.Range(0, 8).Select(i => CreateImage($"{i}.png", (byte)i)).ToArray();
        await Task.WhenAll(originals.Select(path => Task.Run(() => _store.RememberAsync(path))));
        var images = await _store.ReadAsync();
        Assert.HasCount(5, images);
        Assert.HasCount(5, images.Select(item => item.SourceKey).Distinct());
        Assert.HasCount(5, Directory.GetFiles(_cache, "*.png"));
        foreach (var image in images) {
            CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(_root, image.Name)), File.ReadAllBytes(image.Path));
        }
        Assert.IsTrue(originals.All(File.Exists));
    }

    private string CreateImage(string name, byte value) {
        string path = Path.Combine(_root, name);
        File.WriteAllBytes(path, [value]);
        return path;
    }

    private string _root = null!;
    private string _cache = null!;
    private LockScreenRecentStore _store = null!;
}
