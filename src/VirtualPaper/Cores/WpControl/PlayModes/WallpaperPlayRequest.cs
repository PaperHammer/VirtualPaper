using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Cores.WpControl.PlayModes {
    public readonly record struct WallpaperPlayRequest(IWpPlayerData Data, bool IsFromPreview = false);
}
