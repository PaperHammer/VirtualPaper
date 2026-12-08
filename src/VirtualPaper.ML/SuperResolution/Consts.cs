namespace VirtualPaper.ML.SuperResolution;

/// <summary>质量档保留现有模型，快速档使用轻量模型处理视频</summary>
public enum EnhancementQuality { Quality, Fast }

/// <summary>图片与视频增强共用的档位与处理阈值</summary>
public static class Consts {
    public const int Scale1x = 1;
    public const int Scale2x = 2;
    public const int Scale4x = 4;
    public const int Scale8x = 8;

    // 视频 CPU 耗时提示的最低输出像素数（4K）
    public const ulong CpuProcessingHintMinPixels = 3840UL * 2160;

    public static IReadOnlyList<(string Name, uint Width, uint Height)> ResolutionPresets { get; } =
        Array.AsReadOnly<(string, uint, uint)>([
            ("2K", 2560, 1440), ("4K", 3840, 2160), ("6K", 6144, 3456), ("8K", 7680, 4320)
        ]);

    // 保持原帧率由 null 表示，不限制源视频本身的帧率
    public static IReadOnlyList<int> FrameRates { get; } = Array.AsReadOnly<int>([24, 30, 60]);
}
