using OpenCvSharp;

namespace VirtualPaper.ML.Imaging;

/// <summary>图片文件的统一方向解码，保留透明通道和原始位深</summary>
internal static class ImageSource {
    internal static Mat ReadOriented(string path) {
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
}
