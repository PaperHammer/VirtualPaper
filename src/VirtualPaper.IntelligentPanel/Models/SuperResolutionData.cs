using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using VirtualPaper.Common.Utils.Files;
using VirtualPaper.ML.SuperResolution;
using VirtualPaper.ML.SuperResolution.Video;

namespace VirtualPaper.IntelligentPanel.Models {
    public class SuperResolutionData : IIntelliData {
        public Guid Id { get; } = Guid.NewGuid();

        public string SourceFilePath { get; }
        public string SourceFileSize { get; }
        public string SourceFileExt { get; }
        public uint Width { get; }
        public uint Height { get; }
        public string SourcePreviewPath => _sourcePreviewPath ?? SourceFilePath;
        public string? ResultPreviewPath => _resultPreviewPath ?? ResultFilePath;
        /// <summary>
        /// 增强模式
        /// </summary>
        public EnhanceMode Mode { get; }

        /// <summary>
        /// 放大倍率（QualityRestore 模式为 1）
        /// </summary>
        public int Magnification { get; }

        /// <summary>
        /// 目标宽度
        /// </summary>
        public uint TargetWidth { get; }

        /// <summary>
        /// 目标高度
        /// </summary>
        public uint TargetHeight { get; }

        /// <summary>实际输出尺寸，视频编码时可能在右侧和底部各补齐一像素</summary>
        public (uint Width, uint Height) OutputSize { get; }

        public bool UseGpu { get; }
        public double? SourceFrameRate { get; }
        public int? OutputFrameRate { get; }
        public bool UseFrameInterpolation { get; }
        public int? ResolutionPreset { get; }
        // 质量修复仍调用模型；只有倍率模式的 1× 直接保留原像素，可单独用于视频插帧
        public bool RequiresSuperResolution => Mode == EnhanceMode.QualityRestore || ResolutionPreset.HasValue || Magnification != Consts.Scale1x;

        // ── 结果 ──
        public string? ResultFilePath { get; private set; }
        public string? ResultResolution { get; private set; }
        public string? ResultFileSize { get; private set; }
        public string? ResultFileExt { get; private set; }

        public SuperResolutionData(
            string sourceFilePath,
            string sourceFileSize,
            string sourceFileExt,
            uint width,
            uint height,
            EnhanceMode mode,
            int magnification,
            uint targetWidth,
            uint targetHeight,
            bool useGpu = true, double? sourceFrameRate = null, int? outputFrameRate = null,
            bool useFrameInterpolation = false, int? resolutionPreset = null) {
            if (mode == EnhanceMode.SuperResolution && resolutionPreset == null && magnification == Consts.Scale8x && !useGpu)
                throw new ArgumentException("8x enhancement requires GPU acceleration to be selected.", nameof(useGpu));
            if (outputFrameRate is { } frameRate && !Consts.FrameRates.Contains(frameRate)) throw new ArgumentOutOfRangeException(nameof(outputFrameRate));
            if (resolutionPreset is { } preset && (preset < 0 || preset >= Consts.ResolutionPresets.Count)) throw new ArgumentOutOfRangeException(nameof(resolutionPreset));
            SourceFilePath = sourceFilePath;
            SourceFileSize = sourceFileSize;
            SourceFileExt = sourceFileExt;
            Width = width;
            Height = height;
            Mode = mode;
            Magnification = magnification;
            TargetWidth = targetWidth;
            TargetHeight = targetHeight;
            OutputSize = VideoEnhancementRules.IsSupportedInput(sourceFilePath)
                && VideoEnhancementRules.TryGetOutputSize(targetWidth, targetHeight, out uint outputWidth, out uint outputHeight)
                ? (outputWidth, outputHeight) : (targetWidth, targetHeight);
            UseGpu = useGpu;
            SourceFrameRate = sourceFrameRate;
            OutputFrameRate = outputFrameRate;
            UseFrameInterpolation = useFrameInterpolation;
            ResolutionPreset = resolutionPreset;
            ResultResolution = $"{OutputSize.Width} * {OutputSize.Height}";
            ResultFileExt = SourceFileExt;
        }

        public void SetResult(string resultFilePath) {
            ResultFilePath = resultFilePath;
            ResultFileExt = Path.GetExtension(resultFilePath);
            _resultPreviewPath = null;
            ResultFileSize = FileUtil.GetFileSize(resultFilePath);
        }

        public void SetPreviews(string? source, string? result) {
            _sourcePreviewPath = source;
            _resultPreviewPath = result;
        }

        private string? _sourcePreviewPath;
        private string? _resultPreviewPath;
    }
}
