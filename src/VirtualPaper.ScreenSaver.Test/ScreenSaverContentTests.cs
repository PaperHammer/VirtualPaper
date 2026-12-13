using System.Text.Json;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.ScreenSaver;
using VirtualPaper.ScreenSaver.Runtime;

namespace VirtualPaper.ScreenSaver.Test;

[TestClass]
public class ScreenSaverContentTests {
    [TestInitialize]
    public void Initialize() => Directory.CreateDirectory(_folder);

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_folder, recursive: true);

    [TestMethod]
    [DataRow("RImage", "picture #1.gif", "default.html")]
    [DataRow("RVideo", "video.mp4", "default.html")]
    [DataRow("RWeb", "web/index.html", "default.html")]
    [DataRow("RImage3D", "picture.png", "3d_depth_map.html")]
    public void Content_UsesSharedPageAndEscapedLocalUrls(string runtime, string name, string page) {
        string file = CreateFile(name);
        var content = new ScreenSaverContent(new StartArgsWeb {
            RuntimeType = runtime, FilePath = file, DepthFilePath = CreateFile("depth.png"),
            WpBasicDataFilePath = Path.Combine(_folder, "basic.json"),
        });
        Assert.AreEqual(page, content.PageName);
        Assert.AreEqual(_folder, content.Resource.Root);
        var url = new Uri(content.Resource.Url);
        Assert.AreEqual("https", url.Scheme);
        Assert.AreEqual(name, Uri.UnescapeDataString(url.AbsolutePath.TrimStart('/')));
        string script = content.LoadScript("receipt-id");
        Assert.Contains("receipt-id", script);
        Assert.Contains("wallpaper-", script);
        Assert.DoesNotContain(file, script);
        Assert.AreEqual(runtime == "RImage3D", content.DepthResource.HasValue);
        if (runtime == "RImage3D") Assert.DoesNotContain("RImage3D", script, "3D expects texture URLs, rather than a runtime argument.");
        else Assert.Contains(runtime, script);
    }

    [TestMethod]
    public void Content_RejectsMissingContentAndReferencesOutsideItsFolder() {
        string file = CreateFile("image.jpg");
        Assert.ThrowsExactly<FileNotFoundException>(() => new ScreenSaverContent(new StartArgsWeb { RuntimeType = "RImage", FilePath = file + ".missing" }));
        Assert.ThrowsExactly<InvalidDataException>(() => new ScreenSaverContent(new StartArgsWeb { RuntimeType = "unknown", FilePath = file }));
        Assert.ThrowsExactly<FileNotFoundException>(() => new ScreenSaverContent(new StartArgsWeb { RuntimeType = "RImage3D", FilePath = file }));
        Assert.ThrowsExactly<ArgumentException>(() => new ScreenSaverContent(new StartArgsWeb {
            RuntimeType = "RImage", FilePath = file, WpBasicDataFilePath = Path.Combine(_folder, "child", "basic.json"),
        }));
    }

    [TestMethod]
    public void StartupData_KeepsLegacyArguments_AndAllowsExplicitPreview() {
        var legacy = new StartArgs { FilePath = "old image.jpg", WallpaperType = "RImage" }.GetPlaybackData();
        Assert.AreEqual("old image.jpg", legacy.FilePath);
        Assert.AreEqual("RImage", legacy.RuntimeType);
        Assert.IsFalse(legacy.IsPreview);
        var args = new StartArgs {
            StartupData = JsonSerializer.Serialize(new StartArgsWeb { FilePath = "new image.jpg", RuntimeType = "RVideo" }, StartArgsWebContext.Default.StartArgsWeb),
            IsPreview = true,
        }.GetPlaybackData();
        Assert.AreEqual("new image.jpg", args.FilePath);
        Assert.IsTrue(args.IsPreview);
        Assert.ThrowsExactly<JsonException>(() => new StartArgs { StartupData = "broken" }.GetPlaybackData());
        Assert.ThrowsExactly<InvalidDataException>(() => new StartArgs { StartupData = "null" }.GetPlaybackData());
    }

    [TestMethod]
    public void EffectScripts_PreserveValuesAndIgnoreUiOnlyFields() {
        string config = CreateFile("effect.json", """
            {"Atmosphere":{"Type":"Dropdown","Value":8},"Brightness":{"Type":"Slider","Value":1.25},
            "Parallax":{"Type":"Checkbox","Value":true},"ParallaxAutoDrift":{"Type":"Checkbox","Value":false},
            "DepthOfField":{"Type":"Checkbox","Value":true},"DepthOfFieldStrength":{"Type":"Slider","Value":60},
            "Info":{"Type":"Label","Value":"ignore"},"Incomplete":{}}
            """);
        var content = new ScreenSaverContent(new StartArgsWeb { RuntimeType = "RImage", FilePath = CreateFile("image.jpg"), WpEffectFilePathUsing = config });
        var scripts = content.ReadEffectScripts().ToArray();
        CollectionAssert.Contains(scripts, "propertyListener(\"Atmosphere\",\"8\");");
        CollectionAssert.Contains(scripts, "propertyListener(\"Brightness\",\"1.25\");");
        CollectionAssert.Contains(scripts, "startParallax();");
        CollectionAssert.Contains(scripts, "propertyListener(\"ParallaxAutoDrift\",false);");
        CollectionAssert.Contains(scripts, "propertyListener(\"DepthOfField\",true);");
        CollectionAssert.Contains(scripts, "propertyListener(\"DepthOfFieldStrength\",\"60\");");
        CollectionAssert.Contains(scripts, "propertyListener(\"Saturation\",\"1\");");
        Assert.HasCount(1, scripts.Where(script => script.StartsWith("propertyListener(\"Brightness\",")));
        Assert.IsFalse(scripts.Any(script => script.Contains("Info") || script.Contains("Incomplete")));
        Assert.AreEqual("f(null,\"quoted\\u0022path\");", ScreenSaverContent.Script("f", null, "quoted\"path"));
    }

    [TestMethod]
    [DataRow("RImage")]
    [DataRow("RVideo")]
    [DataRow("RWeb")]
    [DataRow("RImage3D")]
    public void MusicReactive_UsesWallpaperChoice_AndResetsForDefaultsAndOldConfigs(string runtime) {
        string config = CreateFile("music.json", """{"AtmosphereMusicReactive":{"Type":"CheckBox","Value":true}}""");
        var content = new ScreenSaverContent(new StartArgsWeb {
            RuntimeType = runtime, FilePath = CreateFile("image.png"), DepthFilePath = CreateFile("depth.png"), WpEffectFilePathUsing = config,
        });
        CollectionAssert.Contains(content.ReadEffectScripts().ToArray(), "propertyListener(\"AtmosphereMusicReactive\",true);");
        Assert.IsTrue(content.IsMusicReactiveEnabled);

        CollectionAssert.Contains(content.ReadEffectScripts(defaultsOnly: true).ToArray(), "propertyListener(\"AtmosphereMusicReactive\",false);");
        Assert.IsFalse(content.IsMusicReactiveEnabled);
        File.WriteAllText(config, "{}");
        content.ReadEffectScripts().ToArray();
        Assert.IsFalse(content.IsMusicReactiveEnabled);
        Assert.IsFalse(content.IsAudioEnabled);
        File.WriteAllText(config, """{"SpectrumEnabled":{"Type":"CheckBox","Value":true}}""");
        CollectionAssert.Contains(content.ReadEffectScripts().ToArray(), "propertyListener(\"SpectrumEnabled\",true);");
        Assert.IsTrue(content.IsAudioEnabled, "Spectrum alone must enable the shared subscription");
        Assert.IsFalse(content.IsMusicReactiveEnabled);
        content.ReadEffectScripts(defaultsOnly: true).ToArray();
        Assert.IsFalse(content.IsAudioEnabled);
    }

    [TestMethod]
    public void UnavailableEffect_UsesSharedDefaultsWithoutRetainingPreviousWallpaperValues() {
        var content = new ScreenSaverContent(new StartArgsWeb {
            RuntimeType = "RVideo", FilePath = CreateFile("video.mp4"), WpEffectFilePathUsing = CreateFile("invalid.json", "broken"),
        });
        Assert.Throws<JsonException>(() => content.ReadEffectScripts().ToArray());
        var defaults = content.ReadEffectScripts(defaultsOnly: true).ToArray();
        CollectionAssert.Contains(defaults, "propertyListener(\"Speed\",\"1\");");
        CollectionAssert.Contains(defaults, "propertyListener(\"Atmosphere\",\"0\");");
        CollectionAssert.Contains(defaults, "propertyListener(\"Brightness\",\"1\");");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ContentReceipt_RequiresHostOriginAndMatchingId_AndPropagatesOutcome(bool success) {
        var request = new WallpaperUpdateRequest();
        string host = "https://screensaver.localhost/default.html";
        string Receipt(string id, object success) => JsonSerializer.Serialize(new { type = "wallpaperUpdate", requestId = id, success });
        Task<bool> waiting = request.WaitAsync(CancellationToken.None);
        Assert.IsFalse(ScreenSaverContent.TryCompleteLoad(request, "https://wallpaper.localhost/index.html", host, Receipt(request.Id, true)));
        Assert.IsFalse(ScreenSaverContent.TryCompleteLoad(request, host, host, Receipt("old-id", true)));
        Assert.IsFalse(ScreenSaverContent.TryCompleteLoad(request, host, host, Receipt(request.Id, "true")));
        Assert.IsFalse(ScreenSaverContent.TryCompleteLoad(request, host, host, "not-json"));
        Assert.IsFalse(waiting.IsCompleted);
        Assert.IsTrue(ScreenSaverContent.TryCompleteLoad(request, host, host, Receipt(request.Id, success)));
        Assert.AreEqual(success, await waiting);
        Assert.IsFalse(ScreenSaverContent.TryCompleteLoad(request, host, host, Receipt(request.Id, !success)));
    }

    private string CreateFile(string relative, string contents = "fixture") {
        string path = Path.Combine(_folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "vp-screensaver-" + Guid.NewGuid().ToString("N"));
}
