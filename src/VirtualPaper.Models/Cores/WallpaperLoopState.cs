namespace VirtualPaper.Models.Cores;

/// <summary>轮播的当前运行状态，分组文件仍只保存成员信息</summary>
public sealed record WallpaperLoopState {
    public const int DefaultIntervalSeconds = 300;
    public const int MaximumIntervalSeconds = 86400;
    public bool IsActive { get; init; }
    public string GroupId { get; init; } = string.Empty;
    /// <summary>用户或故障暂停，与临时播放规则暂停分开保存</summary>
    public bool IsPaused { get; init; }
    public bool IsPolicyPaused { get; init; }
    public bool HasError { get; init; }
    public int IntervalSeconds { get; init; } = DefaultIntervalSeconds;
    public string WallpaperUid { get; init; } = string.Empty;
    public bool IsRandom { get; init; }
    public bool CanGoPrevious { get; init; }

    public static void ValidateInterval(int seconds) {
        if (seconds is < 1 or > MaximumIntervalSeconds) throw new ArgumentOutOfRangeException(nameof(seconds));
    }
}
