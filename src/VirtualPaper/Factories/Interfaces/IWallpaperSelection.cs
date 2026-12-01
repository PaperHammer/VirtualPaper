using VirtualPaper.Cores.WpControl.PlayModes;

namespace VirtualPaper.Factories.Interfaces;

/// <summary>一次应用操作中的选片状态，由主控持有播放器锁后获取下一候选</summary>
public interface IWallpaperSelection {
    Task<WallpaperPlayRequest?> PrepareAsync(CancellationToken token);
}
