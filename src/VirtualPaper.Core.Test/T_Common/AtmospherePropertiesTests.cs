using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.PlayerWeb;

namespace VirtualPaper.Core.Test.T_Common {
    [TestClass]
    public class AtmospherePropertiesTests {
        [TestMethod]
        public void OldConfig_AddsOnlyMissingFields_AndPreservesUserSettings() {
            var properties = JsonNode.Parse("""{"Brightness":{"Value":1.4},"Custom":{"Value":"keep"}}""")!.AsObject();
            var brightness = properties["Brightness"];
            AtmosphereProperties.EnsureAtmosphereProperties(properties);
            Assert.AreSame(brightness, properties["Brightness"]);
            Assert.AreEqual("keep", properties["Custom"]!["Value"]!.GetValue<string>());
            Assert.AreEqual(0, properties["Atmosphere"]!["Value"]!.GetValue<int>());
            Assert.AreEqual(50, properties["AtmosphereIntensity"]!["Value"]!.GetValue<int>());
            Assert.AreEqual(0, properties["AtmosphereStyle"]!["Value"]!.GetValue<int>());
            Assert.IsFalse(properties["AtmosphereMusicReactive"]!["Value"]!.GetValue<bool>());
            Assert.AreEqual(0, properties["AtmosphereStyle"]!["Items"]!.AsArray().Count);
            properties["Atmosphere"]!["Value"] = 3;
            properties["AtmosphereIntensity"]!["Value"] = 72;
            properties["AtmosphereStyle"]!["Value"] = 1;
            var saved = JsonNode.Parse(properties.ToJsonString())!.AsObject();
            AtmosphereProperties.EnsureAtmosphereProperties(saved);
            Assert.AreEqual(3, saved["Atmosphere"]!["Value"]!.GetValue<int>());
            Assert.AreEqual(72, saved["AtmosphereIntensity"]!["Value"]!.GetValue<int>());
            Assert.AreEqual(1, saved["AtmosphereStyle"]!["Value"]!.GetValue<int>());
            Assert.AreEqual("BlueFireflies", saved["AtmosphereStyle"]!["Items"]![1]!.GetValue<string>());
            Assert.AreEqual(6, saved.Count);
        }

        [TestMethod]
        public void ExistingDropdowns_GainNewEffects_WithoutResettingSelection() {
            var properties = JsonNode.Parse("""{"Atmosphere":{"Type":"Dropdown","Value":2,"Max":4,"Items":["None","Stardust","Snow","Fireflies","Meteor"]}}""")!.AsObject();
            AtmosphereProperties.EnsureAtmosphereProperties(properties);
            Assert.AreEqual(2, properties["Atmosphere"]!["Value"]!.GetValue<int>());
            Assert.AreEqual(9, properties["Atmosphere"]!["Max"]!.GetValue<int>());
            Assert.AreEqual(10, properties["Atmosphere"]!["Items"]!.AsArray().Count);
            Assert.AreEqual("Snowflakes", properties["AtmosphereStyle"]!["Items"]![1]!.GetValue<string>());
            properties["AtmosphereStyle"]!["Value"] = 1;
            properties["Atmosphere"]!["Value"] = (int)AtmosphereEffect.Petals;
            AtmosphereProperties.UpdateStyleItems(properties);
            Assert.AreEqual("RosePetals", properties["AtmosphereStyle"]!["Items"]![1]!.GetValue<string>());
            Assert.AreEqual(1, properties["AtmosphereStyle"]!["Value"]!.GetValue<int>());
            properties["Atmosphere"]!["Value"] = (int)AtmosphereEffect.None;
            AtmosphereProperties.UpdateStyleItems(properties);
            Assert.AreEqual(0, properties["AtmosphereStyle"]!["Items"]!.AsArray().Count);
            Assert.AreEqual(1, properties["AtmosphereStyle"]!["Value"]!.GetValue<int>());
        }

        [TestMethod]
        public void AllWallpaperTypes_SerializeAndAcceptAtmosphereProperties() {
            UniverseCostumise[] types = [new PictureAndGifCostumise(), new VideoCostumize(), new Picture3DCostumize(), new WebCostumize()];
            foreach (var properties in types) {
                Assert.AreEqual((int)AtmosphereEffect.None, properties.Atmosphere.Value);
                properties.ModifyPropertyValue("Atmosphere", (int)AtmosphereEffect.Meteor);
                properties.ModifyPropertyValue("AtmosphereIntensity", 80);
                properties.ModifyPropertyValue("AtmosphereStyle", 1);
                var saved = JsonNode.Parse(JsonSerializer.Serialize(properties, properties.GetType()))!;
                Assert.AreEqual(4, saved["Atmosphere"]!["Value"]!.GetValue<int>());
                Assert.AreEqual(80, saved["AtmosphereIntensity"]!["Value"]!.GetValue<int>());
                Assert.AreEqual("Dropdown", saved["Atmosphere"]!["Type"]!.GetValue<string>());
                Assert.AreEqual(1, saved["AtmosphereStyle"]!["Value"]!.GetValue<int>());
                foreach (var effect in Enum.GetValues<AtmosphereEffect>()) properties.ModifyPropertyValue("Atmosphere", (int)effect);
                Assert.Throws<ArgumentOutOfRangeException>(() => properties.ModifyPropertyValue("Atmosphere", 999));
                Assert.Throws<ArgumentOutOfRangeException>(() => properties.ModifyPropertyValue("AtmosphereStyle", 2));
                Assert.Throws<ArgumentOutOfRangeException>(() => properties.ModifyPropertyValue("AtmosphereIntensity", 101));
            }
        }

