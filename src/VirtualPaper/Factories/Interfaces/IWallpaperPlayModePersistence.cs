using System.Text.Json;
using VirtualPaper.Cores.WpControl.PlayModes;

namespace VirtualPaper.Factories.Interfaces;

/// <summary>可恢复的模式提供持久化快照，主控不解释模式的业务参数</summary>
public interface IWallpaperPlayModePersistence {
    WallpaperModeSnapshot CaptureState();
}

/// <summary>专属工厂按模式参数创建恢复实例，复用原有分组和素材解析链路</summary>
public interface IWallpaperPlayModeRestorer {
    Task<IWallpaperPlayMode> RestoreAsync(JsonElement parameters, WallpaperModeRestoreContext target, CancellationToken token = default);
}
