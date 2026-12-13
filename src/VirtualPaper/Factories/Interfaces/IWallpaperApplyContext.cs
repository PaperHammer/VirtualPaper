namespace VirtualPaper.Factories.Interfaces;

/// <summary>主控提供一次壁纸应用操作，模式只提供选片逻辑</summary>
public interface IWallpaperApplyContext {
    // 主控确认可以应用后请求下一候选；null 表示本次不切换
    // 选片对象由模式管理，主控仅在本次调用中使用，不保存或释放它
    Task<WallpaperModeApplyResult?> ApplyNextCandidateAsync(IWallpaperSelection selection, CancellationToken token);
}
