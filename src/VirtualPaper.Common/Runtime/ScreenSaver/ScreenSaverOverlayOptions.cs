using System.Text.Json.Serialization;

namespace VirtualPaper.Common.Runtime.ScreenSaver;

public enum ScreenSaverOverlayPosition { BottomLeft, BottomRight, TopLeft, TopRight, Center }
public enum ScreenSaverOverlaySize { Small, Medium, Large }
public enum ScreenSaverTimeStyle { System, Hour24, Hour12 }
public enum ScreenSaverDateStyle { System, Short, Iso }

public sealed record ScreenSaverOverlayOptions {
    public ScreenSaverOverlayOptions() { }

    // 为源生成反序列化显式保留旧 JSON 缺少字段时的非零默认值
    [JsonConstructor]
    public ScreenSaverOverlayOptions(ScreenSaverOverlaySize size = ScreenSaverOverlaySize.Medium, double opacity = 1) {
        Size = size;
        Opacity = opacity;
    }

    public bool ShowClock { get; init; }
    public bool ShowDate { get; init; }
    public bool ShowTitle { get; init; }
    public ScreenSaverOverlayPosition Position { get; init; }
    public ScreenSaverOverlayPosition TitlePosition { get; init; }
    public ScreenSaverTimeStyle TimeStyle { get; init; }
    public ScreenSaverDateStyle DateStyle { get; init; }
    public ScreenSaverOverlaySize Size { get; init; } = ScreenSaverOverlaySize.Medium;
    public double Opacity { get; init; } = 1;
    public bool Drift { get; init; }
    [JsonIgnore]
    public bool IsEnabled => ShowClock || ShowDate || ShowTitle;

    public ScreenSaverOverlayOptions Normalize() {
        var position = Enum.IsDefined(Position) ? Position : ScreenSaverOverlayPosition.BottomLeft;
        var titlePosition = Enum.IsDefined(TitlePosition) ? TitlePosition : ScreenSaverOverlayPosition.BottomLeft;
        var timeStyle = Enum.IsDefined(TimeStyle) ? TimeStyle : ScreenSaverTimeStyle.System;
        var dateStyle = Enum.IsDefined(DateStyle) ? DateStyle : ScreenSaverDateStyle.System;
        var size = Enum.IsDefined(Size) ? Size : ScreenSaverOverlaySize.Medium;
        double opacity = double.IsFinite(Opacity) ? Math.Clamp(Opacity, 0.1, 1) : 1;
        return position == Position && titlePosition == TitlePosition && timeStyle == TimeStyle && dateStyle == DateStyle
            && size == Size && opacity == Opacity ? this
            : this with { Position = position, TitlePosition = titlePosition, TimeStyle = timeStyle, DateStyle = dateStyle, Size = size, Opacity = opacity };
    }
}
