using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace VirtualPaper.Common.Runtime.PlayerWeb {
    public static class AtmosphereProperties {
        // Keep user values while adding missing fields and refreshing dropdown options.
        // The existing save/apply action persists them with the other settings.
        public static void EnsureAtmosphereProperties(JsonObject properties) {
            if (!properties.ContainsKey(nameof(UniverseCostumise.Atmosphere))) {
                properties[nameof(UniverseCostumise.Atmosphere)] = JsonSerializer.SerializeToNode(
                    new AtmospherePreset(), AtmospherePropertiesContext.Default.AtmospherePreset);
            }
            if (!properties.ContainsKey(nameof(UniverseCostumise.AtmosphereIntensity))) {
                properties[nameof(UniverseCostumise.AtmosphereIntensity)] = JsonSerializer.SerializeToNode(
                    new AtmosphereIntensity(), AtmospherePropertiesContext.Default.AtmosphereIntensity);
            }
            if (!properties.ContainsKey(nameof(UniverseCostumise.AtmosphereStyle))) {
                properties[nameof(UniverseCostumise.AtmosphereStyle)] = JsonSerializer.SerializeToNode(
                    new AtmosphereStyleProperty(), AtmospherePropertiesContext.Default.AtmosphereStyleProperty);
            }
            if (!properties.ContainsKey(nameof(UniverseCostumise.AtmosphereMusicReactive))) {
                properties[nameof(UniverseCostumise.AtmosphereMusicReactive)] = JsonSerializer.SerializeToNode(
                    new AtmosphereMusicReactive(), AtmospherePropertiesContext.Default.AtmosphereMusicReactive);
            }
            properties.TryAdd(nameof(UniverseCostumise.SpectrumPosition), JsonSerializer.SerializeToNode(
                new SpectrumPositionProperty(), AtmospherePropertiesContext.Default.SpectrumPositionProperty));
            properties.TryAdd(nameof(UniverseCostumise.SpectrumSize), JsonSerializer.SerializeToNode(
                new SpectrumSizeProperty(), AtmospherePropertiesContext.Default.SpectrumSizeProperty));
            var colorDefaults = JsonSerializer.SerializeToNode(new SpectrumColorProperty(), AtmospherePropertiesContext.Default.SpectrumColorProperty)!;
            properties.TryAdd(nameof(UniverseCostumise.SpectrumColor), colorDefaults);
            // 已保存的配置也可选择新配色，保留原 Value 与既有选项编号
            if (properties[nameof(UniverseCostumise.SpectrumColor)] is JsonObject color) {
                color["Max"] = colorDefaults["Max"]!.DeepClone();
                color["Items"] = colorDefaults["Items"]!.DeepClone();
            }
            properties.TryAdd(nameof(UniverseCostumise.SpectrumSensitivity), JsonSerializer.SerializeToNode(
                new SpectrumSensitivityProperty(), AtmospherePropertiesContext.Default.SpectrumSensitivityProperty));
            properties.TryAdd(nameof(UniverseCostumise.SpectrumEnabled), JsonSerializer.SerializeToNode(
                new SpectrumEnabledProperty(), AtmospherePropertiesContext.Default.SpectrumEnabledProperty));
            var spectrumStyleDefaults = JsonSerializer.SerializeToNode(new SpectrumStyleProperty(), AtmospherePropertiesContext.Default.SpectrumStyleProperty)!;
            properties.TryAdd(nameof(UniverseCostumise.SpectrumStyle), spectrumStyleDefaults);
            // 新样式追加在原编号之后，旧配置刷新选项时保留当前选择
            if (properties[nameof(UniverseCostumise.SpectrumStyle)] is JsonObject spectrumStyle) {
                spectrumStyle["Max"] = spectrumStyleDefaults["Max"]!.DeepClone();
                spectrumStyle["Items"] = spectrumStyleDefaults["Items"]!.DeepClone();
            }
            properties.TryAdd(nameof(UniverseCostumise.SpectrumIntensity), JsonSerializer.SerializeToNode(
                new SpectrumIntensityProperty(), AtmospherePropertiesContext.Default.SpectrumIntensityProperty));
            MigrateLegacySpectrum(properties);
            // Refresh our dropdown metadata so saved configs can select newly added effects.
            var defaults = JsonSerializer.SerializeToNode(new AtmospherePreset(), AtmospherePropertiesContext.Default.AtmospherePreset)!;
            properties[nameof(UniverseCostumise.Atmosphere)]!["Items"] = defaults["Items"]!.DeepClone();
            properties[nameof(UniverseCostumise.Atmosphere)]!["Max"] = (int)AtmosphereEffect.LightShafts;
            UpdateStyleItems(properties);
        }

        public static void UpdateStyleItems(JsonObject properties) {
            int.TryParse(properties[nameof(UniverseCostumise.Atmosphere)]?["Value"]?.ToString(), out var effect);
            var items = new JsonArray();
            foreach (var item in AtmosphereStyleProperty.GetItems((AtmosphereEffect)effect)) items.Add(item);
            properties[nameof(UniverseCostumise.AtmosphereStyle)]!["Items"] = items;
        }

        public static bool IsSpectrumProperty(string name) => name is nameof(UniverseCostumise.SpectrumPosition)
            or nameof(UniverseCostumise.SpectrumSize) or nameof(UniverseCostumise.SpectrumColor) or nameof(UniverseCostumise.SpectrumSensitivity)
            or nameof(UniverseCostumise.SpectrumEnabled) or nameof(UniverseCostumise.SpectrumStyle) or nameof(UniverseCostumise.SpectrumIntensity);

        private static void MigrateLegacySpectrum(JsonObject properties) {
            if (!int.TryParse(properties[nameof(UniverseCostumise.Atmosphere)]?["Value"]?.ToString(), out int effect)
                || effect != (int)AtmosphereEffect.Spectrum) return;
            // 旧的单选频谱移到独立图层；沿用原开关，不能借迁移打开用户未启用的音频响应
            properties[nameof(UniverseCostumise.SpectrumEnabled)]!["Value"] = properties[nameof(UniverseCostumise.AtmosphereMusicReactive)]!["Value"]!.DeepClone();
            properties[nameof(UniverseCostumise.SpectrumStyle)]!["Value"] = properties[nameof(UniverseCostumise.AtmosphereStyle)]!["Value"]!.DeepClone();
            properties[nameof(UniverseCostumise.SpectrumIntensity)]!["Value"] = properties[nameof(UniverseCostumise.AtmosphereIntensity)]!["Value"]!.DeepClone();
            properties[nameof(UniverseCostumise.Atmosphere)]!["Value"] = (int)AtmosphereEffect.None;
            properties[nameof(UniverseCostumise.AtmosphereStyle)]!["Value"] = 0;
            properties[nameof(UniverseCostumise.AtmosphereMusicReactive)]!["Value"] = false;
        }
    }

    [JsonSerializable(typeof(AtmospherePreset))]
    [JsonSerializable(typeof(AtmosphereIntensity))]
    [JsonSerializable(typeof(AtmosphereStyleProperty))]
    [JsonSerializable(typeof(AtmosphereMusicReactive))]
    [JsonSerializable(typeof(SpectrumPositionProperty))]
    [JsonSerializable(typeof(SpectrumSizeProperty))]
    [JsonSerializable(typeof(SpectrumColorProperty))]
    [JsonSerializable(typeof(SpectrumSensitivityProperty))]
    [JsonSerializable(typeof(SpectrumEnabledProperty))]
    [JsonSerializable(typeof(SpectrumStyleProperty))]
    [JsonSerializable(typeof(SpectrumIntensityProperty))]
    internal partial class AtmospherePropertiesContext : JsonSerializerContext { }
}
