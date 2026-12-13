using System;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils;
using VirtualPaper.Common.Utils.Files;
using VirtualPaper.ML.SuperResolution;
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.ML.SuperResolution.Video;
using VirtualPaper.IntelligentPanel.Models;
using VirtualPaper.Models.Mvvm;
using VirtualPaper.UIComponent;
using VirtualPaper.UIComponent.Utils;

namespace VirtualPaper.IntelligentPanel.ViewModels {
    public partial class SuperResolutionAddTaskViewModel : ObservableObject {
        internal ResettableCompletionSource<IIntelliData?>? IntelligentCTS { get; set; }

        public SuperResolutionAddTaskViewModel(IMediaEnhancementService mediaEnhancement, UiHardwareAccelerationPolicy? acceleration = null) {
            ArgumentNullException.ThrowIfNull(mediaEnhancement);
            _mediaEnhancement = mediaEnhancement;
            ShowGpuOptions = acceleration?.IsEnabled == true;
            _useGpu = ShowGpuOptions;
        }

        public bool ShowGpuOptions { get; }
        public bool IsVideoSource => VideoEnhancementRules.IsSupportedInput(SourceFilePath);
        public bool ShowVideoQualityOptions => IsVideoSource && (IsQualityRestoreMode || IsResolutionSizeMode || SelectedMagnification != Consts.Scale1x);
        public int SelectedQualityIndex {
            get => _selectedQualityIndex;
            set {
                if (value is < 0 or > 1 || _selectedQualityIndex == value) return;
                _selectedQualityIndex = value;
                OnPropertyChanged();
            }
        }
        private int _selectedQualityIndex;
        public string? SourceFrameRateText => _sourceVideoFrameRate is { } fps
            ? string.Format(CultureInfo.CurrentCulture, LanguageUtil.GetI18n(Constants.I18n.Intelligent_Enhance_FrameRateValue), fps) : null;
        public int SelectedFrameRateIndex {
            get => _selectedFrameRateIndex;
            set {
                if (value < 0 || value > Consts.FrameRates.Count || _selectedFrameRateIndex == value) return;
                _selectedFrameRateIndex = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(OutputFrameRate));
                OnPropertyChanged(nameof(CanInterpolateFrameRate));
                UpdateOutputResolutionText();
                UpdateNextEnable();
            }
        }
        public int? OutputFrameRate => SelectedFrameRateIndex == 0 ? null : Consts.FrameRates[SelectedFrameRateIndex - 1];
        public bool CanInterpolateFrameRate => IsVideoSource && _sourceVideoFrameRate is > 0
            && OutputFrameRate is { } fps && fps > _sourceVideoFrameRate.Value + 1e-6;
        public bool UseFrameInterpolation {
            get => _useFrameInterpolation;
            set { _useFrameInterpolation = value; OnPropertyChanged(); }
        }
        public int SelectedSizeModeIndex {
            get => _selectedSizeModeIndex;
            set {
                if (value is < 0 or > 1 || value == _selectedSizeModeIndex) return;
                _selectedSizeModeIndex = value;
                OnPropertyChanged(); OnPropertyChanged(nameof(IsScaleSizeMode)); OnPropertyChanged(nameof(IsResolutionSizeMode));
                UpdateOutputResolutionText(); UpdateNextEnable();
            }
        }
        public bool IsScaleSizeMode => SelectedSizeModeIndex == 0;
        public bool IsResolutionSizeMode => SelectedSizeModeIndex == 1;
        public int SelectedResolutionPreset {
            get => _selectedResolutionPreset;
            set {
                if (value < 0 || value >= Consts.ResolutionPresets.Count || value == _selectedResolutionPreset) return;
                _selectedResolutionPreset = value;
                OnPropertyChanged(); UpdateOutputResolutionText(); UpdateNextEnable();
            }
        }
        public bool CanUse8x => ShowGpuOptions && UseGpu;
        public bool HasCpuProcessingHint => IsVideoSource && !UseGpu
            && TryGetTargetSize(out uint width, out uint height) && (ulong)width * height >= Consts.CpuProcessingHintMinPixels;
        public bool HasOutputSizeWarning => !string.IsNullOrEmpty(SourceFilePath) && _sourceFileWidth > 0
            && _sourceFileHeight > 0 && (!TryGetTargetSize(out _, out _) || _videoEncoderUnavailable);
        public string OutputSizeWarningText => _videoEncoderUnavailable
            ? LanguageUtil.GetI18n(Constants.I18n.Intelligent_Enhance_VideoEncoderWarning)
            : VideoEnhancementRules.IsSupportedInput(SourceFilePath)
                ? string.Format(CultureInfo.CurrentCulture, LanguageUtil.GetI18n(Constants.I18n.Intelligent_Enhance_VideoOutputLimit),
                    VideoEnhancementRules.MaxOutputDimension, VideoEnhancementRules.MaxOutputMacroblocks * 256d / 1_000_000)
                : LanguageUtil.GetI18n(Constants.I18n.Intelligent_Enhance_OutputSizeWarning);
        public bool IsCheckingVideoEncoder {
            get => _isCheckingVideoEncoder;
            private set { _isCheckingVideoEncoder = value; OnPropertyChanged(); UpdateNextEnable(); }
        }
        public string? SourcePreviewPath => _sourcePreviewPath ?? SourceFilePath;
        public bool UseGpu {
            get => _useGpu;
            set {
                value &= ShowGpuOptions;
                if (_useGpu == value) return;
                _useGpu = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanUse8x));
                if (!value && IsMag8x) IsMag4x = true;
                OnPropertyChanged(nameof(HasCpuProcessingHint));
            }
        }

        #region card_component
        public Action? CardUIStateChanged { get; set; }
        public string PreviousStepBtnText { get; private set; } = string.Empty;
        public string NextStepBtnText { get; private set; } = string.Empty;
        public bool BtnVisible { get; private set; } = false;

        private bool _isNextEnable;
        public bool IsNextEnable {
            get { return _isNextEnable; }
            set { _isNextEnable = value; CardUIStateChanged?.Invoke(); }
        }

        public void UpdateCardComponentUI() {
            PreviousStepBtnText = LanguageUtil.GetI18n(Constants.I18n.Text_Cancel);
            NextStepBtnText = LanguageUtil.GetI18n(Constants.I18n.Text_Confirm);

            BtnVisible = true;
            CardUIStateChanged?.Invoke();
        }

        public async Task OnNextStepClickedAsync() {
            if (string.IsNullOrEmpty(SourceFilePath) || IsCheckingVideoEncoder || _videoEncoderUnavailable) return;

            if (!TryGetTargetSize(out uint targetWidth, out uint targetHeight)) return;
            if (VideoEnhancementRules.IsSupportedInput(SourceFilePath) && _sourceVideoFrameRate is { } frameRate) {
                using var check = new CancellationTokenSource();
                _encoderValidation = check;
                IsCheckingVideoEncoder = true;
                try {
                    bool supported = await _mediaEnhancement.CanEncodeVideoAsync(targetWidth, targetHeight, OutputFrameRate ?? frameRate,
                        outputExtension: Path.GetExtension(SourceFilePath), token: check.Token);
                    check.Token.ThrowIfCancellationRequested();
                    if (!supported) {
                        _videoEncoderUnavailable = true;
                        OnPropertyChanged(nameof(HasOutputSizeWarning));
                        OnPropertyChanged(nameof(OutputSizeWarningText));
                        return;
                    }
                }
                catch (OperationCanceledException) when (check.IsCancellationRequested) { return; }
                catch (Exception ex) { GlobalMessageUtil.ShowException(ex); return; }
                finally { _encoderValidation = null; IsCheckingVideoEncoder = false; }
            }
            EnhanceMode mode;
            int magnification;

            if (IsQualityRestoreMode) {
                mode = EnhanceMode.QualityRestore;
                magnification = 1;
            }
            else {
                mode = EnhanceMode.SuperResolution;
                magnification = SelectedMagnification;
            }

            var input = new SuperResolutionData(
                SourceFilePath,
                SourceFileSize!,
                SourceFileExt!,
                _sourceFileWidth,
                _sourceFileHeight,
                mode,
                magnification,
                targetWidth,
                targetHeight,
                UseGpu, _sourceVideoFrameRate, IsVideoSource ? OutputFrameRate : null,
                CanInterpolateFrameRate && UseFrameInterpolation, IsResolutionSizeMode && !IsQualityRestoreMode ? SelectedResolutionPreset : null,
                SelectedQualityIndex == 1 ? EnhancementQuality.Fast : EnhancementQuality.Quality);

            IntelligentCTS?.TrySetResult(input);
        }

        public async Task OnPreviousStepClickedAsync() {
            IntelligentCTS?.TrySetResult(null);
        }
        #endregion

        #region source image
        private string? _sourceFilePath;
        public string? SourceFilePath {
            get { return _sourceFilePath; }
            set {
                _sourceFilePath = value;
                if (!IsVideoSource) SelectedQualityIndex = 0;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SourcePreviewPath));
                OnPropertyChanged(nameof(SourceFrameRateText));
                OnPropertyChanged(nameof(IsVideoSource));
                OnPropertyChanged(nameof(CanInterpolateFrameRate));
                UpdateOutputResolutionText();
                UpdateNextEnable();
            }
        }

        private string? _sourceFileSize;
        public string? SourceFileSize {
            get { return _sourceFileSize; }
            set { _sourceFileSize = value; OnPropertyChanged(); }
        }

        private string? _sourceFileExt;
        public string? SourceFileExt {
            get { return _sourceFileExt; }
            set { _sourceFileExt = value; OnPropertyChanged(); }
        }

        private string? _sourceFileResolution;
        public string? SourceFileResolution {
            get { return _sourceFileResolution; }
            set { _sourceFileResolution = value; OnPropertyChanged(); }
        }

        private uint _sourceFileWidth;
        private uint _sourceFileHeight;

        /// <summary>
        /// 设置已读取的素材尺寸及视频帧率；由 <see cref="SourceFilePath"/> setter 触发输出校验
        /// </summary>
        internal void SetSourceSize(uint width, uint height, double? frameRate = null) {
            _sourceFileWidth = width;
            _sourceFileHeight = height;
            _sourceVideoFrameRate = frameRate;
        }
        #endregion

        #region enhance mode
        private bool _isQualityRestoreMode;
        public bool IsQualityRestoreMode {
            get { return _isQualityRestoreMode; }
            set {
                if (_isQualityRestoreMode == value) return;
                _isQualityRestoreMode = value;
                OnPropertyChanged();
                if (value) {
                    IsSuperResolutionMode = false;
                }
                UpdateOutputResolutionText();
                UpdateNextEnable();
            }
        }

        private bool _isSuperResolutionMode = true;
        public bool IsSuperResolutionMode {
            get { return _isSuperResolutionMode; }
            set {
                if (_isSuperResolutionMode == value) return;
                _isSuperResolutionMode = value;
                OnPropertyChanged();
                if (value) {
                    IsQualityRestoreMode = false;
                }
                UpdateOutputResolutionText();
                UpdateNextEnable();
            }
        }
        #endregion

        #region magnification
        private bool _isMag1x;
        public bool IsMag1x {
            get => _isMag1x;
            set {
                if (_isMag1x == value) return;
                _isMag1x = value;
                OnPropertyChanged();
                if (value) {
                    _isMag2x = _isMag4x = _isMag8x = false;
                    OnPropertyChanged(nameof(IsMag2x)); OnPropertyChanged(nameof(IsMag4x)); OnPropertyChanged(nameof(IsMag8x));
                    SelectedMagnification = Consts.Scale1x;
                }
            }
        }

        private bool _isMag2x = true;
        public bool IsMag2x {
            get { return _isMag2x; }
            set {
                if (_isMag2x == value) return;
                _isMag2x = value;
                OnPropertyChanged();
                if (value) {
                    _isMag4x = false;
                    OnPropertyChanged(nameof(IsMag4x));
                    _isMag1x = false;
                    OnPropertyChanged(nameof(IsMag1x));
                    _isMag8x = false;
                    OnPropertyChanged(nameof(IsMag8x));
                    SelectedMagnification = Consts.Scale2x;
                }
            }
        }

        private bool _isMag4x;
        public bool IsMag4x {
            get { return _isMag4x; }
            set {
                if (_isMag4x == value) return;
                _isMag4x = value;
                OnPropertyChanged();
                if (value) {
                    _isMag2x = false;
                    OnPropertyChanged(nameof(IsMag2x));
                    _isMag1x = false;
                    OnPropertyChanged(nameof(IsMag1x));
                    _isMag8x = false;
                    OnPropertyChanged(nameof(IsMag8x));
                    SelectedMagnification = Consts.Scale4x;
                }
            }
        }

        private int _selectedMagnification = Consts.Scale2x;
        private bool _isMag8x;
        public bool IsMag8x {
            get => _isMag8x;
            set {
                if (_isMag8x == value || value && !CanUse8x) return;
                _isMag8x = value;
                OnPropertyChanged();
                if (value) {
                    _isMag1x = _isMag2x = _isMag4x = false;
                    OnPropertyChanged(nameof(IsMag1x)); OnPropertyChanged(nameof(IsMag2x)); OnPropertyChanged(nameof(IsMag4x));
                    SelectedMagnification = Consts.Scale8x;
                }
            }
        }

        public int SelectedMagnification {
            get { return _selectedMagnification; }
            private set {
                if (_selectedMagnification == value) return;
                _selectedMagnification = value;
                OnPropertyChanged();
                UpdateOutputResolutionText();
                UpdateNextEnable();
            }
        }
        #endregion

        #region output preview
        private string? _outputResolutionText;
        public string? OutputResolutionText {
            get { return _outputResolutionText; }
            set { _outputResolutionText = value; OnPropertyChanged(); }
        }

        private void UpdateOutputResolutionText() {
            OnPropertyChanged(nameof(ShowVideoQualityOptions));
            _encoderValidation?.Cancel(); // 素材、模式或倍率变化后不能提交旧的检查结果
            _videoEncoderUnavailable = false;
            OnPropertyChanged(nameof(HasOutputSizeWarning));
            OnPropertyChanged(nameof(OutputSizeWarningText));
            OnPropertyChanged(nameof(HasCpuProcessingHint));
            if (!TryGetTargetSize(out uint width, out uint height)) {
                OutputResolutionText = null;
                return;
            }
            if (IsVideoSource) VideoEnhancementRules.TryGetOutputSize(width, height, out width, out height);
            OutputResolutionText = $"{width} * {height}";
        }

        private bool TryGetTargetSize(out uint width, out uint height) {
            bool valid = !IsQualityRestoreMode && IsResolutionSizeMode
                ? SuperResolutionSizing.TryGetPresetTargetSize(_sourceFileWidth, _sourceFileHeight, SelectedResolutionPreset, out width, out height)
                : SuperResolutionSizing.TryGetTargetSize(_sourceFileWidth, _sourceFileHeight,
                    IsQualityRestoreMode ? 1 : SelectedMagnification, out width, out height);
            return valid && (!IsVideoSource || VideoEnhancementRules.IsOutputSizeSupported(width, height));
        }
        #endregion

        #region validation
        private void UpdateNextEnable() {
            IsNextEnable = !string.IsNullOrEmpty(SourceFilePath)
                && !IsCheckingVideoEncoder && !_videoEncoderUnavailable
                && TryGetTargetSize(out _, out _) && (!IsScaleSizeMode || SelectedMagnification != Consts.Scale8x || IsQualityRestoreMode || CanUse8x);
        }
        #endregion

        #region actions
        public async Task SelectSourceImageAsync() {
            if (_isSelectingSource) return;
            _isSelectingSource = true;
            using var selection = new CancellationTokenSource();
            _sourceSelection = selection;
            try {
                var storage = await WindowsStoragePickers.PickFilesAsync(
                    WindowConsts.WindowHandle, GetSourceFileTypeChoices());
                if (storage == null || storage.Length < 1) return;

                string filePath = storage[0].Path;

                bool video = VideoEnhancementRules.IsSupportedInput(filePath);
                // 视频由实际解码和媒体轨道读取校验；普通壁纸库的文件类型范围保持独立
                if (!video && FileFilter.GetFileTypeFroImageAI(filePath) != FileType.FImageAI) {
                    GlobalMessageUtil.ShowError(LanguageUtil.GetI18n(Constants.I18n.Text_Error_InvalidFile));
                    return;
                }

                uint width, height;
                double? frameRate = null;
                string? preview = null;
                if (video) {
                    Directory.CreateDirectory(Constants.CommonPaths.TempDir);
                    preview = Path.Combine(Constants.CommonPaths.TempDir, $"video-preview-{Guid.NewGuid():N}.png");
                    try {
                        var info = await _mediaEnhancement.ReadVideoInfoAsync(filePath, preview, selection.Token);
                        selection.Token.ThrowIfCancellationRequested();
                        width = info.Width; height = info.Height;
                        frameRate = info.FramesPerSecond;
                    }
                    catch { _ = FileUtil.TryDeleteFileAsync(preview); throw; }
                }
                else (width, height) = await FileUtil.GetImageResolutionAsync(filePath).WaitAsync(selection.Token);
                selection.Token.ThrowIfCancellationRequested();
                if (_ownedPreview != null) _ = FileUtil.TryDeleteFileAsync(_ownedPreview);
                _ownedPreview = preview;
                _sourcePreviewPath = preview;
                SetSourceSize(width, height, frameRate);
                SourceFilePath = filePath;
                SourceFileExt = Path.GetExtension(filePath)?.ToLowerInvariant();
                SourceFileSize = FileUtil.GetFileSize(filePath);
                SourceFileResolution = $"{width} * {height}";

                UpdateOutputResolutionText();
                UpdateNextEnable();
            }
            catch (OperationCanceledException) when (selection.IsCancellationRequested) { }
            catch (Exception ex) { GlobalMessageUtil.ShowException(ex); }
            finally { _sourceSelection = null; _isSelectingSource = false; }
        }
        #endregion

        internal static Dictionary<string, string[]> GetSourceFileTypeChoices() {
            string[] images = FileFilter.FileTypeToExtension[FileType.FImageAI];
            string[] videos = VideoEnhancementRules.SupportedInputExtensions.ToArray();
            return new() {
                [LanguageUtil.GetI18n(Constants.I18n.Intelligent_Enhance_AllFiles)] = [.. images, .. videos],
                [LanguageUtil.GetI18n(Constants.I18n.Intelligent_Enhance_ImageFiles)] = images,
                [LanguageUtil.GetI18n(Constants.I18n.Intelligent_Enhance_VideoFiles)] = videos
            };
        }

        #region clean
        public void Clean() {
            _sourceSelection?.Cancel();
            _encoderValidation?.Cancel();
            _sourceVideoFrameRate = null;
            SelectedFrameRateIndex = 0;
            SelectedQualityIndex = 0;
            SelectedSizeModeIndex = SelectedResolutionPreset = 0;
            UseFrameInterpolation = true;
            _sourcePreviewPath = null;
            if (_ownedPreview != null) _ = FileUtil.TryDeleteFileAsync(_ownedPreview);
            _ownedPreview = null;
            SourceFilePath = null;
            SourceFileSize = null;
            SourceFileExt = null;
            SourceFileResolution = null;
            _sourceFileWidth = 0;
            _sourceFileHeight = 0;

            IsQualityRestoreMode = false;
            IsSuperResolutionMode = true;
            IsMag2x = true;
            IsMag1x = false;
            IsMag4x = false;
            IsMag8x = false;

            OutputResolutionText = null;
            IsNextEnable = false;
            UseGpu = ShowGpuOptions;
        }
        #endregion

        private bool _useGpu;
        private string? _ownedPreview, _sourcePreviewPath;
        private bool _isSelectingSource;
        private CancellationTokenSource? _sourceSelection;
        private CancellationTokenSource? _encoderValidation;
        private double? _sourceVideoFrameRate;
        private bool _isCheckingVideoEncoder, _videoEncoderUnavailable;
        private int _selectedFrameRateIndex;
        private int _selectedSizeModeIndex, _selectedResolutionPreset;
        private bool _useFrameInterpolation = true;
        private readonly IMediaEnhancementService _mediaEnhancement;
    }
}
