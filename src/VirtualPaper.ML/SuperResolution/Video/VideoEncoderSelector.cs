using OpenCvSharp;
using VirtualPaper.ML.SuperResolution.Video.Interfaces;

namespace VirtualPaper.ML.SuperResolution.Video;

/// <summary>按注入顺序选择后端；只在明确不支持时回退，不重试处理失败</summary>
public sealed class VideoEncoderSelector(IEnumerable<IVideoEncoder> encoders) {
    private readonly IVideoEncoder[] _encoders = encoders.ToArray();

    // 预检包含黑帧分配与原生进程启动，放到后台执行，避免阻塞界面
    public Task<bool> CanEncodeAsync(uint width, uint height, double frameRate, CancellationToken token = default, string? outputExtension = null, bool allowHardwareAcceleration = true) => Task.Run(async () => {
        token.ThrowIfCancellationRequested();
        if (!VideoEnhancementRules.TryGetOutputSize(width, height, out width, out height)
            || !double.IsFinite(frameRate) || frameRate <= 0) return false;
        var options = VideoEncodingOptions.ForOutput(width, height, frameRate, outputExtension ?? ".mp4", allowHardwareAcceleration);
        if (!options.IsContainerSupported) return false;
        foreach (var encoder in _encoders) {
            token.ThrowIfCancellationRequested();
            if (!encoder.Supports(options)) continue;
            bool available = await encoder.CanEncodeAsync(options, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (available) return true;
        }
        token.ThrowIfCancellationRequested();
        return false;
    }, token);

    public async Task EncodeAsync(string output, VideoEncodingOptions options, IEnumerable<Mat> frames, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        if (File.Exists(output)) throw new IOException("Video encoding output must be a new file.");
        if (options.IsContainerSupported) {
            foreach (var encoder in _encoders) {
                token.ThrowIfCancellationRequested();
                if (!encoder.Supports(options)) continue;
                bool encoded = await encoder.TryEncodeAsync(output, options, frames, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (encoded) return;
                // 每个后端重新枚举帧流；只在明确不支持时清理本次临时输出并尝试下一个
                if (File.Exists(output)) File.Delete(output);
            }
        }
        token.ThrowIfCancellationRequested();
        throw new NotSupportedException(FormattableString.Invariant($"No video encoder supports {options.Width}x{options.Height} at {options.FrameRate:0.###} fps in {options.OutputExtension}."));
    }
}
