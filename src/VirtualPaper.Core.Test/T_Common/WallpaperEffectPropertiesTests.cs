using System.Text.Json;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.PlayerWeb;

namespace VirtualPaper.Core.Test.T_Common;

[TestClass]
public class WallpaperEffectPropertiesTests {
    [TestCleanup]
    public void Cleanup() { if (File.Exists(_path)) File.Delete(_path); }

    [TestMethod]
    [DataRow(RuntimeType.RImage)]
    [DataRow(RuntimeType.RVideo)]
    [DataRow(RuntimeType.RImage3D)]
    [DataRow(RuntimeType.RWeb)]
    public void Defaults_UseExistingModelAndIncludeEveryPlayableProperty(RuntimeType type) {
        var schema = EffectPresets.Defaults(type);
        var actual = WallpaperEffectProperties.Load(type, null).ToDictionary(property => property.Name);
        Assert.HasCount(schema.Count, actual);
        foreach (var (name, node) in schema) {
            bool checkbox = node!["Type"]!.ToString().Equals("Checkbox", StringComparison.OrdinalIgnoreCase);
            Assert.AreEqual(checkbox, actual[name].IsCheckbox, name);
            if (checkbox) Assert.AreEqual(node["Value"]!.GetValue<bool>(), bool.Parse(actual[name].Value), name);
            else Assert.AreEqual(node["Value"]!.ToString(), actual[name].Value, name);
        }
    }

    [TestMethod]
    public void Load_PreservesSavedAndCustomValues_FillsMissingDefaults_WithoutWriting() {
        const string json = """
            {"Brightness":{"Type":"Slider","Value":1.25},"Scaling":{},
             "Parallax":{"Type":"Checkbox","Value":true},
             "customText":{"Type":"TextBox","Value":"quoted \"value\""},
             "customColor":{"Type":"Color","Value":"#abc123"},
             "Info":{"Type":"Label","Value":"ignore"},"Action":{"Type":"Button","Value":"ignore"}}
            """;
        File.WriteAllText(_path, json);
        var actual = WallpaperEffectProperties.Load(RuntimeType.RImage, _path).ToDictionary(property => property.Name);
        Assert.AreEqual("1.25", actual["Brightness"].Value);
        Assert.AreEqual("quoted \"value\"", actual["customText"].Value);
        Assert.AreEqual("#abc123", actual["customColor"].Value);
        Assert.IsTrue(bool.Parse(actual["Parallax"].Value));
        Assert.AreEqual(EffectPresets.Defaults(RuntimeType.RImage)["Scaling"]!["Value"]!.ToString(), actual["Scaling"].Value);
        Assert.IsTrue(actual.ContainsKey("AtmosphereIntensity"));
        Assert.IsFalse(actual.ContainsKey("Info"));
        Assert.IsFalse(actual.ContainsKey("Action"));
        Assert.AreEqual(json, File.ReadAllText(_path));
    }

    [TestMethod]
    [DataRow("not-json")]
    [DataRow("null")]
    [DataRow("[]")]
    [DataRow("{\"Parallax\":{\"Type\":\"Checkbox\",\"Value\":\"invalid\"}}")]
    public void InvalidConfiguration_IsReportedInsteadOfReturningPartialValues(string json) {
        File.WriteAllText(_path, json);
        if (json == "not-json") Assert.Throws<JsonException>(() => WallpaperEffectProperties.Load(RuntimeType.RImage, _path));
        else if (json.StartsWith('{')) Assert.ThrowsExactly<InvalidOperationException>(() => WallpaperEffectProperties.Load(RuntimeType.RImage, _path));
        else Assert.ThrowsExactly<InvalidDataException>(() => WallpaperEffectProperties.Load(RuntimeType.RImage, _path));
    }

    [TestMethod]
    public void MissingFile_IsReported_AndDefaultsRemainIndependentBetweenLoads() {
        Assert.ThrowsExactly<FileNotFoundException>(() => WallpaperEffectProperties.Load(RuntimeType.RVideo, _path));
        File.WriteAllText(_path, """{"Speed":{"Type":"Slider","Value":2}}""");
        Assert.AreEqual("2", WallpaperEffectProperties.Load(RuntimeType.RVideo, _path).Single(property => property.Name == "Speed").Value);
        Assert.AreEqual("1", WallpaperEffectProperties.Load(RuntimeType.RVideo, null).Single(property => property.Name == "Speed").Value);
    }

    [TestMethod]
    public void DepthOfField_OldFileKeepsEffectOff_AndSavedFocusLoadsWithoutChangingTheFile() {
        const string old = """{"Parallax":{"Type":"Checkbox","Value":false}}""";
        File.WriteAllText(_path, old);
        var values = WallpaperEffectProperties.Load(RuntimeType.RImage3D, _path).ToDictionary(property => property.Name);
        Assert.IsFalse(bool.Parse(values["DepthOfField"].Value));
        Assert.AreEqual("40", values["DepthOfFieldStrength"].Value);
        Assert.AreEqual(old, File.ReadAllText(_path));
        const string saved = """
            {"DepthOfField":{"Type":"Checkbox","Value":true},"DepthOfFieldStrength":{"Type":"Slider","Value":65},
             "DepthOfFieldFocus":{"Type":"Slider","Value":0},"DepthOfFieldRange":{"Type":"Slider","Value":100}}
            """;
        File.WriteAllText(_path, saved);
        values = WallpaperEffectProperties.Load(RuntimeType.RImage3D, _path).ToDictionary(property => property.Name);
        Assert.IsTrue(values["DepthOfField"].IsCheckbox);
        Assert.IsTrue(bool.Parse(values["DepthOfField"].Value));
        Assert.AreEqual("65", values["DepthOfFieldStrength"].Value);
        Assert.AreEqual("0", values["DepthOfFieldFocus"].Value);
        Assert.AreEqual("100", values["DepthOfFieldRange"].Value);
        Assert.AreEqual(saved, File.ReadAllText(_path));
    }

    [TestMethod]
    [DataRow("ru-RU")]
    [DataRow("de-DE")]
    public void NumericValues_UseJavaScriptDecimalFormatAcrossCultures(string culture) {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(culture);
            File.WriteAllText(_path, """{"Speed":{"Type":"Slider","Value":1.25}}""");
            var values = WallpaperEffectProperties.Load(RuntimeType.RVideo, _path).ToDictionary(property => property.Name);
            Assert.AreEqual("1.25", values["Speed"].Value);
            Assert.AreEqual("0.8", values["Volume"].Value);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    private readonly string _path = Path.Combine(Path.GetTempPath(), "vp-effect-properties-" + Guid.NewGuid().ToString("N") + ".json");
}