        [TestMethod]
        [DataRow(RuntimeType.RImage)]
        [DataRow(RuntimeType.RVideo)]
        [DataRow(RuntimeType.RWeb)]
        [DataRow(RuntimeType.RImage3D)]
        public void MusicReactive_PreservesExplicitChoiceInConfigsAndPresets(RuntimeType runtime) {
            var properties = EffectPresets.Defaults(runtime);
            Assert.IsFalse(properties["AtmosphereMusicReactive"]!["Value"]!.GetValue<bool>());
            properties["Atmosphere"]!["Value"] = (int)AtmosphereEffect.Bokeh;
            properties["AtmosphereIntensity"]!["Value"] = 37;
            properties["AtmosphereMusicReactive"]!["Value"] = true;
            var saved = JsonNode.Parse(properties.ToJsonString())!.AsObject();
            AtmosphereProperties.EnsureAtmosphereProperties(saved);
            Assert.IsTrue(saved["AtmosphereMusicReactive"]!["Value"]!.GetValue<bool>());
            var preset = EffectPresets.Capture("Music", runtime, saved);
            var restored = EffectPresets.Apply(EffectPresets.Defaults(runtime), preset, runtime);
            Assert.IsTrue(restored["AtmosphereMusicReactive"]!["Value"]!.GetValue<bool>());
            Assert.AreEqual(37, restored["AtmosphereIntensity"]!["Value"]!.GetValue<int>());
        }

        [TestMethod]
        [DataRow(0, "None")]
        [DataRow(1, "Stardust")]
        [DataRow(2, "Snow")]
        [DataRow(3, "Fireflies")]
        [DataRow(4, "Meteor")]
        [DataRow(5, "Rain")]
        [DataRow(6, "Petals")]
        [DataRow(7, "Bokeh")]
        public void NewDropdownChoices_PreserveEveryExistingEffectIndex(int value, string name) {
            var properties = JsonNode.Parse("""{"Atmosphere":{"Value":0,"Max":7,"Items":["old"]},"AtmosphereStyle":{"Value":1},"AtmosphereIntensity":{"Value":72}}""")!.AsObject();
            properties["Atmosphere"]!["Value"] = value;
            AtmosphereProperties.EnsureAtmosphereProperties(properties);
            Assert.AreEqual(value, properties["Atmosphere"]!["Value"]!.GetValue<int>());
            Assert.AreEqual(name, properties["Atmosphere"]!["Items"]![value]!.GetValue<string>());
            Assert.AreEqual(name, ((AtmosphereEffect)value).ToString());
            Assert.AreEqual(1, properties["AtmosphereStyle"]!["Value"]!.GetValue<int>());
            Assert.AreEqual(72, properties["AtmosphereIntensity"]!["Value"]!.GetValue<int>());
        }

        [TestMethod]
        [DataRow(AtmosphereEffect.Fog, 8, "LightMist", "CoolMist")]
        [DataRow(AtmosphereEffect.LightShafts, 9, "MorningLight", "Moonlight")]
        public void NewEffects_SurviveConfigAndPresetRoundTripsForEveryRuntime(AtmosphereEffect effect, int value, string firstStyle, string secondStyle) {
            foreach (var runtime in new[] { RuntimeType.RImage, RuntimeType.RVideo, RuntimeType.RWeb, RuntimeType.RImage3D }) {
                foreach (int style in new[] { 0, 1 }) {
                    var properties = EffectPresets.Defaults(runtime);
                    properties["Atmosphere"]!["Value"] = value;
                    properties["AtmosphereStyle"]!["Value"] = style;
                    properties["AtmosphereIntensity"]!["Value"] = 37;
                    var saved = JsonNode.Parse(properties.ToJsonString())!.AsObject();
                    AtmosphereProperties.EnsureAtmosphereProperties(saved);
                    CollectionAssert.AreEqual(new[] { firstStyle, secondStyle },
                        saved["AtmosphereStyle"]!["Items"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray());
                    var preset = EffectPresets.Capture("New atmosphere", runtime, saved);
                    var restored = EffectPresets.Apply(EffectPresets.Defaults(runtime), preset, runtime);
                    Assert.AreEqual((int)effect, restored["Atmosphere"]!["Value"]!.GetValue<int>());
                    Assert.AreEqual(style, restored["AtmosphereStyle"]!["Value"]!.GetValue<int>());
                    Assert.AreEqual(37, restored["AtmosphereIntensity"]!["Value"]!.GetValue<int>());
                }
            }
        }
    }
}
