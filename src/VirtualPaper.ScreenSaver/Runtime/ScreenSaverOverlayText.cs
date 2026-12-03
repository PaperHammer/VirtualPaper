using System.Globalization;
using VirtualPaper.Common.Runtime.ScreenSaver;

namespace VirtualPaper.ScreenSaver.Runtime;

internal sealed record ScreenSaverOverlayText(string Clock, string Date, string Language) {
    public static ScreenSaverOverlayText Create(ScreenSaverOverlayOptions options, DateTimeOffset now, CultureInfo culture) => new(
        options.ShowClock ? now.ToString("t", culture) : string.Empty,
        options.ShowDate ? now.ToString("D", culture) : string.Empty, culture.Name);

    // 对齐下一分钟，精确整分钟时等待完整一分钟，避免零间隔刷新
    public static TimeSpan UntilNextMinute(DateTimeOffset now) =>
        TimeSpan.FromTicks(TimeSpan.TicksPerMinute - now.Ticks % TimeSpan.TicksPerMinute);
}
