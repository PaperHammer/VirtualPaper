namespace VirtualPaper.Common.Runtime.ScreenSaver;

public enum ScreenSaverSource { Desktop, Wallpaper, Group }

// 仅保存来源引用及屏保自身的播放选项，不复制分组成员或桌面运行进度
public sealed record ScreenSaverSourceOptions {
    public ScreenSaverSource Source { get; init; }
    public string WallpaperUid { get; init; } = string.Empty;
    public string GroupId { get; init; } = string.Empty;
    public int IntervalSeconds { get; init; } = 300;
    public bool Random { get; init; }

    public ScreenSaverSourceOptions Normalize() => this with {
        Source = Enum.IsDefined(Source) ? Source : ScreenSaverSource.Desktop,
        WallpaperUid = WallpaperUid?.Trim() ?? string.Empty,
        GroupId = GroupId?.Trim() ?? string.Empty,
        IntervalSeconds = IntervalSeconds < 1 ? 300 : Math.Min(86400, IntervalSeconds),
    };
}
