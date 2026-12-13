using System.Text.Json;
using System.Text.Json.Serialization;
using VirtualPaper.Common;

namespace VirtualPaper.Cores.WpControl.PlayModes;

/// <summary>布局仅保存模式快照，具体参数由对应模式及工厂解释</summary>
public sealed record WallpaperModeSnapshot {
    public int Version { get; init; } = 1;
    [JsonRequired] public PlaybackMode Mode { get; init; }
    [JsonRequired] public JsonElement Parameters { get; init; }
}

internal sealed record WallpaperLoopResumeState {
    [JsonRequired] public string GroupId { get; init; } = string.Empty;
    public string WallpaperUid { get; init; } = string.Empty;
    public int IntervalSeconds { get; init; } = Models.Cores.WallpaperLoopState.DefaultIntervalSeconds;
    public bool Random { get; init; }
    public bool Paused { get; init; }
}

[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(WallpaperModeSnapshot))]
[JsonSerializable(typeof(WallpaperLoopResumeState))]
internal partial class WallpaperModeSnapshotContext : JsonSerializerContext { }
