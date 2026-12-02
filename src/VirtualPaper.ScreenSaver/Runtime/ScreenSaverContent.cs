using System.IO;
using System.Text.Json;
using VirtualPaper.Common.Runtime.PlayerWeb;

namespace VirtualPaper.ScreenSaver.Runtime;

// 只组织共用播放器所需的本地资源和脚本，不再维护另一份播放网页
internal sealed class ScreenSaverContent {
    public ScreenSaverContent(StartArgsWeb data) {
        Data = data;
        PageName = data.RuntimeType switch {
            "RImage" or "RVideo" or "RWeb" => "default.html",
            "RImage3D" => "3d_depth_map.html",
            _ => throw new InvalidDataException("The wallpaper runtime is not supported by the screen saver."),
        };
        string file = RequireFile(data.FilePath);
        string root = string.IsNullOrWhiteSpace(data.WpBasicDataFilePath)
            ? Path.GetDirectoryName(file)!
            : Path.GetDirectoryName(Path.GetFullPath(data.WpBasicDataFilePath))!;
        Resource = WallpaperResourcePath.Create(root, file);
        if (data.RuntimeType == "RImage3D")
            DepthResource = WallpaperResourcePath.Create(root, RequireFile(data.DepthFilePath));
    }

    public StartArgsWeb Data { get; }
    public string PageName { get; }
    public WallpaperResourcePath Resource { get; }
    public WallpaperResourcePath? DepthResource { get; }

    public string LoadScript(string requestId) => DepthResource is { } depth
        ? Script("resourceLoad", Resource.Url, depth.Url, requestId)
        : Script("resourceLoad", Data.RuntimeType, Resource.Url, requestId, Data.Transition);

    public IEnumerable<string> ReadEffectScripts() {
        if (string.IsNullOrWhiteSpace(Data.WpEffectFilePathUsing)) yield break;
        using var document = JsonDocument.Parse(File.ReadAllText(Data.WpEffectFilePathUsing));
        foreach (var property in document.RootElement.EnumerateObject()) {
            if (!property.Value.TryGetProperty("Type", out var type) || !property.Value.TryGetProperty("Value", out var value)) continue;
            switch (type.GetString()?.ToLowerInvariant()) {
                case "slider": case "dropdown": case "color": case "textbox":
                    yield return Script("propertyListener", property.Name, value.ToString());
                    break;
                case "checkbox" when property.Name == "Parallax":
                    yield return Script(value.GetBoolean() ? "startParallax" : "stopParallax");
                    break;
                case "checkbox" when property.Name == "ParallaxAutoDrift":
                    yield return Script("propertyListener", property.Name, value.GetBoolean());
                    break;
            }
        }
    }

    internal static string Script(string function, params object?[] arguments) =>
        $"{function}({string.Join(",", arguments.Select(argument => JsonSerializer.Serialize(argument)))});";

    public static bool TryCompleteLoad(WallpaperUpdateRequest request, string source, string pageUrl, string json) {
        // Web 壁纸 iframe 不得伪造宿主页面的内容就绪回执
        if (source != pageUrl) return false;
        try {
            using var message = JsonDocument.Parse(json);
            var root = message.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
                && type.GetString() == "wallpaperUpdate" && root.TryGetProperty("requestId", out var id) && id.ValueKind == JsonValueKind.String
                && root.TryGetProperty("success", out var success) && success.ValueKind is JsonValueKind.True or JsonValueKind.False
                && request.Complete(id.GetString(), success.GetBoolean());
        }
        catch (JsonException) { return false; }
    }

    private static string RequireFile(string? path) {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new FileNotFoundException("Screen saver wallpaper content is missing.", path);
        return Path.GetFullPath(path);
    }
}
