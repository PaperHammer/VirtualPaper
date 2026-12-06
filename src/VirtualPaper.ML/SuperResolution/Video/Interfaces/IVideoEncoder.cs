using OpenCvSharp;

namespace VirtualPaper.ML.SuperResolution.Video.Interfaces;

public interface IVideoEncoder {
    bool Supports(VideoEncodingOptions options);
    Task<bool> CanEncodeAsync(VideoEncodingOptions options, CancellationToken token = default);
    /// <summary>
    /// 仅后端不支持时返回 false；取消、帧处理或文件错误直接抛出，不触发其他后端
    /// 帧由调用方持有，推进枚举前需消费或复制当前帧；结束时必须释放枚举器
    /// </summary>
    Task<bool> TryEncodeAsync(string output, VideoEncodingOptions options, IEnumerable<Mat> frames, CancellationToken token = default);
}
