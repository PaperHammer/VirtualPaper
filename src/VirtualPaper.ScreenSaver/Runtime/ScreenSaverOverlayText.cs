using System.Globalization;
using VirtualPaper.Common.Runtime.ScreenSaver;

namespace VirtualPaper.ScreenSaver.Runtime;

internal sealed record ScreenSaverOverlayText(string Clock, string Date, string Language, string Title = "") {
    public static ScreenSaverOverlayText Create(ScreenSaverOverlayOptions options, DateTimeOffset now, CultureInfo culture, string title = "") => new(
        options.ShowClock ? now.ToString(options.TimeStyle switch {
            ScreenSaverTimeStyle.Hour24 => "HH:mm",
            ScreenSaverTimeStyle.Hour12 => culture.TwoLetterISOLanguageName is "zh" or "ja" or "ko" ? "tt h:mm" : "h:mm tt",
            _ => "t",
        }, culture) : string.Empty,
        options.ShowDate ? now.ToString(options.DateStyle switch {
            ScreenSaverDateStyle.Short => "d", ScreenSaverDateStyle.Iso => "yyyy-MM-dd", _ => "D",
        }, options.DateStyle == ScreenSaverDateStyle.Iso ? CultureInfo.InvariantCulture : culture) : string.Empty, culture.Name,
        options.ShowTitle ? title : string.Empty);

    // 对齐下一分钟，精确整分钟时等待完整一分钟，避免零间隔刷新
    public static TimeSpan UntilNextMinute(DateTimeOffset now) =>
        TimeSpan.FromTicks(TimeSpan.TicksPerMinute - now.Ticks % TimeSpan.TicksPerMinute);
}
