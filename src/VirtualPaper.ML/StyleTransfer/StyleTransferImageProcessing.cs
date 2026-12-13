using OpenCvSharp;

namespace VirtualPaper.ML.StyleTransfer;

/// <summary>风格迁移的最终图像处理，不包含模型加载或任务调度</summary>
public static class StyleTransferImageProcessing {
    /// <summary>统一恢复原图尺寸、原色和透明通道；高清模型处理后也走同一个出口</summary>
    public static string SaveResult(string sourcePath, string processedPath, string outputPath,
        bool preserveColor, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        using var source = ReadSource(sourcePath);
        using var processed = Cv2.ImRead(processedPath, ImreadModes.Color);
        if (processed.Empty()) throw new InvalidDataException("The styled image could not be read.");
        using var result = new Mat();
        if (processed.Size() == source.Size()) processed.CopyTo(result);
        else Cv2.Resize(processed, result, source.Size(), 0, 0,
            source.Total() < processed.Total() ? InterpolationFlags.Area : InterpolationFlags.Cubic);
        token.ThrowIfCancellationRequested();
        if (preserveColor) PreserveChroma(source, result);
        token.ThrowIfCancellationRequested();

        string extension = Path.GetExtension(outputPath).ToLowerInvariant();
        // PNG/TIFF 可保留 8/16 位 Alpha；WebP 只保留 8 位 Alpha，其余情况改用 PNG
        bool supportsAlpha = extension is ".png" or ".tif" or ".tiff"
            || extension == ".webp" && source.Depth() == MatType.CV_8U;
        if (source.Channels() == 4 && !supportsAlpha)
            outputPath = Path.ChangeExtension(outputPath, ".png");

        string? directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        if (source.Channels() == 4) {
            // 高清恢复只处理 RGB；最终从原始图像恢复 Alpha，半透明像素也不丢失
            using var alpha = new Mat();
            Cv2.ExtractChannel(source, alpha, 3);
            using var color = new Mat();
            result.ConvertTo(color, source.Depth(), source.Depth() == MatType.CV_16U ? 257d : 1d);
            using var transparent = new Mat();
            Cv2.CvtColor(color, transparent, ColorConversionCodes.BGR2BGRA);
            Cv2.InsertChannel(alpha, transparent, 3);
            WriteImage(transparent, outputPath);
        }
        else WriteImage(result, outputPath);
        token.ThrowIfCancellationRequested();
        return outputPath;
    }

    private static Mat ReadSource(string path) {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        // JPEG 没有 Alpha，直接沿用 OpenCV 的方向处理，避免重复解码大照片
        var image = Cv2.ImRead(path, extension is ".jpg" or ".jpeg" ? ImreadModes.Color : ImreadModes.Unchanged);
        try {
            if (image.Empty()) throw new InvalidDataException("The source image could not be read.");
            if (image.Channels() == 1) Cv2.CvtColor(image, image, ColorConversionCodes.GRAY2BGR);
            // GDI+ 支持这些元数据格式；不让不支持的 WebP 触发额外解码或异常
            if (extension is not (".png" or ".bmp" or ".tif" or ".tiff")) return image;
            try {
                using var metadata = System.Drawing.Image.FromFile(path);
                // 0x0112 是 EXIF 方向标签；1 表示正常方向，无需变换
                if (metadata.PropertyIdList.Contains(0x112) && metadata.GetPropertyItem(0x112)?.Value is { Length: >= 2 } value) {
                    int orientation = BitConverter.ToUInt16(value, 0);
                    // 2、4、5、7 包含镜像：先统一左右翻转，再补充旋转，RGB 与 Alpha 同步处理
                    // FlipMode.Y 表示沿 Y 轴翻转，即左右镜像
                    if (orientation is 2 or 4 or 5 or 7) Cv2.Flip(image, image, FlipMode.Y);
                    switch (orientation) {
                        case 3: Cv2.Rotate(image, image, RotateFlags.Rotate180); break; // 旋转 180°
                        case 4: Cv2.Rotate(image, image, RotateFlags.Rotate180); break; // 左右镜像后旋转 180°，等价于上下镜像
                        case 5: Cv2.Rotate(image, image, RotateFlags.Rotate90Counterclockwise); break; // 左右镜像后逆时针 90°，主对角线转置
                        case 6: Cv2.Rotate(image, image, RotateFlags.Rotate90Clockwise); break; // 顺时针 90°
                        case 7: Cv2.Rotate(image, image, RotateFlags.Rotate90Clockwise); break; // 左右镜像后顺时针 90°，副对角线转置
                        case 8: Cv2.Rotate(image, image, RotateFlags.Rotate90Counterclockwise); break; // 逆时针 90°
                    }
                }
            }
            catch (ArgumentException) { /* GDI+ 不识别的格式仍使用 OpenCV 已解码的数据 */ }
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    private static void PreserveChroma(Mat source, Mat styled) {
        using var original = new Mat();
        if (source.Channels() == 4) Cv2.CvtColor(source, original, ColorConversionCodes.BGRA2BGR);
        else source.CopyTo(original);
        if (original.Depth() != MatType.CV_8U) original.ConvertTo(original, MatType.CV_8U, 1d / 257d);
        using var sourceLab = new Mat();
        using var styledLab = new Mat();
        using var lightness = new Mat();
        Cv2.CvtColor(original, sourceLab, ColorConversionCodes.BGR2Lab);
        Cv2.CvtColor(styled, styledLab, ColorConversionCodes.BGR2Lab);
        Cv2.ExtractChannel(styledLab, lightness, 0);
        Cv2.InsertChannel(lightness, sourceLab, 0);
        Cv2.CvtColor(sourceLab, styled, ColorConversionCodes.Lab2BGR);
    }

    private static void WriteImage(Mat image, string path) {
        var parameters = Path.GetExtension(path).ToLowerInvariant() switch {
            ".jpg" or ".jpeg" => new[] { new ImageEncodingParam(ImwriteFlags.JpegQuality, 95) },
            ".webp" => new[] { new ImageEncodingParam(ImwriteFlags.WebPQuality, 95) },
            ".png" => new[] { new ImageEncodingParam(ImwriteFlags.PngCompression, 3) }, // 无损压缩，兼顾耗时与体积
            ".tif" or ".tiff" => new[] { new ImageEncodingParam(ImwriteFlags.TiffCompression, TiffLzwCompression) },
            _ => [] // BMP 等格式沿用编码器默认参数，实际编码器由扩展名决定
        };
        if (!image.ImWrite(path, parameters)) throw new IOException("The styled image could not be saved.");
    }

    private const int TiffLzwCompression = 5; // TIFF 标准中的 LZW 无损压缩编号
}
