using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Models.Cores;

namespace VirtualPaper.Cores.WpControl.PlayModes {
    /// <summary>模式创建输入，与模式提供的壁纸播放数据分开</summary>
    public abstract record WallpaperModeRequest {
        public sealed record Normal(IWpPlayerData Data, bool IsFromPreview = false) : WallpaperModeRequest;
        public sealed record Loop(string GroupId, int IntervalSeconds = WallpaperLoopState.DefaultIntervalSeconds, bool Random = false) : WallpaperModeRequest;
        public sealed record Restore(IWallpaperLayout Layout, WallpaperModeRestoreContext Target, bool UseSavedMode = true) : WallpaperModeRequest;
    }
}
