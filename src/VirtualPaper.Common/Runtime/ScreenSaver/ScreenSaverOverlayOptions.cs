using System.Text.Json.Serialization;

namespace VirtualPaper.Common.Runtime.ScreenSaver;

public sealed record ScreenSaverOverlayOptions {
    public bool ShowClock { get; init; }
    public bool ShowDate { get; init; }
    [JsonIgnore]
    public bool IsEnabled => ShowClock || ShowDate;
}
