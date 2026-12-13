using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using VirtualPaper.Common.Utils.Files;

namespace VirtualPaper.WpSettingsPanel.Utils {
    public record WallpaperOrganization {
        public bool Favorite { get; init; }
        public string[] Tags { get; init; } = [];

        internal static string[] NormalizeTags(IEnumerable<string> tags) => WallpaperTags.Normalize(tags);
    }

    public enum WallpaperTagUpdate { Replace, Add, Remove }

    internal class WallpaperLibraryState {
        public Dictionary<string, WallpaperOrganization> Items { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    [JsonSerializable(typeof(WallpaperLibraryState))]
    internal partial class WallpaperLibraryStateContext : JsonSerializerContext { }
}
