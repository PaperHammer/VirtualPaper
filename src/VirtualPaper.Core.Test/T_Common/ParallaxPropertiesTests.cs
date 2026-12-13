using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Utils.Storage;

namespace VirtualPaper.Core.Test.T_Common {
    [TestClass]
    public class ParallaxPropertiesTests {
        [TestMethod]
        public void OldDepthConfig_AddsDefaults_AndPreservesSavedValues() {
            var properties = JsonNode.Parse("""{"Parallax":{"Value":true},"Custom":{"Value":"keep"}}""")!.AsObject();
            ParallaxProperties.EnsureDepthProperties(properties);
            Assert.IsTrue(properties["Parallax"]!["Value"]!.GetValue<bool>());
            Assert.AreEqual("keep", properties["Custom"]!["Value"]!.GetValue<string>());
            Assert.AreEqual(1, properties["ParallaxStrength"]!["Value"]!.GetValue<int>());
            Assert.IsFalse(properties["ParallaxAutoDrift"]!["Value"]!.GetValue<bool>());
            Assert.IsFalse(properties["DepthOfField"]!["Value"]!.GetValue<bool>());
            Assert.AreEqual(40, properties["DepthOfFieldStrength"]!["Value"]!.GetValue<int>());
            Assert.AreEqual(75, properties["DepthOfFieldFocus"]!["Value"]!.GetValue<int>());
            Assert.AreEqual(10, properties["DepthOfFieldRange"]!["Value"]!.GetValue<int>());
            properties["ParallaxStrength"]!["Value"] = 2;
            properties["ParallaxAutoDrift"]!["Value"] = true;
            var saved = JsonNode.Parse(properties.ToJsonString())!.AsObject();
            ParallaxProperties.EnsureDepthProperties(saved);
            Assert.AreEqual(2, saved["ParallaxStrength"]!["Value"]!.GetValue<int>());
            Assert.IsTrue(saved["ParallaxAutoDrift"]!["Value"]!.GetValue<bool>());
            Assert.AreEqual(8, saved.Count);
        }

        [TestMethod]
        public void DepthProperties_UseExistingUpdateAndSerialization_AndStayDepthOnly() {
            var properties = new Picture3DCostumize();
            Assert.AreEqual(1, properties.ParallaxStrength.Value);
            Assert.IsFalse(properties.ParallaxAutoDrift.Value);
            properties.ModifyPropertyValue("ParallaxStrength", 2);
            properties.ModifyPropertyValue("ParallaxAutoDrift", true);
            var saved = JsonNode.Parse(JsonSerializer.Serialize(properties, Picture3DCostumizeContext.Default.Picture3DCostumize))!;
            Assert.AreEqual(2, saved["ParallaxStrength"]!["Value"]!.GetValue<int>());
            Assert.IsTrue(saved["ParallaxAutoDrift"]!["Value"]!.GetValue<bool>());
            Assert.Throws<ArgumentOutOfRangeException>(() => properties.ModifyPropertyValue("ParallaxStrength", 3));
            UniverseCostumise[] otherTypes = [new PictureAndGifCostumise(), new VideoCostumize(), new WebCostumize()];
            foreach (var other in otherTypes) {
                Assert.Throws<ArgumentException>(() => other.ModifyPropertyValue("ParallaxAutoDrift", true));
                var json = JsonNode.Parse(JsonSerializer.Serialize(other, other.GetType()))!;
                Assert.IsNull(json["ParallaxStrength"]);
                Assert.IsNull(json["ParallaxAutoDrift"]);
            }
        }

