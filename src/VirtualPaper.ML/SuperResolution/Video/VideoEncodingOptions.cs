namespace VirtualPaper.ML.SuperResolution.Video;

public enum VideoCodec { H264, Hevc }

/// <summary>实际编码尺寸与格式，不携带 AI 模型或推理设备选择</summary>
// AllowHardwareAcceleration 来自全局硬件加速开关，与 AI 任务的 UseGpu 选择独立
public sealed record VideoEncodingOptions(uint Width, uint Height, double FrameRate, VideoCodec Codec = VideoCodec.H264, string OutputExtension = ".mp4", bool AllowHardwareAcceleration = true) {
    // 正式编码携带源文件与清单以复制其他轨道；独立预检同时留空
    internal string? SourcePath { get; init; }
    internal VideoResolutionInfo? Source { get; init; }
    internal static VideoEncodingOptions ForOutput(uint width, uint height, double frameRate, string extension, bool allowHardwareAcceleration = true) =>
        new(width, height, frameRate, VideoEnhancementRules.RequiresHevc(width, height) ? VideoCodec.Hevc : VideoCodec.H264, extension, allowHardwareAcceleration);
    public bool IsContainerSupported => SupportsContainer(Codec, OutputExtension);

    // 不同输出编码允许使用哪些输出文件类型
    // H.264：MP4、M4V、MOV、MKV、AVI、WMV、ASF、3GP、3G2
    // HEVC：MP4、M4V、MOV、MKV
    internal static bool SupportsContainer(VideoCodec codec, string extension) =>
        (codec is VideoCodec.H264 or VideoCodec.Hevc) && VideoEnhancementRules.IsSupportedInput("output" + extension)
        && (codec == VideoCodec.H264 || extension.ToLowerInvariant() is ".mp4" or ".m4v" or ".mov" or ".mkv");
}
