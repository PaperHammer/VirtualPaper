namespace VirtualPaper.ML.SuperResolution;

/// <summary>图片与视频共用的输出尺寸计算；视频编码限制由视频处理入口另行校验</summary>
public static class SuperResolutionSizing {
    // 单边最多 32768 像素，总计不超过 1 亿像素
    public const ulong MaxOutputPixels = 100_000_000;
    public const uint MaxOutputDimension = 32768;

    public static bool TryGetPresetTargetSize(uint width, uint height, int preset, out uint targetWidth, out uint targetHeight) {
        targetWidth = targetHeight = 0;
        if (width == 0 || height == 0 || preset < 0 || preset >= Consts.ResolutionPresets.Count) return false;
        var (_, maxWidth, maxHeight) = Consts.ResolutionPresets[preset];
        if (height > width) (maxWidth, maxHeight) = (maxHeight, maxWidth);
        double scale = Math.Min(maxWidth / (double)width, maxHeight / (double)height);
        // 保持比例放入所选尺寸范围，统一对齐偶数，图片和视频使用同一计算规则
        targetWidth = Math.Max(2, (uint)Math.Floor(width * scale / 2 + 1e-9) * 2);
        targetHeight = Math.Max(2, (uint)Math.Floor(height * scale / 2 + 1e-9) * 2);
        return true;
    }

    public static bool TryGetTargetSize(uint width, uint height, int scale, out uint targetWidth, out uint targetHeight) {
        targetWidth = targetHeight = 0;
        if (width == 0 || height == 0 || scale is not (1 or Consts.Scale2x or Consts.Scale4x or Consts.Scale8x)) return false;
        ulong w = (ulong)width * (uint)scale, h = (ulong)height * (uint)scale;
        if (w > MaxOutputDimension || h > MaxOutputDimension || w * h > MaxOutputPixels) return false;
        targetWidth = (uint)w; targetHeight = (uint)h;
        return true;
    }
}
