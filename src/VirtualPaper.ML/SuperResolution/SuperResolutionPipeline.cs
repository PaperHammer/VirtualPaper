using OpenCvSharp;
using VirtualPaper.ML.SuperResolution.Interfaces;

namespace VirtualPaper.ML.SuperResolution;

/// <summary>统一倍率校验与多级增强，8× 使用 2× 中间结果接续 4× 模型推理</summary>
public static class SuperResolutionPipeline {
    public const ulong MaxOutputPixels = 100_000_000;
    public const uint MaxOutputDimension = 32768;

    public static bool TryGetTargetSize(uint width, uint height, int scale, out uint targetWidth, out uint targetHeight) {
        targetWidth = targetHeight = 0;
        if (width == 0 || height == 0 || scale is not (1 or 2 or 4 or 8)) return false;
        ulong w = (ulong)width * (uint)scale, h = (ulong)height * (uint)scale;
        if (w > MaxOutputDimension || h > MaxOutputDimension || w * h > MaxOutputPixels) return false;
        targetWidth = (uint)w; targetHeight = (uint)h;
        return true;
    }

    public static string RunAndSave(ISuperResolution model, string input, string output, uint sourceWidth,
        uint sourceHeight, uint targetWidth, uint targetHeight, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        if (targetWidth == 0 || targetHeight == 0 || targetWidth > MaxOutputDimension || targetHeight > MaxOutputDimension
            || (ulong)targetWidth * targetHeight > MaxOutputPixels)
            throw new ArgumentOutOfRangeException(nameof(targetWidth), "The requested output image is too large.");
        bool highScale = (ulong)targetWidth > (ulong)sourceWidth * 4 || (ulong)targetHeight > (ulong)sourceHeight * 4;
        if (!highScale) return model.RunAndSave(input, output, targetWidth, targetHeight, token);
        if (!TryGetTargetSize(sourceWidth, sourceHeight, 8, out uint expectedWidth, out uint expectedHeight)
            || targetWidth != expectedWidth || targetHeight != expectedHeight)
            throw new ArgumentOutOfRangeException(nameof(targetWidth), "Only 8x multi-stage enhancement is supported.");
        string stage = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, $"stage-{Guid.NewGuid():N}.png");
        try {
            model.RunAndSave(input, stage, sourceWidth * 2, sourceHeight * 2, token);
            token.ThrowIfCancellationRequested();
            using (var intermediate = Cv2.ImRead(stage)) {
                if (intermediate.Empty() || intermediate.Width != sourceWidth * 2 || intermediate.Height != sourceHeight * 2)
                    throw new InvalidDataException("The intermediate enhancement result is invalid.");
            }
            return model.RunAndSave(stage, output, targetWidth, targetHeight, token);
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }
}
