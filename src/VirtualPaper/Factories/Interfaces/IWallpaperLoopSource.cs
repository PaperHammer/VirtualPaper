using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Factories.Interfaces;

/// <summary>提供轮播分组快照及成员的播放数据，不持有播放器</summary>
public interface IWallpaperLoopSource {
    // 未变化时返回同一快照引用，当前选片期间发布的变化留到下一次操作
    Task<WallpaperLoopGroup?> GetGroupAsync(CancellationToken token);
    Task<IWpPlayerData?> ResolveAsync(string uid, CancellationToken token);
}
