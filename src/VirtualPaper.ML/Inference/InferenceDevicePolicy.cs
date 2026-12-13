namespace VirtualPaper.ML.Inference;

public enum InferenceDevicePreference { CpuPreferred, GpuPreferred }

/// <summary>保存当前模型策略的 GPU 可用性；增强任务使用独立策略，不会修改用户保存的偏好。</summary>
public sealed class InferenceDevicePolicy {
    public InferenceDevicePolicy(bool hardwareAccelerationEnabled = false,
        InferenceDevicePreference preference = InferenceDevicePreference.GpuPreferred)
        : this(hardwareAccelerationEnabled, preference, new GpuAvailability()) { }

    private InferenceDevicePolicy(bool enabled, InferenceDevicePreference preference, GpuAvailability availability) {
        HardwareAccelerationEnabled = enabled;
        Preference = preference;
        _availability = availability;
    }

    public bool HardwareAccelerationEnabled { get; }
    public InferenceDevicePreference Preference { get; }
    internal bool CanUseGpu => HardwareAccelerationEnabled && Preference == InferenceDevicePreference.GpuPreferred
        && Volatile.Read(ref _availability.Disabled) == 0;
    internal void DisableGpu() => Interlocked.Exchange(ref _availability.Disabled, 1);

    // 同一策略的偏好变体共享故障记录；需要任务隔离时由模型提供者创建新策略
    public InferenceDevicePolicy WithPreference(InferenceDevicePreference preference) =>
        preference == Preference ? this : new(HardwareAccelerationEnabled, preference, _availability);

    internal InferenceState SelectDevice(bool supportsGpu = true) {
        InferenceSelectionReason reason = !HardwareAccelerationEnabled ? InferenceSelectionReason.HardwareAccelerationDisabled
            : !supportsGpu ? InferenceSelectionReason.ModelUnsupported
            : Preference == InferenceDevicePreference.CpuPreferred ? InferenceSelectionReason.CpuPreferred
            : Volatile.Read(ref _availability.Disabled) != 0 ? InferenceSelectionReason.GpuFailed
            : InferenceSelectionReason.GpuPreferred;
        return new(HardwareAccelerationEnabled,
            reason == InferenceSelectionReason.GpuPreferred ? InferenceDevice.DirectML : InferenceDevice.Cpu, reason);
    }

    private readonly GpuAvailability _availability;
    private sealed class GpuAvailability { internal int Disabled; }
}

/// <summary>深度模型实例虽短暂，失败记录仍按模型类型保留到本次 UI 退出。</summary>
public sealed class InferenceDevicePolicies(bool hardwareAccelerationEnabled) {
    // 超分和插帧计算较重；深度与风格当前优先避免 GPU 冷启动成本。
    public InferenceDevicePolicy SuperResolution { get; } = new(hardwareAccelerationEnabled, InferenceDevicePreference.GpuPreferred);
    public InferenceDevicePolicy FrameInterpolation { get; } = new(hardwareAccelerationEnabled, InferenceDevicePreference.GpuPreferred);
    public InferenceDevicePolicy StyleTransfer { get; } = new(hardwareAccelerationEnabled, InferenceDevicePreference.CpuPreferred);
    public InferenceDevicePolicy DepthEstimate { get; } = new(hardwareAccelerationEnabled, InferenceDevicePreference.CpuPreferred);
}
