using System.Text.Json;
using Google.Protobuf;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Utils.Storage;
using VirtualPaper.DataAssistor;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores;

namespace VirtualPaper.Core.Test.T_Common;

[TestClass]
public class WallpaperTransitionTests {
    [TestMethod]
    [DataRow(-1, 0)]
    [DataRow(0, 0)]
    [DataRow(1750, 1750)]
    [DataRow(100000, 5000)]
    public void Normalization_ClampsDuration_AndRejectsUnknownEffects(int duration, int expected) {
        var options = new WallpaperTransitionOptions {
            Effect = (WallpaperTransitionEffect)99, DurationMs = duration, Easing = (WallpaperTransitionEasing)(-1),
        }.Normalize();
        Assert.AreEqual(WallpaperTransitionEffect.Fade, options.Effect);
        Assert.AreEqual(WallpaperTransitionEasing.EaseInOut, options.Easing);
        Assert.AreEqual(expected, options.DurationMs);
    }

    [TestMethod]
    public void Settings_OlderOrNullFields_DefaultToFade_AndRoundTripNewOptions() {
        foreach (string json in new[] { "{}", "{\"WallpaperTransition\":null}" }) {
            var old = JsonSerializer.Deserialize(json, SettingsContext.Default.Settings)!;
            Assert.AreEqual(new WallpaperTransitionOptions(), old.WallpaperTransition);
        }
        var settings = new Settings { WallpaperTransition = new() {
            Effect = WallpaperTransitionEffect.Slide, DurationMs = 1250, Easing = WallpaperTransitionEasing.EaseOut,
        } };
        string saved = JsonSerializer.Serialize(settings, SettingsContext.Default.Settings);
        var restored = JsonSerializer.Deserialize(saved, SettingsContext.Default.Settings)!;
        Assert.AreEqual(settings.WallpaperTransition, restored.WallpaperTransition);
        var malformed = JsonSerializer.Deserialize("{\"WallpaperTransition\":{\"effect\":99,\"durationMs\":-10,\"easing\":99}}", SettingsContext.Default.Settings)!;
        Assert.AreEqual(new WallpaperTransitionOptions { DurationMs = 0 }, malformed.WallpaperTransition);
    }

    [TestMethod]
    public void Settings_ProductionStoragePreservesEnumNames_AndCanBeReadForPlayerArguments() {
        string path = Path.Combine(Path.GetTempPath(), "vp-transition-" + Guid.NewGuid().ToString("N") + ".json");
        var settings = new Settings { WallpaperTransition = new() {
            Effect = WallpaperTransitionEffect.Slide, DurationMs = 1500, Easing = WallpaperTransitionEasing.Linear,
        } };
        try {
            JsonSaver.Save(path, settings, SettingsContext.Default);
            using var saved = JsonDocument.Parse(File.ReadAllText(path));
            Assert.AreEqual("Slide", saved.RootElement.GetProperty("WallpaperTransition").GetProperty("effect").GetString());
            var restored = JsonSaver.Load<Settings>(path, SettingsContext.Default);
            Assert.AreEqual(settings.WallpaperTransition, restored.WallpaperTransition);
            var arguments = new StartArgsWeb { Transition = restored.WallpaperTransition };
            using var playerJson = JsonDocument.Parse(JsonSerializer.Serialize(arguments, StartArgsWebContext.Default.StartArgsWeb));
            Assert.AreEqual(2, playerJson.RootElement.GetProperty("transition").GetProperty("effect").GetInt32());
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void Rpc_AllOptionsSurviveTheWire_AndAbsentMessagesUseDefaults() {
        foreach (var effect in Enum.GetValues<WallpaperTransitionEffect>()) {
            foreach (var easing in Enum.GetValues<WallpaperTransitionEasing>()) {
                var options = new WallpaperTransitionOptions { Effect = effect, DurationMs = 2300, Easing = easing };
                var wire = DataAssist.WallpaperTransitionToGrpc(options);
                var restored = Grpc_WallpaperTransition.Parser.ParseFrom(wire.ToByteArray());
                Assert.AreEqual(options, DataAssist.GrpcToWallpaperTransition(restored));
            }
        }
        Assert.AreEqual(new WallpaperTransitionOptions(), DataAssist.GrpcToWallpaperTransition(null));
        Assert.AreEqual(new WallpaperTransitionOptions(), DataAssist.GrpcToWallpaperTransition(DataAssist.WallpaperTransitionToGrpc(null)));
        Assert.AreEqual(new WallpaperTransitionOptions { DurationMs = 5000 },
            DataAssist.GrpcToWallpaperTransition(new() { Effect = 99, DurationMs = 10000, Easing = -1 }));
    }
}
