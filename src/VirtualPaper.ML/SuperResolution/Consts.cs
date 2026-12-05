namespace VirtualPaper.ML.SuperResolution;

/// <summary>图片与视频增强共用的倍率、分辨率和视频帧率档位</summary>
public static class Consts {
    public const int Scale2x = 2;
    public const int Scale4x = 4;
    public const int Scale8x = 8;

    public static IReadOnlyList<(string Name, uint Width, uint Height)> ResolutionPresets { get; } =
        Array.AsReadOnly<(string, uint, uint)>([
            ("2K", 2560, 1440), ("4K", 3840, 2160), ("6K", 6144, 3456), ("8K", 7680, 4320)
        ]);

    // 保持原帧率由 null 表示，不限制源视频本身的帧率
    public static IReadOnlyList<int> FrameRates { get; } = Array.AsReadOnly<int>([24, 30, 60]);
}
