using VirtualPaper.Common.Runtime.Audio;

namespace VirtualPaper.Cores.SystemAudio;

/// <summary>管理系统音频采集的同意设置、运行会话和最新状态，供 Core 启动与 RPC 调用</summary>
public interface ISystemAudioCaptureService : IDisposable {
    /// <summary>状态更新通知，订阅者读取 Current 获取最新快照；回调不保证位于 UI 线程</summary>
    event EventHandler? StateChanged;
    /// <summary>最新状态快照；Enabled 表示是否启用采集，Status 描述设备及运行状况</summary>
    SystemAudioSnapshot Current { get; }

    void Initialize();

    /// <summary>保存启停设置并更新会话；关闭时先撤销旧会话并清零，再等待后台采集释放</summary>
    /// <param name="enabled">是否允许采集，由调用方在明确同意后传入 true</param>
    /// <param name="token">取消本次请求的等待，已启动的采集会话使用独立的生命周期令牌</param>
    /// <returns>操作完成时的最新快照，启用后可能仍处于 Starting 状态，这里只是标记许可状态并触发调用，方法返回不代表已经处理完成</returns>
    Task<SystemAudioSnapshot> SetEnabledAsync(bool enabled, CancellationToken token = default);
}

/// <summary>采集后端，负责播放设备、音频缓冲和音量分析；同意设置与启停调度由采集服务管理</summary>
public interface ISystemAudioBackend {
    /// <summary>发布设备状态与归一化音量，不传递原始音频；订阅者不应假定回调位于 UI 线程</summary>
    event EventHandler<SystemAudioSnapshot>? StateChanged;
    /// <summary>运行一次已获同意的采集会话，取消后退出并释放资源；上一会话结束后才能再次启动</summary>
    Task RunAsync(CancellationToken token);
}
