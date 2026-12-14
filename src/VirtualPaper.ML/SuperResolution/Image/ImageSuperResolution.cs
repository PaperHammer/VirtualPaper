using OpenCvSharp;
using VirtualPaper.ML.Imaging;
using VirtualPaper.ML.SuperResolution.Interfaces;

namespace VirtualPaper.ML.SuperResolution.Image;

/// <summary>图片与视频帧共用的内存增强，文件入口只负责读取和保存</summary>
public static class ImageSuperResolution {
    public static string RunAndSave(ISuperResolutionModel? model, string input, string output, uint targetWidth, uint targetHeight, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(input)) throw new FileNotFoundException("Input image not found.", input);
        using var source = ImageSource.ReadOriented(input);
        if (model == null) {
            ValidateUnscaledSize(source, targetWidth, targetHeight);
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            // 图片 1× 直接复制，保留透明通道和原始编码，不增加一次有损重编码
            File.Copy(input, output);
            File.SetAttributes(output, FileAttributes.Normal);
            token.ThrowIfCancellationRequested();
            return output;
        }
        // 模型只接收 8 位 BGR；透明通道单独缩放，不能在解码时丢弃
        using var color = source.Type() == MatType.CV_8UC3 ? null : new Mat();
        if (color != null) {
            if (source.Channels() == 4) Cv2.CvtColor(source, color, ColorConversionCodes.BGRA2BGR);
            else source.CopyTo(color);
            if (color.Depth() != MatType.CV_8U) color.ConvertTo(color, MatType.CV_8U, source.Depth() == MatType.CV_16U ? 1d / 257 : 1d);
        }
        using var result = Run(model, color ?? source, targetWidth, targetHeight, token);
        token.ThrowIfCancellationRequested();
        if (source.Channels() != 4) return Save(result, output);

        using var alpha = new Mat();
        Cv2.ExtractChannel(source, alpha, 3);
        if (alpha.Size() != result.Size()) Cv2.Resize(alpha, alpha, result.Size(), 0, 0, InterpolationFlags.Linear);
        if (source.Depth() == MatType.CV_16U) result.ConvertTo(result, MatType.CV_16U, 257d);
        Cv2.CvtColor(result, result, ColorConversionCodes.BGR2BGRA);
        Cv2.InsertChannel(alpha, result, 3);
        token.ThrowIfCancellationRequested();
        return Save(result, output);
    }

    internal static string Save(Mat result, string output) {
        string? directory = Path.GetDirectoryName(output);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var parameters = Path.GetExtension(output).ToLowerInvariant() switch {
            ".jpg" or ".jpeg" => new[] { new ImageEncodingParam(ImwriteFlags.JpegQuality, 95) },
            ".webp" => new[] { new ImageEncodingParam(ImwriteFlags.WebPQuality, 95) },
            _ => []
        };
        if (!result.ImWrite(output, parameters)) throw new IOException("The enhanced image could not be saved.");
        return output;
    }

    /// <summary>借用源帧，返回调用方负责释放的新帧；这里只释放自身创建的中间结果</summary>
    public static Mat Run(ISuperResolutionModel? model, Mat source, uint targetWidth, uint targetHeight, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        if (source.Empty() || source.Type() != MatType.CV_8UC3) throw new InvalidDataException("The source image is invalid.");
        if (!SuperResolutionSizing.TryGetTargetSize(targetWidth, targetHeight, 1, out _, out _))
            throw new ArgumentOutOfRangeException(nameof(targetWidth), "The requested output image is too large.");
        if (model == null) {
            ValidateUnscaledSize(source, targetWidth, targetHeight);
            return source.Clone();
        }
        Mat? intermediate = null;
        try {
            uint width = (uint)source.Width, height = (uint)source.Height;
            // 超过模型原生 4× 能力时分级处理；8× 先做 2×，再做 4×，不落盘
            while ((ulong)targetWidth > (ulong)width * 4 || (ulong)targetHeight > (ulong)height * 4) {
                double remaining = Math.Max(targetWidth / (double)width, targetHeight / (double)height);
                uint scale = (uint)Math.Min(4, Math.Ceiling(remaining / 4));
                width = (uint)Math.Min(targetWidth, (ulong)width * scale);
                height = (uint)Math.Min(targetHeight, (ulong)height * scale);
                var next = RunStage(model, intermediate ?? source, width, height, token);
                intermediate?.Dispose(); intermediate = next;
            }
            return RunStage(model, intermediate ?? source, targetWidth, targetHeight, token);
        }
        finally { intermediate?.Dispose(); }
    }

    private static void ValidateUnscaledSize(Mat source, uint width, uint height) {
        if (source.Empty() || source.Width != width || source.Height != height)
            throw new ArgumentException("Processing without super resolution must keep the source dimensions.");
    }

    private static Mat RunStage(ISuperResolutionModel model, Mat source, uint width, uint height, CancellationToken token) {
        var result = model.Run(source, width, height, token);
        try {
            token.ThrowIfCancellationRequested();
            if (result == null || result.Empty() || result.Width != width || result.Height != height || result.Type() != MatType.CV_8UC3 || ReferenceEquals(result, source))
                throw new InvalidDataException("The enhanced image frame is invalid.");
            return result;
        }
        // 取消或无效结果都要释放产物；模型误返回源帧时，不能释放借用的源对象
        catch { if (!ReferenceEquals(result, source)) result?.Dispose(); throw; }
    }
}
