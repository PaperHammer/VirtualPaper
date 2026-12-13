using VirtualPaper.Cores.WpControl.PlayModes;

namespace VirtualPaper.Factories.Interfaces {
    /// <summary>统一分发模式创建请求，主控无需依赖各模式的具体工厂</summary>
    public interface IWallpaperPlayModeFactory {
        Task<IWallpaperPlayMode> CreateAsync(WallpaperModeRequest request, CancellationToken token = default);
    }

    /// <summary>工厂根据各模式的输入创建独立实例，不持有主控或播放器</summary>
    public interface IWallpaperPlayModeFactory<in TRequest> {
        Task<IWallpaperPlayMode> CreateAsync(TRequest request, CancellationToken token = default);
    }
}
