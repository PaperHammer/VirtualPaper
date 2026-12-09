namespace VirtualPaper.Common.Runtime.Audio;

/// <summary>只读系统音频状态来源，不提供启停采集或修改用户许可的操作</summary>
public interface ISystemAudioSource : IDisposable {
    /// <summary>最新状态及归一化音量，不包含原始音频</summary>
    SystemAudioSnapshot Current { get; }
    /// <summary>通知消费者读取最新快照，回调不保证位于 UI 线程</summary>
    event EventHandler? StateChanged;
}
