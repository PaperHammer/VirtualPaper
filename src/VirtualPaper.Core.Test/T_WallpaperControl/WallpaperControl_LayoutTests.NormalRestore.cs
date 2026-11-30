using System.Text.Json;
using VirtualPaper.Common;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories;
using VirtualPaper.Models.Cores;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_LayoutTests {
    [TestMethod]
    [DataRow(WallpaperArrangement.Per, RuntimeType.RImage)]
    [DataRow(WallpaperArrangement.Duplicate, RuntimeType.RImage)]
    [DataRow(WallpaperArrangement.Expand, RuntimeType.RImage)]
    [DataRow(WallpaperArrangement.Per, RuntimeType.RImage3D)]
    [DataRow(WallpaperArrangement.Duplicate, RuntimeType.RImage3D)]
    [DataRow(WallpaperArrangement.Expand, RuntimeType.RImage3D)]
    public async Task NormalRestorer_ReusesSavedRuntimeTypeDepthAndEffects(WallpaperArrangement arrangement, RuntimeType type) {
        string root = Path.Combine(Path.GetTempPath(), "vp-normal-restore-" + Guid.NewGuid().ToString("N"));
        try {
            var monitor = _monitorMgr.Object.PrimaryMonitor;
            var basic = await AddStoredWallpaperAsync(root, "saved-wallpaper", monitor, type);
            var layout = _capturedLayouts.Single();
            string source = Path.Combine(basic.FolderPath, monitor.Content, type.ToString(), Constants.Field.WpRuntimeDataFileName);
            var runtime = WpRuntimeData.Load(source);
            string depth = Path.Combine(basic.FolderPath, "saved-depth.png");
            await File.WriteAllBytesAsync(depth, [1, 2, 3]);
            runtime.DepthFilePath = depth;
            runtime.Save();
            byte[] original = File.ReadAllBytes(source);
            var factory = new NormalModeFactory();
            using var mode = await factory.RestoreAsync(JsonSerializer.SerializeToElement(layout, WallpaperLayoutContext.Default.IWallpaperLayout),
                new(monitor.Content, arrangement));

            var request = await mode.GetWallpaperAsync();

            Assert.AreEqual(PlaybackMode.Normal, mode.Mode);
            Assert.AreEqual(type, request.Data.RType);
            Assert.AreEqual(basic.WallpaperUid, request.Data.WallpaperUid);
            Assert.AreEqual(basic.FilePath, request.Data.FilePath);
            Assert.AreEqual(depth, request.Data.DepthFilePath);
            Assert.IsFalse(request.IsFromPreview);
            Assert.AreEqual("{\"Saturation\":0.37}", File.ReadAllText(request.Data.WpEffectFilePathUsing));
            string content = arrangement == WallpaperArrangement.Per ? monitor.Content : arrangement.ToString();
            Assert.AreEqual(Path.Combine(basic.FolderPath, content, type.ToString(), Constants.Field.WpEffectFilePathUsing), request.Data.WpEffectFilePathUsing);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(source), "Restore must retain the source runtime.");
            Assert.AreEqual("media", File.ReadAllText(basic.FilePath));
        }
        finally { _sut.Dispose(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
