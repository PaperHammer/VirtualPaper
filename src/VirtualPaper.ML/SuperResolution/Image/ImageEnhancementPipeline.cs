using VirtualPaper.ML.SuperResolution.Interfaces;

namespace VirtualPaper.ML.SuperResolution.Image;

/// <summary>图片文件的异步增强入口，复用内存增强与文件读写逻辑</summary>
public sealed class ImageEnhancementPipeline {
    public Task RunAsync(ISuperResolution? model, string inputPath, string outputPath,
        uint targetWidth, uint targetHeight, IProgress<double>? progress = null, CancellationToken token = default) =>
        Task.Run(() => {
            ImageSuperResolution.RunAndSave(model, inputPath, outputPath, targetWidth, targetHeight, token);
            progress?.Report(100);
        }, token);
}
