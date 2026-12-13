namespace VirtualPaper.Cores.PlaybackControl {
    /// <summary>
    /// 一次播放状态更新。显示器 ID 为 null 表示全部播放器；状态为 null 表示保持该项不变
    /// 只传递判断结果，不持有显示器或播放器实例
    /// </summary>
    public readonly record struct WallpaperPlaybackState(
        string? MonitorDeviceId,
        bool? IsPaused = null,
        bool? IsMuted = null,
        bool? IsParallaxPaused = null);
}
