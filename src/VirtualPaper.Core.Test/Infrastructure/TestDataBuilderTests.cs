using VirtualPaper.Common;

namespace VirtualPaper.Core.Test.Infrastructure;

[TestClass]
public class TestDataBuilderTests {
    [TestMethod]
    public void WallpaperData_RuntimeFilesAreIsolatedAndCleaned() {
        var paths = new List<string>();
        string? firstFolder = null, secondFolder = null;
        try {
            var first = TestDataBuilder.CreateValidPlayerData(paths).Object;
            var second = TestDataBuilder.CreateValidPlayerData(paths).Object;
            firstFolder = first.FolderPath;
            secondFolder = second.FolderPath;
            Assert.AreNotEqual(firstFolder, secondFolder);
            string runtime = Path.Combine("Duplicate", RuntimeType.RImage.ToString(), Constants.Field.WpRuntimeDataFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(firstFolder, runtime))!);
            File.WriteAllText(Path.Combine(firstFolder, runtime), "broken runtime from another wallpaper");
            Assert.IsFalse(File.Exists(Path.Combine(secondFolder, runtime)));
            Assert.IsTrue(File.Exists(first.FilePath));
            Assert.IsTrue(File.Exists(second.FilePath));
        }
        finally { TestDataBuilder.CleanupTempFiles(paths); }
        Assert.IsFalse(Directory.Exists(firstFolder));
        Assert.IsFalse(Directory.Exists(secondFolder));
        Assert.IsEmpty(paths);
    }

    [TestMethod]
    public void PreviewData_SameUidDoesNotShareEffectDirectory() {
        var paths = new List<string>();
        try {
            var first = TestDataBuilder.CreateValidPlayerDataWithEffectPaths(paths).Object;
            var second = TestDataBuilder.CreateValidPlayerDataWithEffectPaths(paths).Object;
            Assert.AreNotEqual(first.FolderPath, second.FolderPath);
            Assert.IsTrue(Path.GetFullPath(first.FolderPath).StartsWith(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(Constants.CommonPaths.TempDir)) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase));
            File.Delete(first.WpEffectFilePathUsing);
            Assert.IsTrue(File.Exists(second.WpEffectFilePathUsing));
        }
        finally { TestDataBuilder.CleanupTempFiles(paths); }
    }
}
