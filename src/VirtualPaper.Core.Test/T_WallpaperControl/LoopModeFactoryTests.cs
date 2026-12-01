using System.Text.Json;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Common.Utils.Storage;
using VirtualPaper.Factories;
using VirtualPaper.Models.Cores;
using VirtualPaper.Services.Interfaces;
using VirtualPaper.Services;
using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

[TestClass]
[TestCategory("Backend")]
public class LoopModeFactoryTests {
    [TestInitialize]
    public void Initialize() {
        _root = Path.Combine(Path.GetTempPath(), "vp-loop-source-" + Guid.NewGuid().ToString("N"));
        _user = Path.Combine(_root, "user");
        _builtIn = Path.Combine(_root, "built-in");
        Directory.CreateDirectory(_user);
        Directory.CreateDirectory(_builtIn);
        _settings = MockFactory.CreateUserSettings();
        Mock.Get(_settings.Object.Settings).SetupGet(settings => settings.WallpaperDir).Returns(() => _user);
        Mock.Get(_settings.Object.Settings).SetupGet(settings => settings.BuiltInWallpapersDir).Returns(() => _builtIn);
        _store = new WallpaperLoopStore(Path.Combine(_root, "wallpaper_loops.json"));
        _library = new(_settings.Object);
        _factory = new(_library, _store);
    }

    [TestCleanup]
    public void Cleanup() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [TestMethod]
    [DataRow(FileType.FImage, RuntimeType.RImage, false)]
    [DataRow(FileType.FGif, RuntimeType.RImage, true)]
    [DataRow(FileType.FVideo, RuntimeType.RVideo, false)]
    [DataRow(FileType.FWebZip, RuntimeType.RWeb, true)]
    public async Task StoredGroup_ResolvesActualMetadataUidInEitherLibrary_WithoutWritingWallpaperFiles(
        FileType type, RuntimeType expected, bool builtIn) {
        var basic = await AddWallpaperAsync(builtIn ? _builtIn : _user, "arbitrary-folder", "stored-uid", type);
        var group = await SaveGroupAsync("stored-uid");
        string path = Path.Combine(basic.FolderPath, Constants.Field.WpBasicDataFileName);
        byte[] metadata = await File.ReadAllBytesAsync(path);
        using var mode = await _factory.CreateAsync(group.Id.ToUpperInvariant());

        var request = await mode.GetWallpaperAsync();

        Assert.AreEqual("stored-uid", request.Data.WallpaperUid);
        Assert.AreEqual(expected, request.Data.RType);
        Assert.AreEqual(basic.FilePath, request.Data.FilePath);
        Assert.AreEqual(basic.FolderPath, request.Data.FolderPath);
        Assert.AreEqual(string.Empty, request.Data.WpEffectFilePathUsing);
        CollectionAssert.AreEqual(metadata, await File.ReadAllBytesAsync(path));
        CollectionAssert.AreEquivalent(new[] { Constants.Field.WpBasicDataFileName, "media.bin" },
            Directory.GetFiles(basic.FolderPath).Select(Path.GetFileName).ToArray());
        Assert.AreEqual("wallpaper-bytes", await File.ReadAllTextAsync(basic.FilePath));
    }

    [TestMethod]
    public async Task DuplicateIdentity_PrefersTheUserLibrary() {
        var user = await AddWallpaperAsync(_user, "user-copy", "same-uid");
        await AddWallpaperAsync(_builtIn, "built-in-copy", "same-uid");
        var group = await SaveGroupAsync("same-uid");
        using var mode = await _factory.CreateAsync(group.Id);

        Assert.AreEqual(user.FilePath, (await mode.GetWallpaperAsync()).Data.FilePath);
    }

    [TestMethod]
    [DataRow("malformed")]
    [DataRow("empty")]
    [DataRow("missing")]
    public async Task BrokenMetadata_DoesNotPreventResolvingAnotherGroupMember(string fault) {
        var broken = await AddWallpaperAsync(_user, "broken", "broken-uid");
        string path = Path.Combine(broken.FolderPath, Constants.Field.WpBasicDataFileName);
        if (fault == "missing") File.Delete(path);
        else await File.WriteAllTextAsync(path, fault == "empty" ? "null" : "{");
        var valid = await AddWallpaperAsync(_builtIn, "valid", "valid-uid");
        var group = await SaveGroupAsync("broken-uid", "valid-uid");
        using var mode = await _factory.CreateAsync(group.Id);

        Assert.AreEqual(valid.FilePath, (await mode.GetWallpaperAsync()).Data.FilePath);
        Assert.AreEqual("wallpaper-bytes", await File.ReadAllTextAsync(broken.FilePath));
    }

