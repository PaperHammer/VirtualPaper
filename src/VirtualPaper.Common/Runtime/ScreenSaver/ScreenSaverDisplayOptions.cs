using System.Text.Json.Serialization;

namespace VirtualPaper.Common.Runtime.ScreenSaver;

public enum ScreenSaverDisplayMode { All, Selected }

public sealed record ScreenSaverDisplayOptions {
    public ScreenSaverDisplayMode Mode { get; init; }
    // 空 ID 表示主屏；断开时保留用户选择，仅在本次显示计划中回退
    public string MonitorDeviceId { get; init; } = string.Empty;
    public ScreenSaverDisplayOptions Normalize() => this with {
        Mode = Enum.IsDefined(Mode) ? Mode : ScreenSaverDisplayMode.All,
        MonitorDeviceId = MonitorDeviceId?.Trim() ?? string.Empty,
    };
}

// 边界使用 Core 提供的物理像素，不能按主屏 DPI 换算其他显示器的位置
public sealed record ScreenSaverDisplay {
    public string DeviceId { get; init; } = string.Empty;
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public bool IsPrimary { get; init; }
}

public sealed record ScreenSaverDisplayTarget(ScreenSaverDisplay Display, bool PlayContent);

public sealed record ScreenSaverDisplayLayout {
    public ScreenSaverDisplayOptions Options { get; init; } = new();
    public ScreenSaverOverlayOptions Overlay {
        get => _overlay;
        init => _overlay = value ?? new();
    }
    private ScreenSaverOverlayOptions _overlay = new();
    public string Language { get; init; } = SupportedLanguages.DefaultLanguage;
    public ScreenSaverDisplay[] Displays { get; init; } = [];

    public ScreenSaverDisplayTarget[] GetTargets() {
        var displays = (Displays ?? []).Where(display => display != null && !string.IsNullOrWhiteSpace(display.DeviceId)
            && display.Width > 0 && display.Height > 0)
            .DistinctBy(display => display.DeviceId, StringComparer.OrdinalIgnoreCase).ToArray();
        var options = (Options ?? new()).Normalize();
        var selected = displays.FirstOrDefault(display => display.DeviceId.Equals(options.MonitorDeviceId, StringComparison.OrdinalIgnoreCase))
            ?? displays.FirstOrDefault(display => display.IsPrimary) ?? displays.FirstOrDefault();
        return displays.Select(display => new ScreenSaverDisplayTarget(display,
            options.Mode == ScreenSaverDisplayMode.All || ReferenceEquals(display, selected))).ToArray();
    }
}

[JsonSerializable(typeof(ScreenSaverDisplayLayout))]
public partial class ScreenSaverDisplayContext : JsonSerializerContext { }
