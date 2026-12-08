using OpenCvSharp;

namespace VirtualPaper.ML.SuperResolution.Video;

/// <summary>视频格式、输出尺寸和帧采样规则，不创建解码器或编码器</summary>
public static class VideoEnhancementRules {
    // 应用范围按 8K 编码块计算；4K 以上另用 HEVC 编码，并在创建任务前检查能力
    // 奇数目标尺寸编码前复制边缘补齐；单边最多 8192 像素，按 16×16 补齐后不超过 147456 个编码块
    public const uint MaxOutputDimension = 8192;
    public const uint MaxOutputMacroblocks = 147_456;

    public static bool IsOutputSizeSupported(uint width, uint height) => TryGetOutputSize(width, height, out _, out _);

    /// <summary>计算实际编码尺寸，奇数边向上补齐一像素，按补齐后的大小校验上限</summary>
    public static bool TryGetOutputSize(uint width, uint height, out uint outputWidth, out uint outputHeight) {
        outputWidth = outputHeight = 0;
        if (width == 0 || height == 0 || width > MaxOutputDimension || height > MaxOutputDimension) return false;
        uint alignedWidth = width + (width & 1), alignedHeight = height + (height & 1);
        if (((alignedWidth + 15) / 16) * ((alignedHeight + 15) / 16) > MaxOutputMacroblocks) return false;
        outputWidth = alignedWidth; outputHeight = alignedHeight;
        return true;
    }

    public static IReadOnlyList<string> SupportedInputExtensions { get; } = Array.AsReadOnly<string>(
        [".mp4", ".m4v", ".mov", ".mkv", ".avi", ".wmv", ".asf", ".3gp", ".3g2"]);

    public static bool IsSupportedInput(string? path) => !string.IsNullOrWhiteSpace(path)
        && SupportedInputExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>校验视频输出参数，返回偶数对齐后的编码尺寸，不读取文件或运行模型</summary>
    public static (uint Width, uint Height) ValidateOutputSettings(uint width, uint height, string extension, double? frameRate = null) {
        if (frameRate.HasValue && !Consts.FrameRates.Any(rate => rate == frameRate.Value))
            throw new ArgumentOutOfRangeException(nameof(frameRate), "Choose a supported output frame rate or keep the source frame rate.");
        if (!TryGetOutputSize(width, height, out uint encodedWidth, out uint encodedHeight))
            throw new ArgumentOutOfRangeException(nameof(width), "Aligned video output must have at most 8192 pixels per edge and 147456 blocks of 16x16 pixels.");
        _ = GetContainer(extension);
        if (!VideoEncodingOptions.SupportsContainer(RequiresHevc(encodedWidth, encodedHeight) ? VideoCodec.Hevc : VideoCodec.H264, extension))
            throw new NotSupportedException("This source container cannot preserve the 8K HEVC video. Use MP4, MOV or MKV input.");
        return (encodedWidth, encodedHeight);
    }

    internal static string GetContainer(string extension) => extension.ToLowerInvariant() switch {
        ".mp4" or ".m4v" => "mp4", ".mov" => "mov", ".mkv" => "matroska", ".avi" => "avi",
        ".wmv" or ".asf" => "asf", ".3gp" => "3gp", ".3g2" => "3g2",
        _ => throw new NotSupportedException("The video output container is not supported.")
    };

    internal static bool RequiresHevc(uint width, uint height) => width > 4096 || height > 4096
        || ((ulong)(width + 15) / 16) * ((height + 15) / 16) > 36_864;

    internal static void PadFrameToEvenSize(Mat frame, Mat destination) =>
        Cv2.CopyMakeBorder(frame, destination, 0, frame.Height & 1, 0, frame.Width & 1, BorderTypes.Replicate);

    // 用缩小后的画面检测强烈的整体变化；不跨明显切镜头生成虚构过渡
    internal static bool IsSceneCut(Mat before, Mat after) {
        using var first = new Mat(); using var second = new Mat();
        Cv2.Resize(before, first, new Size(32, 32), 0, 0, InterpolationFlags.Area);
        Cv2.Resize(after, second, new Size(32, 32), 0, 0, InterpolationFlags.Area);
        return Cv2.Norm(first, second, NormTypes.L1) / (32 * 32 * 3) > 85;
    }

    internal static long GetOutputFrameCount(int sourceFrames, double sourceFps, double outputFps) =>
        checked((long)Math.Ceiling(sourceFrames * outputFps / sourceFps - 1e-9));

    internal static bool HasReadExpectedFrames(int count, VideoResolutionInfo info) {
        if (count <= 0) return false;
        if (count == info.FrameCount) return true;
        if (info.Media.ValueKind == System.Text.Json.JsonValueKind.Object
            && (VideoResolutionInfo.Number(info.PrimaryVideo, "nb_read_frames") > 0 || VideoResolutionInfo.Number(info.PrimaryVideo, "nb_frames") > 0)) return false;
        // WMV/ASF 等容器可能按时长估算帧数，尾部音频也可能多出少量时长
        // 帧数不符时核对实际解码时长，允许 100ms 或一帧误差，仍拒绝明显提前结束
        double tolerance = Math.Max(0.1, 1 / info.FramesPerSecond);
        return Math.Abs(count / info.FramesPerSecond - info.Duration.TotalSeconds) <= tolerance;
    }
}
