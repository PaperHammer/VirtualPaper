using System.Text.Json;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;

namespace VirtualPaper.Core.Test.T_Common;

[TestClass]
public class WallpaperLoopStoreTests {
    [TestInitialize]
    public void Initialize() {
        _root = Path.Combine(Path.GetTempPath(), "VirtualPaper.LoopStore", Guid.NewGuid().ToString("N"));
        _path = Path.Combine(_root, "wallpaper_loops.json");
        _store = new WallpaperLoopStore(_path);
    }
    [TestCleanup] public void Cleanup() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [TestMethod]
    public async Task MissingCatalog_LoadDoesNotCreateSettingsDirectories() {
        Assert.IsEmpty(await _store.LoadAsync());
        Assert.IsFalse(Directory.Exists(_root));
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task DefaultPath_StoresGroupsInIsolatedApplicationData() {
        string previousRoot = Constants.CommonPaths.TestRootDir;
        bool previousMode = Constants.IsTestMode;
        try {
            Constants.IsTestMode = true; Constants.CommonPaths.TestRootDir = _root;
            Assert.AreEqual(_root, Constants.CommonPaths.AppDataDir);
            var group = New("Default location");
            await new WallpaperLoopStore().SaveAsync([group]);
            Assert.IsTrue(File.Exists(_path));
            Assert.AreEqual(group.Id, (await new WallpaperLoopStore().LoadAsync()).Single().Id);
        }
        finally { Constants.CommonPaths.TestRootDir = previousRoot; Constants.IsTestMode = previousMode; }
    }

    [TestMethod]
    public async Task SaveAndRestart_PreserveGroupIdentityOrderAndDisabledMembers() {
        var first = New("  Nature  ") with { WallpaperUids = ["image-uid", "video-uid", "missing-uid"],
            DisabledWallpaperUids = ["VIDEO-UID"] };
        var second = New("Work");
        await _store.SaveAsync([first, second]);
        var loaded = await new WallpaperLoopStore(_path).LoadAsync();
        CollectionAssert.AreEqual(new[] { first.Id, second.Id }, loaded.Select(group => group.Id).ToArray());
        Assert.AreEqual("Nature", loaded[0].Name);
        CollectionAssert.AreEqual(first.WallpaperUids, loaded[0].WallpaperUids);
        CollectionAssert.AreEqual(first.DisabledWallpaperUids, loaded[0].DisabledWallpaperUids);
        string json = await File.ReadAllTextAsync(_path);
        Assert.DoesNotContain("FolderPath", json);
        Assert.DoesNotContain("FilePath", json);
        Assert.DoesNotContain("ThumbnailPath", json);
        foreach (string name in new[] { "IntervalMinutes", "Shuffle", "Arrangement", "MonitorDeviceId" })
            Assert.DoesNotContain(name, json);
    }

    [TestMethod]
    [DataRow("identity")]
    [DataRow("empty-name")]
    [DataRow("long-name")]
    [DataRow("duplicate-id")]
    [DataRow("duplicate-name")]
    [DataRow("empty-uid")]
    [DataRow("duplicate-uid")]
    [DataRow("null-members")]
    [DataRow("null-disabled")]
    [DataRow("unknown-disabled")]
    [DataRow("duplicate-disabled")]
    [DataRow("blank-disabled")]
    public async Task InvalidDrafts_DoNotReplaceExistingCatalog(string fault) {
        var original = New("Original");
        await _store.SaveAsync([original]);
        byte[] before = await File.ReadAllBytesAsync(_path);
        var candidate = fault switch {
            "identity" => original with { Id = "invalid" },
            "empty-name" => original with { Name = " " },
            "long-name" => original with { Name = new string('x',81) },
            "empty-uid" => original with { WallpaperUids = [" "] },
            "duplicate-uid" => original with { WallpaperUids = ["wall", "WALL"] },
            "null-members" => original with { WallpaperUids = null! },
            "null-disabled" => original with { DisabledWallpaperUids = null! },
            "unknown-disabled" => original with { DisabledWallpaperUids = ["outside"] },
            "duplicate-disabled" => original with { DisabledWallpaperUids = ["first", "FIRST"] },
            "blank-disabled" => original with { DisabledWallpaperUids = [" "] },
            _ => original
        };
        var groups = fault switch {
            "duplicate-id" => new[] { original, original with { Name = "Different" } },
            "duplicate-name" => new[] { original, New(" original ") },
            _ => new[] { candidate }
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => _store.SaveAsync(groups));
        CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(_path));
        Assert.HasCount(1, Directory.GetFiles(_root));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("{")]
    [DataRow("{}")]
    [DataRow("{\"Version\":1,\"Groups\":[{\"Name\":\"Missing identity\",\"WallpaperUids\":[]}]}")]
    public async Task InvalidJson_LoadAndSaveFailWithoutOverwritingOriginal(string json) {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(_path,json);
        byte[] before = await File.ReadAllBytesAsync(_path);
        await Assert.ThrowsAsync<JsonException>(() => _store.LoadAsync());
        await Assert.ThrowsAsync<JsonException>(() => _store.SaveAsync([New("Replacement")]));
        CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(_path));
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("{\"Version\":2,\"Groups\":[]}")]
    [DataRow("{\"Version\":1,\"Groups\":null}")]
    [DataRow("{\"Version\":1,\"Groups\":[null]}")]
    public async Task InvalidCatalog_LoadAndSaveFailWithoutOverwritingOriginal(string json) {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(_path,json);
        byte[] before = await File.ReadAllBytesAsync(_path);
        await Assert.ThrowsAsync<InvalidDataException>(() => _store.LoadAsync());
        await Assert.ThrowsAsync<InvalidDataException>(() => _store.SaveAsync([New("Replacement")]));
        CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(_path));
    }

    [TestMethod]
    public async Task CanceledLoadAndSave_DoNotCreateFiles() {
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => _store.LoadAsync(canceled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => _store.SaveAsync([New("Canceled")],canceled.Token));
        Assert.IsFalse(Directory.Exists(_root));
    }

    [TestMethod]
    public async Task Save_CapturesMembershipBeforeReturningTheTask() {
        var group = New("Snapshot") with { DisabledWallpaperUids = ["first"] };
        var groups = new List<WallpaperLoopGroup> { group };
        var save = _store.SaveAsync(groups);
        group.WallpaperUids[0] = "changed-after-save-started";
        group.DisabledWallpaperUids[0] = "second";
        groups.Clear();
        await save;
        CollectionAssert.AreEqual(new[] { "first", "second" }, (await _store.LoadAsync()).Single().WallpaperUids);
        CollectionAssert.AreEqual(new[] { "first" }, (await _store.LoadAsync()).Single().DisabledWallpaperUids);
    }

    [TestMethod]
    public async Task CatalogWithoutDisabledMembers_EnablesAllMembers() {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(_path, $$"""{"Version":1,"Groups":[{"Id":"{{Guid.NewGuid():N}}","Name":"Group","WallpaperUids":["image"]}]}""");
        var loaded = (await _store.LoadAsync()).Single();
        Assert.IsEmpty(loaded.DisabledWallpaperUids);
        CollectionAssert.AreEqual(new[] { "image" }, loaded.WallpaperUids);
        await _store.SaveAsync([loaded with { DisabledWallpaperUids = ["IMAGE"] }]);
        CollectionAssert.AreEqual(new[] { "IMAGE" }, (await _store.LoadAsync()).Single().DisabledWallpaperUids);
    }

    [TestMethod]
    public async Task RemovingAllGroups_PersistsAnEmptyCatalogAndCanAddAgain() {
        await _store.SaveAsync([New("Original")]);
        await _store.SaveAsync([]);
        Assert.IsEmpty(await new WallpaperLoopStore(_path).LoadAsync());
        Assert.IsTrue(File.Exists(_path));
        var next = New("Next");
        await _store.SaveAsync([next]);
        Assert.AreEqual(next.Id, (await _store.LoadAsync()).Single().Id);
    }

    [TestMethod]
    public async Task CachedGroup_DoesNotReadTheFileAgainUntilRefreshed() {
        var original = New("Original");
        await _store.SaveAsync([original]);
        var cached = await _store.GetGroupAsync(original.Id);
        using (var locked = new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
            Assert.AreSame(cached, await _store.GetGroupAsync(original.Id.ToUpperInvariant()));
            Assert.IsNull(await _store.GetGroupAsync(Guid.NewGuid().ToString("N")));
        }
        await new WallpaperLoopStore(_path).SaveAsync([original with { Name = "Updated", WallpaperUids = ["third"] }]);
        Assert.AreSame(cached, await _store.GetGroupAsync(original.Id));
        await _store.RefreshAsync();
        var updated = await _store.GetGroupAsync(original.Id);
        Assert.AreNotSame(cached, updated);
        Assert.AreEqual("Updated", updated!.Name);
        CollectionAssert.AreEqual(new[] { "third" }, updated.WallpaperUids);
        CollectionAssert.AreEqual(original.WallpaperUids, cached!.WallpaperUids);
    }

    [TestMethod]
    public async Task CachedGroup_LoadsOnceFromDisk_AndSaveAndRemovalPublishNewSnapshots() {
        var original = New("Original");
        await _store.SaveAsync([original]);
        var reader = new WallpaperLoopStore(_path);
        var first = await reader.GetGroupAsync(original.Id);
        using (var locked = new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.AreSame(first, await reader.GetGroupAsync(original.Id));
        var updated = original with { Name = "Changed" };
        await reader.SaveAsync([updated]);
        Assert.AreNotSame(first, await reader.GetGroupAsync(original.Id));
        await reader.SaveAsync([]);
        Assert.IsNull(await reader.GetGroupAsync(original.Id));
        Assert.IsNull(await new WallpaperLoopStore(Path.Combine(_root, "missing", "groups.json")).GetGroupAsync(original.Id));
        Assert.IsFalse(Directory.Exists(Path.Combine(_root, "missing")));
    }

    [TestMethod]
    public async Task FailedRefresh_DoesNotPublishOldDataAsANewSnapshot_AndCanRecover() {
        var original = New("Original");
        await _store.SaveAsync([original]);
        var cached = await _store.GetGroupAsync(original.Id);
        string valid = await File.ReadAllTextAsync(_path);
        using (var canceled = new CancellationTokenSource()) {
            canceled.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => _store.RefreshAsync(canceled.Token));
            await Assert.ThrowsAsync<OperationCanceledException>(() => _store.GetGroupAsync(original.Id, canceled.Token));
        }
        Assert.AreSame(cached, await _store.GetGroupAsync(original.Id));
        await File.WriteAllTextAsync(_path, "{");
        await Assert.ThrowsExactlyAsync<JsonException>(() => _store.RefreshAsync());
        await Assert.ThrowsExactlyAsync<JsonException>(() => _store.GetGroupAsync(original.Id));
        Assert.AreEqual("{", await File.ReadAllTextAsync(_path));
        await File.WriteAllTextAsync(_path, valid);
        await _store.RefreshAsync();
        Assert.AreEqual(original.Name, (await _store.GetGroupAsync(original.Id))!.Name);
        Assert.AreNotSame(cached, await _store.GetGroupAsync(original.Id));
    }

    private static WallpaperLoopGroup New(string name) => new() { Name = name, WallpaperUids = ["first", "second"] };
    private string _root = null!, _path = null!;
    private WallpaperLoopStore _store = null!;
}
