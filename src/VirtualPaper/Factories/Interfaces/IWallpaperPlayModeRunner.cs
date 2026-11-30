using VirtualPaper.Cores.WpControl.PlayModes;

namespace VirtualPaper.Factories.Interfaces;

/// <summary>模式按需实现后台运行能力，主控只负责初始化、启动和随模式取消</summary>
public interface IWallpaperPlayModeRunner {
    void Initialize(IWallpaperPlayModeContext context, WallpaperModeApplyResult initial);
    Task RunAsync();
}

/// <summary>模式通过此上下文复用主控的播放器操作，不持有主控、显示器或播放器</summary>
public interface IWallpaperPlayModeContext {
    /// <summary>目标播放器按播放规则暂停，不包含模式自身的手动或故障暂停</summary>
    bool IsPlaybackPaused { get; }
    /// <summary>目标的播放暂停状态改变后通知，模式自行决定如何响应</summary>
    event EventHandler? PlaybackStateChanged;
    /// <summary>当前会话的一轮播放器恢复流程结束后通知，模式按需订阅</summary>
    event EventHandler? PlayerRestoreCompleted;
    // 主控取得播放器锁并确认会话有效后才调用 prepare；null 表示本次不切换
    Task<WallpaperModeApplyResult?> ApplyAsync(Func<CancellationToken, Task<WallpaperPlayRequest?>> prepare, CancellationToken token);
    // 结束当前模式，保留当前播放器并转为普通播放
    Task<bool> CompleteAsync(CancellationToken token);
    void NotifyChanged(Exception? error = null);
}

public readonly record struct WallpaperModeApplyResult(bool IsFinished, string WallpaperUid);
