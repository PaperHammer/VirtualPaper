using System.Text.Json;
using System.Text.Json.Serialization;

namespace VirtualPaper.Common.Runtime.WallpaperLoop;

/// <summary>Lists reference library identities, so relocating a library never rewrites its groups.</summary>
public sealed record WallpaperLoopGroup {
    [JsonRequired] public string Id { get; init; } = Guid.NewGuid().ToString("N");
    [JsonRequired] public string Name { get; init; } = "";
    [JsonRequired] public string[] WallpaperUids { get; init; } = [];
    // Disabled members retain their position and can be re-enabled without being added again.
    // Setters let the generated JSON reader retain initializer defaults for absent optional fields.
    public string[] DisabledWallpaperUids { get; set; } = [];
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

internal sealed class WallpaperLoopCatalog {
    [JsonRequired] public int Version { get; set; } = 1;
    [JsonRequired] public List<WallpaperLoopGroup> Groups { get; set; } = [];
    // Remember considered defaults so an explicitly deleted group does not reappear on startup.
    public string[] KnownDefaultGroupIds { get; set; } = [];
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

[JsonSerializable(typeof(WallpaperLoopCatalog))]
internal partial class WallpaperLoopContext : JsonSerializerContext { }
