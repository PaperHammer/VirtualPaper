using VirtualPaper.Common;
using VirtualPaper.Cores.WpControl.PlayModes;

namespace VirtualPaper.Factories.Interfaces {
    public interface IWallpaperPlayMode : IDisposable {
        PlaybackMode Mode { get; }
        CancellationToken StoppingToken { get; }
        Task<WallpaperPlayRequest> GetWallpaperAsync(CancellationToken token = default);
        void Stop();
    }

    /// <summary>模式按需定义首次应用策略，播放器的创建与释放仍由主控负责</summary>
    public interface IWallpaperPlayModeApplier {
        Task<WallpaperModeApplyResult> ApplyFirstWallpaperAsync(IWallpaperApplyContext applyContext, CancellationToken token);
    }
}
