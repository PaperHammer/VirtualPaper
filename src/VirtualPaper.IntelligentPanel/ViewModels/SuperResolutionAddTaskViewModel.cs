using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils;
using VirtualPaper.Common.Utils.Files;
using VirtualPaper.Common.Utils.Storage;
using VirtualPaper.ML.SuperResolution;
using VirtualPaper.IntelligentPanel.Models;
using VirtualPaper.Models.Mvvm;
using VirtualPaper.UIComponent;
using VirtualPaper.UIComponent.Utils;

namespace VirtualPaper.IntelligentPanel.ViewModels {
    public partial class SuperResolutionAddTaskViewModel : ObservableObject {
        internal ResettableCompletionSource<IIntelliData?>? IntelligentCTS { get; set; }

        public SuperResolutionAddTaskViewModel(UiHardwareAccelerationPolicy? acceleration = null) {
            ShowGpuOptions = acceleration?.IsEnabled == true;
            _useGpu = ShowGpuOptions;
        }

        public bool ShowGpuOptions { get; }
        public bool CanUse8x => ShowGpuOptions && UseGpu;
        public bool HasOutputSizeWarning => !string.IsNullOrEmpty(SourceFilePath) && _sourceFileWidth > 0
            && _sourceFileHeight > 0 && !TryGetTargetSize(out _, out _);
        public string? SourcePreviewPath => _sourcePreviewPath ?? (IsVideo ? null : SourceFilePath);
        public bool IsVideo => Path.GetExtension(SourceFilePath)?.Equals(".mp4", StringComparison.OrdinalIgnoreCase) == true;
        public bool UseGpu {
            get => _useGpu;
            set {
                value &= ShowGpuOptions;
                if (_useGpu == value) return;
                _useGpu = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanUse8x));
                if (!value && IsMag8x) IsMag4x = true;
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
            if (string.IsNullOrEmpty(SourceFilePath)) return;

            if (!TryGetTargetSize(out uint targetWidth, out uint targetHeight)) return;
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
                UseGpu);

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
                OnPropertyChanged();
                OnPropertyChanged(nameof(SourcePreviewPath));
                OnPropertyChanged(nameof(IsVideo));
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
        /// 供测试注入图片宽高，绕过文件选择器。
        /// 注入后需调用 <see cref="SourceFilePath"/> setter 以触发 OutputResolutionText / IsNextEnable 更新。
        /// </summary>
        internal void SetSourceSize(uint width, uint height) {
            _sourceFileWidth = width;
            _sourceFileHeight = height;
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
                    _isMag8x = false;
                    OnPropertyChanged(nameof(IsMag8x));
                    SelectedMagnification = 2;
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
                    _isMag8x = false;
                    OnPropertyChanged(nameof(IsMag8x));
                    SelectedMagnification = 4;
                }
            }
        }

        private int _selectedMagnification = 2;
        private bool _isMag8x;
        public bool IsMag8x {
            get => _isMag8x;
            set {
                if (_isMag8x == value || value && !CanUse8x) return;
                _isMag8x = value;
                OnPropertyChanged();
                if (value) {
                    _isMag2x = _isMag4x = false;
                    OnPropertyChanged(nameof(IsMag2x)); OnPropertyChanged(nameof(IsMag4x));
                    SelectedMagnification = 8;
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
            OnPropertyChanged(nameof(HasOutputSizeWarning));
            if (!TryGetTargetSize(out uint width, out uint height)) {
                OutputResolutionText = null;
                return;
            }
            OutputResolutionText = $"{width} * {height}";
        }

        private bool TryGetTargetSize(out uint width, out uint height) =>
            SuperResolutionPipeline.TryGetTargetSize(_sourceFileWidth, _sourceFileHeight,
                IsQualityRestoreMode ? 1 : SelectedMagnification, out width, out height)
            && (!IsVideo || width % 2 == 0 && height % 2 == 0);
        #endregion

        #region validation
        private void UpdateNextEnable() {
            IsNextEnable = !string.IsNullOrEmpty(SourceFilePath)
                && TryGetTargetSize(out _, out _) && (SelectedMagnification != 8 || IsQualityRestoreMode || CanUse8x);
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
                    WindowConsts.WindowHandle,
                    [.. FileFilter.FileTypeToExtension[FileType.FImageAI], ".mp4"]);
                if (storage == null || storage.Length < 1) return;

                string filePath = storage[0].Path;

                bool video = Path.GetExtension(filePath).Equals(".mp4", StringComparison.OrdinalIgnoreCase);
                if (FileFilter.GetFileTypeFroImageAI(filePath) != (video ? FileType.FVideo : FileType.FImageAI)) {
                    GlobalMessageUtil.ShowError(LanguageUtil.GetI18n(Constants.I18n.Text_Error_InvalidFile));
                    return;
                }

                uint width, height;
                string? preview = null;
                if (video) {
                    Directory.CreateDirectory(Constants.CommonPaths.TempDir);
                    preview = Path.Combine(Constants.CommonPaths.TempDir, $"video-preview-{Guid.NewGuid():N}.png");
                    try {
                        var info = await VideoSuperResolution.ReadInfoAsync(filePath, preview, selection.Token);
                        selection.Token.ThrowIfCancellationRequested();
                        width = info.Width; height = info.Height;
                    }
                    catch { _ = FileUtil.TryDeleteFileAsync(preview); throw; }
                }
                else (width, height) = await FileUtil.GetImageResolutionAsync(filePath).WaitAsync(selection.Token);
                selection.Token.ThrowIfCancellationRequested();
                if (_ownedPreview != null) _ = FileUtil.TryDeleteFileAsync(_ownedPreview);
                _ownedPreview = preview;
                _sourcePreviewPath = preview ?? filePath;
                _sourceFileWidth = width;
                _sourceFileHeight = height;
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

        #region clean
        public void Clean() {
            _sourceSelection?.Cancel();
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
    }
}