    [TestMethod]
    [DataRow(FileType.FDesign)]
    [DataRow(FileType.FWebDesign)]
    public async Task UnsupportedLibraryType_IsSkipped(FileType unsupported) {
        await AddWallpaperAsync(_user, "unsupported", "unsupported-uid", unsupported);
        var valid = await AddWallpaperAsync(_user, "valid", "valid-uid");
        var group = await SaveGroupAsync("unsupported-uid", "valid-uid");
        using var mode = await _factory.CreateAsync(group.Id);

        Assert.AreEqual(valid.FilePath, (await mode.GetWallpaperAsync()).Data.FilePath);
    }

    [TestMethod]
    public async Task MetadataChanges_AreReadAgainInsteadOfReusingCachedPlayerData() {
        var basic = await AddWallpaperAsync(_user, "member", "member-uid");
        var group = await SaveGroupAsync("member-uid");
        using var mode = await _factory.CreateAsync(group.Id);
        var first = (await mode.GetWallpaperAsync()).Data;
        string changedMedia = Path.Combine(basic.FolderPath, "changed.bin");
        await File.WriteAllTextAsync(changedMedia, "new-bytes");
        basic.FilePath = changedMedia;
        await basic.SaveMetadataAsync();

        var changed = (await mode.GetWallpaperAsync()).Data;

        Assert.AreEqual(changedMedia, changed.FilePath);
        Assert.AreNotSame(first, changed);
        Assert.AreEqual("wallpaper-bytes", await File.ReadAllTextAsync(first.FilePath));
    }

    [TestMethod]
    public async Task MigratedLibrary_UsesTheUpdatedRootWithoutChangingGroupIdentity() {
        var basic = await AddWallpaperAsync(_user, "member", "member-uid");
        var group = await SaveGroupAsync("member-uid");
        using var mode = await _factory.CreateAsync(group.Id);
        Assert.AreEqual(basic.FilePath, (await mode.GetWallpaperAsync()).Data.FilePath);
        string destination = Path.Combine(_root, "moved-user");
        Directory.Move(_user, destination);
        _user = destination;

        var data = (await mode.GetWallpaperAsync()).Data;

        Assert.AreEqual(Path.Combine(destination, "member", Path.GetFileName(basic.FilePath)), data.FilePath);
        Assert.AreEqual(Path.Combine(destination, "member"), data.FolderPath);
        Assert.AreEqual(group.Id, (await _store.LoadAsync()).Single().Id);
    }

