using OpenCvSharp;
using VirtualPaper.ML.SuperResolution.Interfaces;

namespace VirtualPaper.ML.SuperResolution.Image;

/// <summary>图片和单帧的多级增强；超过单次 4× 能力时按目标选择中间倍率</summary>
public static class ImageSuperResolution {
    public static string RunAndSave(ISuperResolution model, string input, string output, uint sourceWidth,
        uint sourceHeight, uint targetWidth, uint targetHeight, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        if (targetWidth == 0 || targetHeight == 0 || targetWidth > SuperResolutionSizing.MaxOutputDimension || targetHeight > SuperResolutionSizing.MaxOutputDimension
            || (ulong)targetWidth * targetHeight > SuperResolutionSizing.MaxOutputPixels)
            throw new ArgumentOutOfRangeException(nameof(targetWidth), "The requested output image is too large.");
        if (sourceWidth == 0 || sourceHeight == 0) throw new ArgumentOutOfRangeException(nameof(sourceWidth));
        var stages = new List<string>();
        try {
            while ((ulong)targetWidth > (ulong)sourceWidth * 4 || (ulong)targetHeight > (ulong)sourceHeight * 4) {
                string stage = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, $"stage-{Guid.NewGuid():N}.png");
                stages.Add(stage);
                // 8× 先做 2× 再做 4×；其它目标选择 2–4× 中间倍率，避免反复缩放和多余推理
                double remaining = Math.Max(targetWidth / (double)sourceWidth, targetHeight / (double)sourceHeight);
                uint scale = (uint)Math.Min(4, Math.Ceiling(remaining / 4));
                uint nextWidth = (uint)Math.Min(targetWidth, (ulong)sourceWidth * scale);
                uint nextHeight = (uint)Math.Min(targetHeight, (ulong)sourceHeight * scale);
                model.RunAndSave(input, stage, nextWidth, nextHeight, token);
                token.ThrowIfCancellationRequested();
                using (var intermediate = Cv2.ImRead(stage)) {
                    if (intermediate.Empty() || intermediate.Width != nextWidth || intermediate.Height != nextHeight)
                        throw new InvalidDataException("The intermediate enhancement result is invalid.");
                }
                input = stage; sourceWidth = nextWidth; sourceHeight = nextHeight;
            }
            return model.RunAndSave(input, output, targetWidth, targetHeight, token);
        }
        finally { foreach (string stage in stages) if (File.Exists(stage)) File.Delete(stage); }
    }
}
