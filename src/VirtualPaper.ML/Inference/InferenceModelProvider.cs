namespace VirtualPaper.ML.Inference;

public interface IInferenceModelProvider<T> where T : class, IDisposable {
    Task<InferenceModelLease<T>> AcquireAsync(bool useGpu, CancellationToken token = default);
}

/// <summary>每次操作独占模型、会话和回退状态，租约归还时释放，不在任务之间共享</summary>
public sealed class InferenceModelProvider<T>(InferenceDevicePolicy policy, Func<InferenceDevicePolicy, T> create)
    : IInferenceModelProvider<T> where T : class, IDisposable {
    public Task<InferenceModelLease<T>> AcquireAsync(bool useGpu, CancellationToken token = default) => Task.Run(() => {
        token.ThrowIfCancellationRequested();
        // 只继承用户的硬件加速许可；偏好和 GPU 故障记录属于本次任务
        var taskPolicy = new InferenceDevicePolicy(policy.HardwareAccelerationEnabled,
            useGpu ? InferenceDevicePreference.GpuPreferred : InferenceDevicePreference.CpuPreferred);
        var model = create(taskPolicy);
        try {
            // 创建期间取消也要释放刚得到的模型，不能产生无人接管的会话
            token.ThrowIfCancellationRequested();
            return new InferenceModelLease<T>(model, model.Dispose);
        }
        catch { model.Dispose(); throw; }
    }, token);
}

public sealed class InferenceModelLease<T>(T model, Action release) : IDisposable where T : class, IDisposable {
    public T Model { get; } = model;
    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    private Action? _release = release;
}
