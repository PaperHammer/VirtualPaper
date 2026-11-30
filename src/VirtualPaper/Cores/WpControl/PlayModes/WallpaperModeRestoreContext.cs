using VirtualPaper.Common;

namespace VirtualPaper.Cores.WpControl.PlayModes;

/// <summary>本次恢复的目标信息，不持有显示器或播放器对象</summary>
public readonly record struct WallpaperModeRestoreContext(string MonitorContent, WallpaperArrangement Arrangement);
