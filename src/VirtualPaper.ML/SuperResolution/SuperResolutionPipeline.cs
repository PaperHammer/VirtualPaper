using VirtualPaper.ML.FrameInterpolation.Interfaces;
using VirtualPaper.ML.SuperResolution.Image;
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.ML.SuperResolution.Video;

namespace VirtualPaper.ML.SuperResolution;

/// <summary>图片与视频共用的文件增强入口，具体处理仍由各自链路负责</summary>
public sealed class SuperResolutionPipeline {
    public SuperResolutionPipeline() : this(new ImageEnhancementPipeline(), new VideoEnhancementPipeline()) { }

    public SuperResolutionPipeline(ImageEnhancementPipeline imagePipeline, VideoEnhancementPipeline videoPipeline) {
        Image = imagePipeline ?? throw new ArgumentNullException(nameof(imagePipeline));
        Video = videoPipeline ?? throw new ArgumentNullException(nameof(videoPipeline));
    }

    public ImageEnhancementPipeline Image { get; }
    public VideoEnhancementPipeline Video { get; }

    /// <summary>model 为 null 时保留原像素，仅执行可选插帧和视频编码；目标尺寸必须与源一致</summary>
    public Task RunAsync(ISuperResolution? model, string inputPath, string outputPath,
        uint targetWidth, uint targetHeight, IProgress<double>? progress = null,
        double? outputFrameRate = null, IFrameInterpolator? interpolator = null, VideoResolutionInfo? sourceInfo = null,
        CancellationToken token = default) {
        token.ThrowIfCancellationRequested();

        if (VideoEnhancementRules.IsSupportedInput(inputPath))
            return Video.RunAsync(model, inputPath, outputPath, targetWidth, targetHeight,
                progress: progress, outputFrameRate: outputFrameRate, interpolator: interpolator, sourceInfo: sourceInfo, token: token);

        return Image.RunAsync(model, inputPath, outputPath, targetWidth, targetHeight, progress: progress, token: token);
    }
}
