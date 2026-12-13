using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Services;

namespace VirtualPaper.Core.Test.T_Workflows;

[TestClass]
public class UserDefaultsInstallerTests {
    [TestInitialize]
    public void Initialize() {
        _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "VirtualPaper.UserDefaults", Guid.NewGuid().ToString("N"))).FullName;
        _source = Path.Combine(_root, "package"); _destination = Path.Combine(_root, "user");
    }
    [TestCleanup] public void Cleanup() => Directory.Delete(_root, true);

    [TestMethod]
    public async Task ShippedFile_IsCopiedIntoUserStorageAndReadAsTheCompleteCatalog() {
        string source = Path.Combine(AppContext.BaseDirectory, Constants.FolderName.UserDefaultsFolderName);
        UserDefaultsInstaller.Install(source, _destination);
        string destination = Path.Combine(_destination, "wallpaper_loops.json");
        CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(source, "wallpaper_loops.json")), File.ReadAllBytes(destination));
        var group = (await new WallpaperLoopStore(destination).LoadAsync()).Single();
        Assert.IsFalse(string.IsNullOrWhiteSpace(group.Name));
        string builtinRoot = Path.Combine(AppContext.BaseDirectory, Constants.FolderName.BuiltInWallpapersFolderName);
        var uids = Directory.EnumerateFiles(builtinRoot, Constants.Field.WpBasicDataFileName, SearchOption.AllDirectories)
            .Select(path => {
                using var metadata = JsonDocument.Parse(File.ReadAllText(path));
                return metadata.RootElement.GetProperty("WallpaperUid").GetString()!;
            }).ToArray();
        CollectionAssert.AreEquivalent(uids, group.WallpaperUids);
    }

    [TestMethod]
    [DataRow("custom")]
    [DataRow("empty")]
    [DataRow("corrupt")]
    public async Task ExistingUserFile_PreservesGroupsAndMergesOnlyIntoNonemptyCatalogs(string state) {
        WriteDefault(); Directory.CreateDirectory(_destination);
        string path = Path.Combine(_destination, "wallpaper_loops.json");
        if (state == "corrupt") File.WriteAllText(path, "corrupted catalog");
        else await new WallpaperLoopStore(path).SaveAsync(state == "empty" ? []
            : [new WallpaperLoopGroup { Name = "My group", WallpaperUids = ["my-wallpaper"] }]);
        byte[] before = File.ReadAllBytes(path);
        UserDefaultsInstaller.Install(_source, _destination);
        if (state == "corrupt") { CollectionAssert.AreEqual(before, File.ReadAllBytes(path)); return; }
        var loaded = await new WallpaperLoopStore(path).LoadAsync();
        if (state == "empty") Assert.IsEmpty(loaded);
        else {
            Assert.HasCount(2, loaded);
            Assert.AreEqual("My group", loaded[0].Name);
            CollectionAssert.AreEqual(new[] { "my-wallpaper" }, loaded[0].WallpaperUids);
        }
    }

    [TestMethod]
    public void MissingPackageDefaults_CreateNoUserDirectory() {
        UserDefaultsInstaller.Install(_source, _destination);
        Assert.IsFalse(Directory.Exists(_destination));
    }

    [TestMethod]
    public async Task DeletingAllGroups_IsPreservedWhenTheApplicationStartsAgain() {
        WriteDefault(); UserDefaultsInstaller.Install(_source, _destination);
        var store = new WallpaperLoopStore(Path.Combine(_destination, "wallpaper_loops.json"));
        await store.SaveAsync([]);
        UserDefaultsInstaller.Install(_source, _destination);
        Assert.IsEmpty(await store.LoadAsync());
    }

    [TestMethod]
    public void CopyFailure_PublishesNoPartialFileAndCleansTemporaryFiles() {
        string source = WriteDefault();
        using (File.Open(source, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsExactly<IOException>(() => UserDefaultsInstaller.Install(_source, _destination));
        Assert.IsFalse(File.Exists(Path.Combine(_destination, "wallpaper_loops.json")));
        Assert.IsEmpty(Directory.GetFiles(_destination));
        UserDefaultsInstaller.Install(_source, _destination);
        CollectionAssert.AreEqual(File.ReadAllBytes(source), File.ReadAllBytes(Path.Combine(_destination, "wallpaper_loops.json")));
    }

    [TestMethod]
    public void DirectoryCollision_PreservesUserContentAndCleansTemporaryFiles() {
        WriteDefault();
        string collision = Directory.CreateDirectory(Path.Combine(_destination, "wallpaper_loops.json")).FullName;
        File.WriteAllText(Path.Combine(collision, "user.txt"), "user data");
        Assert.ThrowsExactly<IOException>(() => UserDefaultsInstaller.Install(_source, _destination));
        Assert.AreEqual("user data", File.ReadAllText(Path.Combine(collision, "user.txt")));
        Assert.IsEmpty(Directory.GetFiles(_destination));
    }

    [TestMethod]
    public async Task ConcurrentStartup_CreatesOneCompleteFileWithoutTemporaryResidue() {
        string source = WriteDefault();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => UserDefaultsInstaller.Install(_source, _destination))));
        CollectionAssert.AreEqual(File.ReadAllBytes(source), File.ReadAllBytes(Path.Combine(_destination, "wallpaper_loops.json")));
        Assert.HasCount(1, Directory.GetFiles(_destination));
    }

    [TestMethod]
    public void LaterPackage_OnlyAddsNewConfigurationFiles() {
        WriteDefault(); UserDefaultsInstaller.Install(_source, _destination);
        string path = Path.Combine(_destination, "wallpaper_loops.json");
        File.WriteAllText(path, "user changes");
        File.WriteAllText(Path.Combine(_source, "future.json"), "new default");
        UserDefaultsInstaller.Install(_source, _destination);
        Assert.AreEqual("user changes", File.ReadAllText(path));
        Assert.AreEqual("new default", File.ReadAllText(Path.Combine(_destination, "future.json")));
    }

    [TestMethod]
    public async Task MergingExistingDefault_PreservesEveryUserEditAndDoesNotRewriteAgain() {
        WriteDefault(); UserDefaultsInstaller.Install(_source, _destination);
        string path = Path.Combine(_destination, "wallpaper_loops.json");
        var store = new WallpaperLoopStore(path);
        var group = (await store.LoadAsync()).Single() with {
            Name = "My customized group", WallpaperUids = ["second", "first"], DisabledWallpaperUids = ["second"]
        };
        await store.SaveAsync([group]);
        byte[] before = File.ReadAllBytes(path);
        UserDefaultsInstaller.Install(_source, _destination);
        UserDefaultsInstaller.Install(_source, _destination);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    public async Task DefaultIdentity_IsMatchedIgnoringCaseWithoutAddingADuplicate() {
        string source = WriteDefault(); Directory.CreateDirectory(_destination);
        var legacy = JsonNode.Parse(File.ReadAllText(source))!;
        legacy.AsObject().Remove("KnownDefaultGroupIds");
        var group = legacy["Groups"]![0]!;
        group["Id"] = group["Id"]!.GetValue<string>().ToUpperInvariant();
        group["Name"] = "User name";
        group["WallpaperUids"] = new JsonArray("second", "first");
        group["DisabledWallpaperUids"] = new JsonArray("second");
        string path = Path.Combine(_destination, "wallpaper_loops.json");
        File.WriteAllText(path, legacy.ToJsonString());
        UserDefaultsInstaller.Install(_source, _destination);
        var saved = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.IsTrue(JsonNode.DeepEquals(legacy["Groups"], saved["Groups"]));
        Assert.HasCount(1, await new WallpaperLoopStore(path).LoadAsync());
    }

    [TestMethod]
    public async Task DeletedDefault_DoesNotReturnButANewDefaultGroupIsAppended() {
        string source = WriteDefault(); UserDefaultsInstaller.Install(_source, _destination);
        string path = Path.Combine(_destination, "wallpaper_loops.json");
        var store = new WallpaperLoopStore(path);
        string originalId = (await store.LoadAsync()).Single().Id;
        var custom = new WallpaperLoopGroup { Name = "User group", WallpaperUids = ["user"] };
        await store.SaveAsync([custom]);
        var added = new WallpaperLoopGroup { Name = "New bundled group", WallpaperUids = ["new-default"] };
        var defaults = JsonNode.Parse(File.ReadAllText(source))!;
        defaults["Groups"]!.AsArray().Add(JsonSerializer.SerializeToNode(added));
        defaults["KnownDefaultGroupIds"]!.AsArray().Add(added.Id);
        File.WriteAllText(source, defaults.ToJsonString());
        UserDefaultsInstaller.Install(_source, _destination);
        var result = await store.LoadAsync();
        CollectionAssert.AreEqual(new[] { custom.Id, added.Id }, result.Select(group => group.Id).ToArray());
        Assert.IsFalse(result.Any(group => group.Id == originalId));
        var known = JsonNode.Parse(File.ReadAllText(path))!["KnownDefaultGroupIds"]!.AsArray().Select(id => id!.GetValue<string>()).ToArray();
        CollectionAssert.AreEquivalent(new[] { originalId, added.Id }, known);
        await store.SaveAsync([]);
        UserDefaultsInstaller.Install(_source, _destination);
        Assert.IsEmpty(await store.LoadAsync());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LegacyCatalog_MergesWithUniqueNamesAndPreservesUnknownUserFields(bool longName) {
        string source = WriteDefault();
        var defaults = JsonNode.Parse(File.ReadAllText(source))!;
        string name = longName ? new string('x', 80) : defaults["Groups"]![0]!["Name"]!.GetValue<string>();
        defaults["Groups"]![0]!["Name"] = name;
        File.WriteAllText(source, defaults.ToJsonString());
        Directory.CreateDirectory(_destination);
        string path = Path.Combine(_destination, "wallpaper_loops.json");
        var custom = new WallpaperLoopGroup { Name = name, WallpaperUids = ["user"] };
        var root = new JsonObject { ["Version"] = 1, ["Groups"] = new JsonArray(JsonSerializer.SerializeToNode(custom)),
            ["FutureRootSetting"] = new JsonObject { ["Value"] = "keep" } };
        root["Groups"]![0]!["FutureGroupSetting"] = new JsonArray(1, 2, 3);
        File.WriteAllText(path, root.ToJsonString());
        UserDefaultsInstaller.Install(_source, _destination);
        var store = new WallpaperLoopStore(path);
        var groups = await store.LoadAsync();
        Assert.HasCount(2, groups);
        Assert.AreEqual(custom.Id, groups[0].Id); Assert.AreEqual(name, groups[0].Name);
        string expected = name[..Math.Min(name.Length, 76)] + " (2)";
        Assert.AreEqual(expected, groups[1].Name);
        await store.SaveAsync(groups);
        var saved = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.IsTrue(JsonNode.DeepEquals(root["FutureRootSetting"], saved["FutureRootSetting"]));
        Assert.IsTrue(JsonNode.DeepEquals(root["Groups"]![0]!["FutureGroupSetting"], saved["Groups"]![0]!["FutureGroupSetting"]));
        byte[] before = File.ReadAllBytes(path);
        UserDefaultsInstaller.Install(_source, _destination);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    [DataRow("future-version")]
    [DataRow("invalid-known-ids")]
    [DataRow("invalid-source")]
    public void UnsupportedOrInvalidCatalog_IsSkippedWithoutChangingTheUserFile(string state) {
        string source = WriteDefault(); Directory.CreateDirectory(_destination);
        string path = Path.Combine(_destination, "wallpaper_loops.json");
        var user = JsonNode.Parse(File.ReadAllText(source))!;
        if (state == "future-version") user["Version"] = 99;
        if (state == "invalid-known-ids") user["KnownDefaultGroupIds"] = new JsonArray("invalid");
        if (state == "invalid-source") File.WriteAllText(source, "invalid package defaults");
        File.WriteAllText(path, user.ToJsonString());
        byte[] before = File.ReadAllBytes(path);
        UserDefaultsInstaller.Install(_source, _destination);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    public async Task ConcurrentMerge_AddsEachDefaultOnceAndKeepsTheOriginalGroupFirst() {
        WriteDefault(); Directory.CreateDirectory(_destination);
        string path = Path.Combine(_destination, "wallpaper_loops.json");
        var store = new WallpaperLoopStore(path);
        var custom = new WallpaperLoopGroup { Name = "User", WallpaperUids = ["mine"] };
        await store.SaveAsync([custom]);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => UserDefaultsInstaller.Install(_source, _destination))));
        var result = await store.LoadAsync();
        Assert.HasCount(2, result); Assert.AreEqual(custom.Id, result[0].Id);
        Assert.HasCount(1, Directory.GetFiles(_destination));
    }

    [TestMethod]
    public async Task LockedUserFile_FailedMergeRetainsOriginalAndCleansTemporaryFiles() {
        WriteDefault(); Directory.CreateDirectory(_destination);
        string path = Path.Combine(_destination, "wallpaper_loops.json");
        await new WallpaperLoopStore(path).SaveAsync([new WallpaperLoopGroup { Name = "User" }]);
        byte[] before = File.ReadAllBytes(path);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            UserDefaultsInstaller.Install(_source, _destination);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        Assert.HasCount(1, Directory.GetFiles(_destination));
    }

    private string WriteDefault() {
        Directory.CreateDirectory(_source);
        string path = Path.Combine(_source, "wallpaper_loops.json");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "UserDefaults", "wallpaper_loops.json"), path);
        return path;
    }
    private string _root = null!, _source = null!, _destination = null!;
}
