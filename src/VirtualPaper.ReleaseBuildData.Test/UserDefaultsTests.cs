using System.Text.Json;

namespace VirtualPaper.ReleaseBuildData.Test;

[TestClass]
public class UserDefaultsTests {
    [TestMethod]
    [TestCategory("ReleaseBuild")]
    public void DefaultCatalog_IsShippedUnchangedAndReferencesEveryBundledWallpaper() {
        var assembly = typeof(UserDefaultsTests).Assembly;
        const string name = "wallpaper_loops.json";
        using var expected = assembly.GetManifestResourceStream("VirtualPaper.UserDefaults." + name);
        Assert.IsNotNull(expected, "The authored default catalog is missing from the test inventory.");
        using var buffer = new MemoryStream(); expected.CopyTo(buffer);
        string path = Path.Combine(ReleaseBuildSanityTests.ReleaseDir, "UserDefaults", name);
        ReleaseBuildSanityTests.AssertFileExists(path, "Initial user wallpaper groups");
        byte[] actual = File.ReadAllBytes(path);
        CollectionAssert.AreEqual(buffer.ToArray(), actual, "The packaged default configuration is missing or stale.");
        using var catalog = JsonDocument.Parse(actual);
        Assert.AreEqual(1, catalog.RootElement.GetProperty("Version").GetInt32());
        var group = catalog.RootElement.GetProperty("Groups").EnumerateArray().Single();
        CollectionAssert.AreEqual(new[] { group.GetProperty("Id").GetString() },
            catalog.RootElement.GetProperty("KnownDefaultGroupIds").EnumerateArray().Select(id => id.GetString()).ToArray());
        Assert.IsTrue(Guid.TryParseExact(group.GetProperty("Id").GetString(), "N", out _));
        Assert.IsFalse(string.IsNullOrWhiteSpace(group.GetProperty("Name").GetString()));
        var builtinUids = assembly.GetManifestResourceNames().Where(resource => resource.StartsWith("VirtualPaper.BuiltIn."))
            .Select(resource => {
                using var stream = assembly.GetManifestResourceStream(resource)!;
                using var data = JsonDocument.Parse(stream);
                return data.RootElement.GetProperty("WallpaperUid").GetString()!;
            }).ToArray();
        Assert.IsGreaterThan(0, builtinUids.Length);
        var configured = group.GetProperty("WallpaperUids").EnumerateArray().Select(uid => uid.GetString()!).ToArray();
        CollectionAssert.AreEquivalent(builtinUids, configured);
        Assert.AreEqual(0, group.GetProperty("DisabledWallpaperUids").GetArrayLength());
    }
}
