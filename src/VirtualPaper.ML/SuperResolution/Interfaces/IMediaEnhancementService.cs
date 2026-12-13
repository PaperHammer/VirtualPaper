using VirtualPaper.ML.Inference;
using VirtualPaper.ML.SuperResolution.Video;

namespace VirtualPaper.ML.SuperResolution.Interfaces;

/// <summary>图片和视频共用的增强入口，内部管理校验、模型租约及处理流程</summary>
public interface IMediaEnhancementService {
    Task RunAsync(MediaEnhancementRequest request, IProgress<MediaEnhancementProgress>? progress = null, CancellationToken token = default);
    Task<VideoResolutionInfo> ReadVideoInfoAsync(string path, string? previewPath = null, CancellationToken token = default);
    Task<byte[]> ReadVideoThumbnailAsync(string path, int maxDimension = 192, CancellationToken token = default);
    Task<bool> CanEncodeVideoAsync(uint width, uint height, double frameRate, string? outputExtension = null, CancellationToken token = default);
}

/// <summary>每次操作的不可变参数；不增强时保留源尺寸，可单独执行视频插帧</summary>
public sealed record MediaEnhancementRequest(string InputPath, string OutputPath, uint TargetWidth, uint TargetHeight) {
    public EnhancementQuality Quality { get; init; } = EnhancementQuality.Quality;
    public bool UseGpu { get; init; } = true;
    public bool UseSuperResolution { get; init; } = true;
    public bool UseFrameInterpolation { get; init; }
    public double? OutputFrameRate { get; init; }
}

/// <summary>当前操作的设备状态或进度；模型就绪后先报告 0，完成后报告 100</summary>
public sealed record MediaEnhancementProgress(double? Percentage = null, InferenceState? Inference = null);