        [TestMethod]
        public void DepthOfField_RoundTrips_PreservesExistingValues_AndStaysDepthOnly() {
            var properties = new Picture3DCostumize();
            Assert.IsFalse(properties.DepthOfField.Value);
            properties.ModifyPropertyValue(nameof(Picture3DCostumize.DepthOfField), true);
            properties.ModifyPropertyValue(nameof(Picture3DCostumize.DepthOfFieldStrength), 100);
            properties.ModifyPropertyValue(nameof(Picture3DCostumize.DepthOfFieldFocus), 0);
            properties.ModifyPropertyValue(nameof(Picture3DCostumize.DepthOfFieldRange), 25);
            var saved = JsonSerializer.SerializeToNode(properties, Picture3DCostumizeContext.Default.Picture3DCostumize)!.AsObject();
            string before = saved.ToJsonString();
            ParallaxProperties.EnsureDepthProperties(saved);
            Assert.AreEqual(before, saved.ToJsonString());
            var preset = EffectPresets.Capture("Depth focus", RuntimeType.RImage3D, saved);
            var loaded = EffectPresets.Apply(EffectPresets.Defaults(RuntimeType.RImage3D), preset, RuntimeType.RImage3D);
            Assert.IsTrue(loaded["DepthOfField"]!["Value"]!.GetValue<bool>());
            Assert.AreEqual(100, loaded["DepthOfFieldStrength"]!["Value"]!.GetValue<int>());
            Assert.AreEqual(0, loaded["DepthOfFieldFocus"]!["Value"]!.GetValue<int>());
            Assert.AreEqual(25, loaded["DepthOfFieldRange"]!["Value"]!.GetValue<int>());
            foreach (string name in new[] { nameof(Picture3DCostumize.DepthOfFieldStrength),
                nameof(Picture3DCostumize.DepthOfFieldFocus), nameof(Picture3DCostumize.DepthOfFieldRange) }) {
                Assert.Throws<ArgumentOutOfRangeException>(() => properties.ModifyPropertyValue(name, -1));
                Assert.Throws<ArgumentOutOfRangeException>(() => properties.ModifyPropertyValue(name, 101));
                foreach (var type in new[] { RuntimeType.RImage, RuntimeType.RVideo, RuntimeType.RWeb })
                    Assert.IsNull(EffectPresets.Defaults(type)[name]);
            }
        }

        [TestMethod]
        [DataRow(0, 1)]
        [DataRow(15, 15)]
        [DataRow(100, 30)]
        public void FocusRange_RefreshesSavedBounds_ClampsOnlyOutOfRangeValues(int value, int expected) {
            var properties = JsonNode.Parse("""{"DepthOfFieldRange":{"Type":"Slider","Min":0,"Max":100,"Value":0}}""")!.AsObject();
            properties["DepthOfFieldRange"]!["Value"] = value;
            ParallaxProperties.EnsureDepthProperties(properties);
            var range = properties["DepthOfFieldRange"]!;
            Assert.AreEqual(1, range["Min"]!.GetValue<int>());
            Assert.AreEqual(30, range["Max"]!.GetValue<int>());
            Assert.AreEqual(expected, range["Value"]!.GetValue<int>());
            // 复现效果面板的实际读取：刷新后的边界和被钳制的值是内存中的 Int32 节点
            Assert.AreEqual(1d, JsonNodeUtil.GetDouble(range["Min"]!));
            Assert.AreEqual(30d, JsonNodeUtil.GetDouble(range["Max"]!));
            Assert.AreEqual((double)expected, JsonNodeUtil.GetDouble(range["Value"]!));
            Assert.AreEqual("Effect_Help_DepthOfFieldRange", range["Help"]!.GetValue<string>());
            Assert.IsNull(properties[ParallaxProperties.DepthOfFieldGuide]);
            Assert.IsNull(properties[ParallaxProperties.DepthOfFieldGuideDragging]);
            var model = new Picture3DCostumize();
            Assert.Throws<ArgumentOutOfRangeException>(() => model.ModifyPropertyValue(nameof(Picture3DCostumize.DepthOfFieldRange), 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => model.ModifyPropertyValue(nameof(Picture3DCostumize.DepthOfFieldRange), 31));
        }
    }
}
