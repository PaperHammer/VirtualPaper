using VirtualPaper.Models.Cores;

namespace VirtualPaper.Factories.Interfaces;

/// <summary>轮播独有的命令与状态，RPC 查询当前模式后直接调用</summary>
public interface IWallpaperLoopMode : IWallpaperPlayMode {
    WallpaperLoopState State { get; }
    void SetInterval(int seconds);
    bool SetPaused(bool paused);
    Task<bool> NextAsync(CancellationToken token = default);
    Task<bool> PreviousAsync(CancellationToken token = default);
    Task<bool> SetRandomAsync(bool enabled, CancellationToken token = default);
    Task<bool> StopLoopAsync(CancellationToken token = default);
}
