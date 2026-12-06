using OpenCvSharp;

namespace VirtualPaper.ML.SuperResolution.Video.Interfaces;

public interface IVideoReader {
    /// <summary>读取媒体清单；countPackets 为 true 时完整扫描包，用于成品校验</summary>
    Task<VideoResolutionInfo> ReadInfoAsync(string path, string? previewPath = null, CancellationToken token = default, bool countPackets = false);
    Task<byte[]> ReadThumbnailAsync(string path, int maxDimension = 192, CancellationToken token = default);
    IVideoFrameReader OpenFrames(string path, VideoResolutionInfo info);
}

/// <summary>每次处理独立持有的读取会话，像素写入调用方拥有的 Mat，避免逐帧分配</summary>
public interface IVideoFrameReader : IDisposable {
    bool Read(Mat destination, CancellationToken token = default);
}
