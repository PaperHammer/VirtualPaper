using Microsoft.Extensions.DependencyInjection;
using VirtualPaper.Common.Utils.Files;
using VirtualPaper.ML.FrameInterpolation.Interfaces;
using VirtualPaper.ML.Inference;
using VirtualPaper.ML.SuperResolution.Image;
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.ML.SuperResolution.Video;

namespace VirtualPaper.ML.SuperResolution;

/// <summary>统一编排图片和视频增强，每次操作独立持有参数、租约和进度订阅</summary>
public sealed class MediaEnhancementService : IMediaEnhancementService {
    public MediaEnhancementService(IInferenceModelProvider<ISuperResolutionModel>? models = null,
        IInferenceModelProvider<IFrameInterpolator>? interpolators = null, VideoEnhancementPipeline? video = null,
        bool allowHardwareAcceleration = true,
        [FromKeyedServices(EnhancementQuality.Fast)] IInferenceModelProvider<ISuperResolutionModel>? fastModels = null) {
        _models = models; _fastModels = fastModels; _interpolators = interpolators;
        _video = video ?? new VideoEnhancementPipeline(allowHardwareAcceleration);
    }

    public async Task RunAsync(MediaEnhancementRequest request, IProgress<MediaEnhancementProgress>? progress = null, CancellationToken token = default) {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.Quality)) throw new ArgumentOutOfRangeException(nameof(request), "Unknown enhancement quality.");
        token.ThrowIfCancellationRequested();
        if (!File.Exists(request.InputPath)) throw new FileNotFoundException("Input file not found.", request.InputPath);
        if (!SuperResolutionSizing.TryGetTargetSize(request.TargetWidth, request.TargetHeight, 1, out _, out _))
            throw new ArgumentOutOfRangeException(nameof(request), "The requested output size is invalid or too large.");
        if (Path.GetFullPath(request.InputPath).Equals(Path.GetFullPath(request.OutputPath), StringComparison.OrdinalIgnoreCase)
            || File.Exists(request.OutputPath)) throw new IOException("Enhancement output must be a new file.");

        // 排队后重新校验源文件；无效输入不占用或切换模型，视频清单只在本次操作中复用
        bool isVideo = VideoEnhancementRules.IsSupportedInput(request.InputPath);
        VideoResolutionInfo? sourceInfo = null;
        uint sourceWidth, sourceHeight;
        if (isVideo) {
            VideoEnhancementRules.ValidateOutputSettings(request.TargetWidth, request.TargetHeight,
                Path.GetExtension(request.OutputPath), request.OutputFrameRate);
            sourceInfo = await _video.ValidateSourceAsync(request.InputPath, token).ConfigureAwait(false);
            (sourceWidth, sourceHeight) = (sourceInfo.Width, sourceInfo.Height);
        }
        else (sourceWidth, sourceHeight) = await FileUtil.GetImageResolutionAsync(request.InputPath).WaitAsync(token).ConfigureAwait(false);
        if (!request.UseSuperResolution && (sourceWidth != request.TargetWidth || sourceHeight != request.TargetHeight))
            throw new ArgumentException("Processing without super resolution must keep the source dimensions.", nameof(request));
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(request.OutputPath))!);

        // 快速档仅作用于视频；图片、风格恢复和高清适配继续使用质量档
        var models = isVideo && request.Quality == EnhancementQuality.Fast ? _fastModels : _models;
        using var model = request.UseSuperResolution
            ? await (models ?? throw new InvalidOperationException("The requested super-resolution model provider is unavailable."))
                .AcquireAsync(request.UseGpu, token).ConfigureAwait(false) : null;
        using var interpolation = isVideo && request.UseFrameInterpolation
            ? await (_interpolators ?? throw new InvalidOperationException("A frame interpolation model provider is required."))
                .AcquireAsync(request.UseGpu, token).ConfigureAwait(false) : null;
        using var reporter = new OperationProgress(progress);
        reporter.Observe(model?.Model); reporter.Observe(interpolation?.Model);
        await Task.Run(() => {
            token.ThrowIfCancellationRequested();
            model?.Model.LoadModel();
            token.ThrowIfCancellationRequested();
            interpolation?.Model.LoadModel();
            token.ThrowIfCancellationRequested();
        }, token).ConfigureAwait(false);

        reporter.Report(0);
        if (isVideo) {
            await _video.RunAsync(model?.Model, request.InputPath, request.OutputPath, request.TargetWidth, request.TargetHeight,
                progress: reporter, outputFrameRate: request.OutputFrameRate, interpolator: interpolation?.Model,
                sourceInfo: sourceInfo, token: token).ConfigureAwait(false);
        }
        else {
            await Task.Run(() => ImageSuperResolution.RunAndSave(model?.Model, request.InputPath, request.OutputPath,
                request.TargetWidth, request.TargetHeight, token), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            reporter.Report(100);
        }
    }

    // 读取素材信息和编码预检不获取模型，不让缩略图或选择图片触发推理会话
    public Task<VideoResolutionInfo> ReadVideoInfoAsync(string path, string? previewPath = null, CancellationToken token = default) =>
        _video.ReadInfoAsync(path, previewPath, token);
    public Task<byte[]> ReadVideoThumbnailAsync(string path, int maxDimension = 192, CancellationToken token = default) =>
        _video.ReadThumbnailAsync(path, maxDimension, token);
    public Task<bool> CanEncodeVideoAsync(uint width, uint height, double frameRate, string? outputExtension = null, CancellationToken token = default) =>
        _video.CanEncodeAsync(width, height, frameRate, outputExtension, token);

    private sealed class OperationProgress(IProgress<MediaEnhancementProgress>? progress) : IProgress<double>, IDisposable {
        private readonly List<IInferenceStatusSource> _sources = [];
        private int _disposed;
        public void Report(double value) => progress?.Report(new(Percentage: value));
        internal void Observe(object? model) {
            if (progress == null || model is not IInferenceStatusSource source) return;
            _sources.Add(source);
            source.InferenceStateChanged += StateChanged;
            progress.Report(new(Inference: source.InferenceState));
        }
        private void StateChanged(object? sender, InferenceState state) {
            if (Volatile.Read(ref _disposed) == 0 && sender is IInferenceStatusSource source)
                progress?.Report(new(Inference: source.InferenceState));
        }
        public void Dispose() {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            foreach (var source in _sources) {
                source.InferenceStateChanged -= StateChanged;
                progress?.Report(new(Inference: source.InferenceState));
            }
        }
    }

    private readonly IInferenceModelProvider<ISuperResolutionModel>? _models;
    private readonly IInferenceModelProvider<ISuperResolutionModel>? _fastModels;
    private readonly IInferenceModelProvider<IFrameInterpolator>? _interpolators;
    private readonly VideoEnhancementPipeline _video;
}
