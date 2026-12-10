using System.Text.Json.Nodes;

namespace VirtualPaper.Common.Runtime.PlayerWeb;

public readonly record struct WallpaperEffectProperty(string Name, string Value, bool IsCheckbox);

/// <summary>两个独立效果共用音频订阅，关闭其中一个不能中断另一个</summary>
public readonly record struct WallpaperAudioOptions(bool ReactToMusic = false, bool SpectrumEnabled = false) {
    public bool IsEnabled => ReactToMusic || SpectrumEnabled;
    public WallpaperAudioOptions With(string name, bool value) => name switch {
        nameof(UniverseCostumise.AtmosphereMusicReactive) => this with { ReactToMusic = value },
        nameof(UniverseCostumise.SpectrumEnabled) => this with { SpectrumEnabled = value },
        _ => this
    };
}

/// <summary>桌面播放器和屏保共用默认参数及配置解析，读取过程不修改配置文件</summary>
public static class WallpaperEffectProperties {
    public static IReadOnlyList<WallpaperEffectProperty> Defaults(RuntimeType type) => Read(EffectPresets.Defaults(type)).ToArray();

    public static IReadOnlyList<WallpaperEffectProperty> Load(RuntimeType type, string? filePath) {
        var properties = Read(EffectPresets.Defaults(type)).ToDictionary(property => property.Name, StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(filePath)) {
            using var stream = File.OpenRead(filePath);
            var saved = JsonNode.Parse(stream) as JsonObject ?? throw new InvalidDataException("Wallpaper effect configuration must be an object.");
            AtmosphereProperties.EnsureAtmosphereProperties(saved);
            // 已保存的值覆盖默认值；旧配置缺少的字段仍采用当前默认值，Web 自定义字段也予以保留
            foreach (var property in Read(saved)) properties[property.Name] = property;
        }
        return properties.Values.ToArray();
    }

    private static IEnumerable<WallpaperEffectProperty> Read(JsonObject properties) {
        foreach (var (name, node) in properties) {
            if (node is not JsonObject property || property["Type"] is not JsonValue type || property["Value"] is not JsonValue value) continue;
            switch (type.GetValue<string>().ToLowerInvariant()) {
                case "slider": case "dropdown": case "color": case "textbox":
                    yield return new(name, value.ToString(), false);
                    break;
                case "checkbox":
                    yield return new(name, value.GetValue<bool>().ToString(), true);
                    break;
            }
        }
    }
}
