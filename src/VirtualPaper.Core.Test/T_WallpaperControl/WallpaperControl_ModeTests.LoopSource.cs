using Moq;
using System.Text.Json.Nodes;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories;
using VirtualPaper.Models.Cores;
using VirtualPaper.Services;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_ModeTests {
    [TestMethod]
    [DataRow(WallpaperArrangement.Per, false)]
    [DataRow(WallpaperArrangement.Duplicate, false)]
    [DataRow(WallpaperArrangement.Expand, false)]
    [DataRow(WallpaperArrangement.Per, true)]
    [DataRow(WallpaperArrangement.Duplicate, true)]
    [DataRow(WallpaperArrangement.Expand, true)]
    public async Task StoredLoop_UsesTheTargetRuntime_AndPreservesExistingEffects(WallpaperArrangement arrangement, bool existingRuntime) {
        _arrangement = arrangement;
        string root = Path.Combine(Path.GetTempPath(), "vp-loop-playing-" + Guid.NewGuid().ToString("N"));
        try {
            var (_, group, basic) = await CreateStoredLoopAsync(root);
            string content = arrangement == WallpaperArrangement.Per ? Display(0).Content : arrangement.ToString();
            string runtimeFolder = Path.Combine(basic.FolderPath, content, RuntimeType.RImage.ToString());
            string usingFile = Path.Combine(runtimeFolder, Constants.Field.WpEffectFilePathUsing);
            string metadataFile = Path.Combine(runtimeFolder, Constants.Field.WpRuntimeDataFileName);
            byte[]? original = null;
            const string custom = "{\"Saturation\":0.37}";
            if (existingRuntime) {
                Directory.CreateDirectory(runtimeFolder);
                await File.WriteAllTextAsync(usingFile, custom);
                new WpRuntimeData {
                    FolderPath = basic.FolderPath, MonitorContent = content, RType = RuntimeType.RImage,
                    WpEffectFilePathUsing = usingFile, WpEffectFilePathTemplate = usingFile, WpEffectFilePathTemporary = usingFile,
                    AppInfo = new() { AppVersion = "0.6.2.0" }
                }.Save();
                original = await File.ReadAllBytesAsync(metadataFile);
            }
            Assert.IsTrue((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop(group.Id), Display(0))).IsFinished);

            Assert.AreEqual(PlaybackMode.Loop, _sut.GetPlayMode(Display(0)));
            Assert.HasCount(arrangement == WallpaperArrangement.Duplicate ? 2 : 1, _sut.Wallpapers);
            Assert.IsTrue(_sut.Wallpapers.All(player => player.Data.WpEffectFilePathUsing == usingFile));
            var runtime = WpRuntimeData.Load(metadataFile);
            Assert.AreEqual(content, runtime.MonitorContent);
            Assert.IsTrue(File.Exists(runtime.WpEffectFilePathTemplate));
            Assert.AreEqual("media-bytes", await File.ReadAllTextAsync(basic.FilePath));
            if (existingRuntime) {
                Assert.AreEqual(custom, await File.ReadAllTextAsync(usingFile));
                CollectionAssert.AreEqual(original!, await File.ReadAllBytesAsync(metadataFile));
            }
        }
        finally { _sut.CloseAllWallpapers(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task StoredLoop_RuntimeCreationFails_PreservesWallpaperFilesAndPreviousMode() {
        await ApplyAsync("previous", 0);
        var previousMode = Modes().Single();
        var previousPlayer = _sut.Wallpapers.Single();
        string root = Path.Combine(Path.GetTempPath(), "vp-loop-failed-runtime-" + Guid.NewGuid().ToString("N"));
        try {
            var (source, group, basic) = await CreateStoredLoopAsync(root);
            string blockedMetadata = Path.Combine(basic.FolderPath, Display(0).Content,
                RuntimeType.RImage.ToString(), Constants.Field.WpRuntimeDataFileName);
            Directory.CreateDirectory(blockedMetadata);
            string blocked = Path.Combine(blockedMetadata, "existing.txt");
            await File.WriteAllTextAsync(blocked, "existing-file");
            var loop = await source.CreateAsync(group.Id);

            Assert.IsFalse((await ApplyLoopAsync(loop, Display(0))).IsFinished);

            Assert.AreSame(previousMode, Modes().Single());
            Assert.AreSame(previousPlayer, _sut.Wallpapers.Single());
            Assert.IsFalse(previousMode.StoppingToken.IsCancellationRequested);
            Assert.IsTrue(loop.StoppingToken.IsCancellationRequested);
            Assert.AreEqual("media-bytes", await File.ReadAllTextAsync(basic.FilePath));
            Assert.AreEqual("existing-file", await File.ReadAllTextAsync(blocked));
            Assert.AreEqual(basic.WallpaperUid, WpBasicData.Load(Path.Combine(basic.FolderPath, Constants.Field.WpBasicDataFileName)).WallpaperUid);
        }
        finally { _sut.CloseAllWallpapers(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    [DataRow("json")]
    [DataRow("empty")]
    [DataRow("type")]
    [DataRow("target")]
    [DataRow("using")]
    [DataRow("template")]
    [DataRow("version")]
    public async Task StoredLoop_InvalidExistingRuntime_PreservesFilesAndPreviousPlayback(string fault) {
        await ApplyAsync("previous", 0);
        var previousMode = Modes().Single();
        var previousPlayer = _sut.Wallpapers.Single();
        string root = Path.Combine(Path.GetTempPath(), "vp-loop-invalid-runtime-" + Guid.NewGuid().ToString("N"));
        try {
            var (_, group, basic) = await CreateStoredLoopAsync(root);
            string runtimeFolder = Path.Combine(basic.FolderPath, Display(0).Content, RuntimeType.RImage.ToString());
            Directory.CreateDirectory(runtimeFolder);
            string usingFile = Path.Combine(runtimeFolder, Constants.Field.WpEffectFilePathUsing);
            string template = Path.Combine(basic.FolderPath, Constants.Field.WpEffectFilePathTemplate);
            await File.WriteAllTextAsync(usingFile, "{\"Saturation\":0.37}");
            await File.WriteAllTextAsync(template, "{\"Saturation\":0.81}");
            new WpRuntimeData {
                FolderPath = basic.FolderPath, MonitorContent = Display(0).Content, RType = RuntimeType.RImage,
                WpEffectFilePathUsing = usingFile, WpEffectFilePathTemplate = template, WpEffectFilePathTemporary = usingFile,
                AppInfo = new() { AppVersion = "0.6.2.0" }
            }.Save();
            string metadata = Path.Combine(runtimeFolder, Constants.Field.WpRuntimeDataFileName);
            var json = JsonNode.Parse(await File.ReadAllTextAsync(metadata))!.AsObject();
            if (fault == "json") await File.WriteAllTextAsync(metadata, "{");
            else if (fault == "empty") await File.WriteAllTextAsync(metadata, "null");
            else if (fault == "using") File.Delete(usingFile);
            else if (fault == "template") File.Delete(template);
            else {
                if (fault == "type") json[nameof(WpRuntimeData.RType)] = RuntimeType.RVideo.ToString();
                else if (fault == "target") json[nameof(WpRuntimeData.MonitorContent)] = "another-display";
                else json[nameof(WpRuntimeData.AppInfo)]![nameof(ApplicationInfo.AppVersion)] = string.Empty;
                await File.WriteAllTextAsync(metadata, json.ToJsonString());
            }
            var originals = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, File.ReadAllBytes);
            int errors = 0;
            _sut.WallpaperError += (_, _) => errors++;

            Assert.IsFalse((await _sut.SetWallpaperAsync(new WallpaperModeRequest.Loop(group.Id), Display(0))).IsFinished);

            Assert.AreEqual(1, errors);
            Assert.AreSame(previousMode, Modes().Single());
            Assert.AreSame(previousPlayer, _sut.Wallpapers.Single());
            Assert.IsFalse(previousMode.StoppingToken.IsCancellationRequested);
            Assert.HasCount(1, _players);
            CollectionAssert.AreEquivalent(originals.Keys.ToArray(), Directory.GetFiles(root, "*", SearchOption.AllDirectories));
            foreach (var (path, bytes) in originals) CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(path), path);
        }
        finally { _sut.CloseAllWallpapers(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private async Task<(LoopModeFactory Source, WallpaperLoopGroup Group, WpBasicData Basic)> CreateStoredLoopAsync(string root) {
        string library = Path.Combine(root, "wallpapers");
        string folder = Path.Combine(library, "member-folder");
        Directory.CreateDirectory(folder);
        string media = Path.Combine(folder, "media.bin");
        await File.WriteAllTextAsync(media, "media-bytes");
        var basic = new WpBasicData {
            WallpaperUid = "member-uid", FType = FileType.FImage, FolderPath = folder, FilePath = media,
            AppInfo = new() { AppVersion = "0.6.2.0" }
        };
        await basic.SaveMetadataAsync();
        Mock.Get(_settings.Object.Settings).SetupGet(settings => settings.WallpaperDir).Returns(library);
        Mock.Get(_settings.Object.Settings).SetupGet(settings => settings.BuiltInWallpapersDir).Returns(Path.Combine(root, "built-in"));
        var store = new WallpaperLoopStore(Path.Combine(root, "wallpaper_loops.json"));
        var group = new WallpaperLoopGroup { Name = "Stored group", WallpaperUids = [basic.WallpaperUid] };
        await store.SaveAsync([group]);
        var source = new LoopModeFactory(new WallpaperLibraryResolver(_settings.Object), store);
        _loopModeFactory.Setup(factory => factory.CreateAsync(group.Id, It.IsAny<CancellationToken>()))
            .Returns((string id, CancellationToken token) => source.CreateAsync(id, token));
        return (source, group, basic);
    }
}