    [TestMethod]
    public async Task ReplacedFolderIdentity_CannotPlayAnUnrelatedWallpaper() {
        var basic = await AddWallpaperAsync(_user, "member", "member-uid");
        var group = await SaveGroupAsync("member-uid");
        using var mode = await _factory.CreateAsync(group.Id);
        Assert.AreEqual(basic.FilePath, (await mode.GetWallpaperAsync()).Data.FilePath);
        basic.WallpaperUid = "unrelated-uid";
        await basic.SaveMetadataAsync();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => mode.GetWallpaperAsync());
    }

    [TestMethod]
    public async Task Version18AbsolutePaths_AreReadWithoutMigratingOrRewritingMetadata() {
        var basic = await AddWallpaperAsync(_user, "legacy", "legacy-uid");
        basic.AppInfo.FileVersion = "18";
        string path = Path.Combine(basic.FolderPath, Constants.Field.WpBasicDataFileName);
        JsonSaver.Save(path, basic, WpBasicDataContext.Default);
        byte[] original = await File.ReadAllBytesAsync(path);
        var group = await SaveGroupAsync("legacy-uid");
        using var mode = await _factory.CreateAsync(group.Id);

        Assert.AreEqual(basic.FilePath, (await mode.GetWallpaperAsync()).Data.FilePath);
        CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(path));
        Assert.AreEqual("18", WpBasicData.Load(path).AppInfo.FileVersion);
    }

    [TestMethod]
    public async Task MissingGroup_AndCancelledCreation_DoNotChangeTheCatalog() {
        var group = await SaveGroupAsync("missing-uid");
        string path = Path.Combine(_root, "wallpaper_loops.json");
        byte[] original = await File.ReadAllBytesAsync(path);
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => _factory.CreateAsync(Guid.NewGuid().ToString("N")));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => _factory.CreateAsync(group.Id, cancellation.Token));
        CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(path));
    }

    [TestMethod]
    public async Task SharedResolver_KeepsIndependentLookups_AndCapturesTheRequestedMembers() {
        await AddWallpaperAsync(_user, "first", "first-uid");
        await AddWallpaperAsync(_builtIn, "second", "second-uid");
        var requested = new List<string> { "first-uid" };
        var loading = _library.FindLocationsAsync(requested);
        requested.Clear();
        var first = await loading;
        var second = await _library.FindLocationsAsync(["second-uid"]);
        var empty = await _library.FindLocationsAsync([]);

        CollectionAssert.AreEqual(new[] { "first-uid" }, first.Keys.ToArray());
        CollectionAssert.AreEqual(new[] { "second-uid" }, second.Keys.ToArray());
        Assert.IsEmpty(empty);
        Assert.IsNull(await _library.LoadAsync(first["first-uid"], "second-uid"));
        Assert.AreEqual("first-uid", (await _library.LoadAsync(first["first-uid"], "FIRST-UID"))!.WallpaperUid);
    }

    [TestMethod]
    public async Task SharedResolver_CancelledLookupDoesNotChangeLaterQueries() {
        var basic = await AddWallpaperAsync(_user, "first", "first-uid");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => _library.FindLocationsAsync(["first-uid"], cancellation.Token));
        var locations = await _library.FindLocationsAsync(["first-uid"]);
        await Assert.ThrowsAsync<OperationCanceledException>(() => _library.LoadAsync(locations["first-uid"], "first-uid", cancellation.Token));

        Assert.AreEqual(basic.FilePath, (await _library.LoadAsync(locations["first-uid"], "first-uid"))!.FilePath);
    }

    [TestMethod]
    [DataRow("partial")]
    [DataRow("all")]
    [DataRow("empty")]
    public async Task StoredGroup_RespectsDisabledMembership_WithoutChangingTheSavedCatalog(string scenario) {
        var disabled = await AddWallpaperAsync(_user, "disabled", "disabled-uid");
        var enabled = await AddWallpaperAsync(_builtIn, "enabled", "enabled-uid");
        var group = new WallpaperLoopGroup {
            Name = "Stored selection",
            WallpaperUids = scenario == "empty" ? [] : [disabled.WallpaperUid, enabled.WallpaperUid],
            DisabledWallpaperUids = scenario switch {
                "all" => [disabled.WallpaperUid, enabled.WallpaperUid],
                "partial" => [disabled.WallpaperUid],
                _ => []
            }
        };
        await _store.SaveAsync([group]);
        string catalog = Path.Combine(_root, "wallpaper_loops.json");
        byte[] original = await File.ReadAllBytesAsync(catalog);
        using var mode = await _factory.CreateAsync(group.Id);

        if (scenario == "partial") {
            for (int i = 0; i < 3; i++)
                Assert.AreEqual(enabled.WallpaperUid, (await mode.GetWallpaperAsync()).Data.WallpaperUid);
        }
        else await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => mode.GetWallpaperAsync());

        CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(catalog));
        Assert.AreEqual("wallpaper-bytes", await File.ReadAllTextAsync(disabled.FilePath));
        Assert.AreEqual("wallpaper-bytes", await File.ReadAllTextAsync(enabled.FilePath));
    }

    [TestMethod]
    [DataRow("reorder", "third")]
    [DataRow("disable", "third")]
    [DataRow("add", "added")]
    [DataRow("remove-current", "second")]
    [DataRow("rename", "second")]
    public async Task SavedGroupChanges_AffectTheNextSelectionWithoutRecreatingTheMode(string change, string expected) {
        foreach (string uid in new[] { "first", "second", "third" })
            await AddWallpaperAsync(_user, uid, uid);
        var group = await SaveGroupAsync("first", "second", "third");
        using var mode = await _factory.CreateAsync(group.Id);
        Assert.AreEqual("first", (await mode.GetWallpaperAsync()).Data.WallpaperUid);
        var updated = change switch {
            "reorder" => group with { WallpaperUids = ["first", "third", "second"] },
            "disable" => group with { DisabledWallpaperUids = ["second"] },
            "add" => group with { WallpaperUids = ["first", "added"] },
            "remove-current" => group with { WallpaperUids = ["second", "third"] },
            _ => group with { Name = "Renamed" }
        };
        if (change == "add") await AddWallpaperAsync(_builtIn, "new-member", "added");
        await _store.SaveAsync([updated]);
        byte[] catalog = await File.ReadAllBytesAsync(Path.Combine(_root, "wallpaper_loops.json"));

        Assert.AreEqual(expected, (await mode.GetWallpaperAsync()).Data.WallpaperUid);
        if (change == "remove-current") {
            Assert.AreEqual("third", (await mode.GetWallpaperAsync()).Data.WallpaperUid);
            Assert.AreEqual("second", (await mode.GetWallpaperAsync()).Data.WallpaperUid);
        }

        CollectionAssert.AreEqual(catalog, await File.ReadAllBytesAsync(Path.Combine(_root, "wallpaper_loops.json")));
    }

    [TestMethod]
    [DataRow("empty")]
    [DataRow("disabled")]
    [DataRow("deleted")]
    [DataRow("corrupt")]
    public async Task UnusableSavedGroup_DoesNotContinueTheOldMembershipOrOverwriteTheCatalog(string change) {
        await AddWallpaperAsync(_user, "first", "first");
        var group = await SaveGroupAsync("first");
        using var mode = await _factory.CreateAsync(group.Id);
        Assert.AreEqual("first", (await mode.GetWallpaperAsync()).Data.WallpaperUid);
        string path = Path.Combine(_root, "wallpaper_loops.json");
        if (change == "corrupt") await File.WriteAllTextAsync(path, "{");
        else await _store.SaveAsync(change switch {
            "empty" => [group with { WallpaperUids = [] }],
            "disabled" => [group with { DisabledWallpaperUids = ["first"] }],
            _ => []
        });
        byte[] catalog = await File.ReadAllBytesAsync(path);

        if (change == "corrupt") {
            await Assert.ThrowsExactlyAsync<JsonException>(() => _store.RefreshAsync());
            await Assert.ThrowsExactlyAsync<JsonException>(() => mode.GetWallpaperAsync());
        }
        else await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => mode.GetWallpaperAsync());
        CollectionAssert.AreEqual(catalog, await File.ReadAllBytesAsync(path));
    }

    [TestMethod]
    public async Task UnchangedGroup_SelectionUsesTheCacheWhileTheCatalogIsLocked() {
        await AddWallpaperAsync(_user, "first", "first");
        var group = await SaveGroupAsync("first");
        using var mode = await _factory.CreateAsync(group.Id);
        using var locked = new FileStream(Path.Combine(_root, "wallpaper_loops.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        for (int i = 0; i < 3; i++)
            Assert.AreEqual("first", (await mode.GetWallpaperAsync()).Data.WallpaperUid);
    }

    private async Task<WallpaperLoopGroup> SaveGroupAsync(params string[] uids) {
        var group = new WallpaperLoopGroup { Name = "Test group", WallpaperUids = uids };
        await _store.SaveAsync([group]);
        return group;
    }

    private static async Task<WpBasicData> AddWallpaperAsync(string root, string folderName, string uid, FileType type = FileType.FImage) {
        string folder = Path.Combine(root, folderName);
        Directory.CreateDirectory(folder);
        string media = Path.Combine(folder, "media.bin");
        await File.WriteAllTextAsync(media, "wallpaper-bytes");
        var basic = new WpBasicData {
            WallpaperUid = uid, FType = type, FolderName = folderName, FolderPath = folder, FilePath = media,
            AppInfo = new() { AppName = "Virtual Paper", AppVersion = "0.6.2.0" }
        };
        await basic.SaveMetadataAsync();
        return basic;
    }

    private string _root = null!;
    private string _user = null!;
    private string _builtIn = null!;
    private Mock<IUserSettingsService> _settings = null!;
    private WallpaperLoopStore _store = null!;
    private LoopModeFactory _factory = null!;
    private WallpaperLibraryResolver _library = null!;
}
