using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.Common.Utils.Files;
using VirtualPaper.Common.Utils.Storage;
using VirtualPaper.IntelligentPanel.Models;
using VirtualPaper.IntelligentPanel.Services;
using VirtualPaper.ML.SuperResolution;
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.ML.SuperResolution.Video;
using VirtualPaper.ML.Inference;
using VirtualPaper.ML.FrameInterpolation.Interfaces;
using VirtualPaper.Models.Mvvm;
using VirtualPaper.UIComponent;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.UIComponent.Utils.PanelBus.WpSettingsArgs;

namespace VirtualPaper.IntelligentPanel.ViewModels {
    public partial class SuperResolutionViewModel : ObservableObject, IDisposable {
        public readonly ObservableCollection<SuperResolutionTaskItem> Tasks = [];

        private bool _hasTasks;
        public bool HasTasks {
            get => _hasTasks;
            set {
                if (_hasTasks == value) return;

                _hasTasks = value;
                OnPropertyChanged();
            }
        }

        public SuperResolutionViewModel(SuperResolutionPipeline? pipeline = null) {
            _pipeline = pipeline ?? new SuperResolutionPipeline();
            InitEvent();
        }

        private void InitEvent() {
            Tasks.CollectionChanged += OnTasksCollectionChanged;
            LanguageUtil.LanguageUpdated += OnLanguageUpdated;
        }

        private void OnLanguageUpdated(object? sender, EventArgs args) {
            foreach (var task in Tasks) task.RefreshLanguage();
        }

        internal bool IsClosing { get; set; }

        internal bool AddTask(SuperResolutionData data) {
            if (IsClosing || _disposed || data == null || string.IsNullOrEmpty(data.SourceFilePath)) return false;

            var taskItem = new SuperResolutionTaskItem(data);
            taskItem.RemoveCommand = new RelayCommand(() => RemoveTask(taskItem), () => !taskItem.IsPreserving);
            taskItem.PreviewCommand = new RelayCommand(async () => await PreviewResultAsync(taskItem), () => taskItem.IsCompleted);
            taskItem.CompareCommand = new RelayCommand(async () => await CompareResultAsync(taskItem), () => taskItem.IsCompleted);
            taskItem.SaveCommand = new RelayCommand(async () => await SaveResultAsync(taskItem), () => taskItem.IsCompleted && !taskItem.IsPreserving);
            taskItem.ImportCommand = new RelayCommand(() => ImportResult(taskItem), () => taskItem.IsCompleted && !taskItem.IsPreserving && CanImportResult(taskItem.Data.ResultFilePath));

            Tasks.Add(taskItem);
            taskItem.Execution = ProcessTaskAsync(taskItem);

            return true;
        }

        private async Task ProcessTaskAsync(SuperResolutionTaskItem taskItem) {
            var ct = taskItem.Cts.Token;
            string? tempDir = null;

            taskItem.Status = TaskStatus.WaitingToRun;

            try {
                // ── 等待信号量（排队阶段，可取消）──
                await _concurrencyGate.WaitAsync(ct);
            }
            catch (OperationCanceledException) {
                // 还没拿到信号量就被取消了（排队中删除），无需 Release
                taskItem.Status = TaskStatus.Canceled;
                CleanupTaskFiles(taskItem, tempDir);
                return;
            }

            try {
                ct.ThrowIfCancellationRequested();

                var data = taskItem.Data;
                taskItem.Status = TaskStatus.Running;
                // 排队结束后重新校验，文件可能已被删除或修改；校验失败不占用或切换模型
                if (!File.Exists(data.SourceFilePath)) throw new FileNotFoundException("Input file not found.", data.SourceFilePath);
                // 最终尺寸已包含倍率，图片和视频先共用尺寸校验，避免再次放大
                if (!SuperResolutionSizing.TryGetTargetSize(data.TargetWidth, data.TargetHeight, 1, out _, out _))
                    throw new ArgumentOutOfRangeException(nameof(data.TargetWidth), "The requested output size is invalid or too large.");
                string ext = Path.GetExtension(data.SourceFilePath);

                bool isVideo = VideoEnhancementRules.IsSupportedInput(data.SourceFilePath);
                // 视频再补充更严格的编码尺寸、帧率与容器限制
                if (isVideo) VideoEnhancementRules.ValidateOutputSettings(data.TargetWidth, data.TargetHeight, ext, data.OutputFrameRate);
                // 在占用模型前验证可读性；视频清单与首帧校验随后复用于处理链路
                if (!isVideo) await FileUtil.GetImageResolutionAsync(data.SourceFilePath);
                var sourceInfo = isVideo ? await _pipeline.Video.ValidateSourceAsync(data.SourceFilePath, ct) : null;

                ct.ThrowIfCancellationRequested();
                tempDir = Path.Combine(Constants.CommonPaths.TempDir, Path.GetRandomFileName());
                Directory.CreateDirectory(tempDir);
                taskItem.WorkingDirectory = tempDir;

                string outputPath = Path.Combine(tempDir, $"upscaled{ext}");
                ct.ThrowIfCancellationRequested();
                using var model = data.RequiresSuperResolution
                    ? await AppServiceLocator.Services.GetRequiredService<IInferenceModelProvider<ISuperResolution>>().AcquireAsync(data.UseGpu, ct)
                    : null;
                using var interpolation = isVideo && data.UseFrameInterpolation
                    ? await AppServiceLocator.Services.GetRequiredService<IInferenceModelProvider<IFrameInterpolator>>().AcquireAsync(data.UseGpu, ct)
                    : null;
                ct.ThrowIfCancellationRequested();

                var superResolution = model?.Model;
                using (superResolution == null ? null : taskItem.ObserveInference(superResolution)) {
                    using var interpolationObservation = interpolation == null ? null : taskItem.ObserveInference(interpolation.Model);
                    await Task.Run(() => {
                        ct.ThrowIfCancellationRequested();

                        superResolution?.LoadModel();
                        interpolation?.Model.LoadModel();

                        ct.ThrowIfCancellationRequested();
                    }, ct);

                    taskItem.IsIndeterminate = !isVideo;
                    taskItem.BeginProgressTiming();
                    var progress = new Progress<double>(value => taskItem.Progress = value);
                    await _pipeline.RunAsync(superResolution, data.SourceFilePath, outputPath,
                        data.TargetWidth, data.TargetHeight, progress: progress, outputFrameRate: data.OutputFrameRate,
                        interpolator: interpolation?.Model, sourceInfo: sourceInfo, token: ct);

                    ct.ThrowIfCancellationRequested();
                    data.SetResult(outputPath);
                }

                ct.ThrowIfCancellationRequested();

                taskItem.NotifyResultChanged();
                taskItem.Status = TaskStatus.RanToCompletion;
            }
            catch (OperationCanceledException) {
                taskItem.Status = TaskStatus.Canceled;
                CleanupTaskFiles(taskItem, tempDir);
                GlobalMessageUtil.ShowCanceled();
            }
            catch (Exception ex) {
                CleanupTaskFiles(taskItem, tempDir);
                taskItem.SetFailureReason(ex);
                ArcLog.GetLogger<SuperResolutionViewModel>().Error(ex);
                GlobalMessageUtil.ShowException(ex);
                taskItem.Status = TaskStatus.Faulted;
            }
            finally {
                _concurrencyGate.Release();
            }
        }

        /// <summary>
        /// 任务被取消后的清理工作
        /// </summary>
        private static void CleanupTaskFiles(SuperResolutionTaskItem taskItem, string? tempDir) {
            if (tempDir != null) {
                try {
                    if (Directory.Exists(tempDir)) {
                        Directory.Delete(tempDir, recursive: true);
                    }
                }
                catch {
                    // 清理失败不影响主流程
                }
            }

            // 清理结果文件
            if (taskItem.Data.ResultFilePath != null) {
                _ = FileUtil.TryDeleteFileAsync(taskItem.Data.ResultFilePath);
            }
        }

        private async void RemoveTask(SuperResolutionTaskItem taskItem) {
            if (taskItem.IsClosing || taskItem.IsRemoving || taskItem.IsPreserving || !Tasks.Contains(taskItem)) return;
            taskItem.IsRemoving = true;
            try {
                if (taskItem.IsTemporaryResult && !await AppServiceLocator.Services
                    .GetRequiredService<IIntelligentTaskDialogs>().ConfirmRemoveAsync()) return;
                taskItem.Cts.Cancel();
                await taskItem.Execution;
                Tasks.Remove(taskItem);
            }
            catch (Exception ex) {
                ArcLog.GetLogger<SuperResolutionViewModel>().Error(ex);
                GlobalMessageUtil.ShowException(ex);
                return;
            }
            finally { taskItem.IsRemoving = false; }

            taskItem.Cts.Dispose();

            // 对于已完成的任务，结果文件也需要清理
            if (taskItem.IsCompleted && taskItem.Data.ResultFilePath != null) {
                if (taskItem.WorkingDirectory != null) _ = FileUtil.TryDeleteDirectoryAsync(taskItem.WorkingDirectory);
                else _ = FileUtil.TryDeleteFileAsync(taskItem.Data.ResultFilePath);
            }
        }

        internal async Task CompareResultAsync(SuperResolutionTaskItem taskItem) {
            if (_isComparing || _disposed) return;
            _isComparing = true;
            try {
                if (!taskItem.IsCompleted || !File.Exists(taskItem.SourceFilePath) || !File.Exists(taskItem.ResultFilePath)) {
                    GlobalMessageUtil.ShowError(Constants.I18n.Text_File_Not_Available, isNeedLocalizer: true);
                    return;
                }

                if (await AppServiceLocator.Services.GetRequiredService<IIntelligentTaskDialogs>().ShowComparisonAsync(taskItem))
                    await PreviewResultAsync(taskItem);
            }
            catch (Exception ex) { ArcLog.GetLogger<SuperResolutionViewModel>().Error(ex); GlobalMessageUtil.ShowException(ex); }
            finally { _isComparing = false; }
        }

        internal async Task PreviewResultAsync(SuperResolutionTaskItem taskItem) {
            if (_isPreviewing || _disposed) return;
            _isPreviewing = true;
            try {
                // 结果预览不依赖源文件；对比时才需要两份素材都可读取
                if (!taskItem.IsCompleted || !File.Exists(taskItem.ResultFilePath)) {
                    GlobalMessageUtil.ShowError(Constants.I18n.Text_File_Not_Available, isNeedLocalizer: true);
                    return;
                }

                // 普通预览不支持的容器仍使用系统关联播放器，不生成转换副本
                if (VideoEnhancementRules.IsSupportedInput(taskItem.ResultFilePath) && !CanImportResult(taskItem.ResultFilePath)) {
                    var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(taskItem.ResultFilePath!);
                    if (!await Windows.System.Launcher.LaunchFileAsync(file))
                        throw new InvalidOperationException("The video could not be opened in the associated player.");
                    return;
                }

                var (found, _) = await PanelMessageCenter.TryInvokeAsync<PreviewFileArgs, bool>(
                    PanelContracts.WpSettings.Id,
                    PanelContracts.WpSettings.Action_PreviewFile,
                    new PreviewFileArgs(taskItem.ResultFilePath!, ArcPageContextManager.GetContext<Intelligent>()));

                if (!found) {
                    GlobalMessageUtil.ShowError("Text_PanelUnavailable", isNeedLocalizer: true);
                    ArcLog.GetLogger<SuperResolutionViewModel>().Error("WpSettings panel is not available for previewing file.");
                }
            }
            catch (Exception ex) { ArcLog.GetLogger<SuperResolutionViewModel>().Error(ex); GlobalMessageUtil.ShowException(ex); }
            finally { _isPreviewing = false; }
        }

        private async Task SaveResultAsync(SuperResolutionTaskItem taskItem) {
            try { await taskItem.PreserveAsync(() => ExportResultAsync(taskItem), import: false); }
            catch (Exception ex) {
                ArcLog.GetLogger<SuperResolutionViewModel>().Error(ex);
                GlobalMessageUtil.ShowException(ex);
            }
        }

        private async Task<bool> ExportResultAsync(SuperResolutionTaskItem taskItem) {
            if (string.IsNullOrEmpty(taskItem.Data.ResultFilePath)) {
                GlobalMessageUtil.ShowError(Constants.I18n.Text_File_Not_Available, isNeedLocalizer: true);
                return false;
            }

            var suggestFilename = Path.GetFileNameWithoutExtension(taskItem.SourceFilePath) + taskItem.ResultFileExt;
            var saveFile = await WindowsStoragePickers.PickSaveFileAsync(
                WindowConsts.WindowHandle,
                suggestFilename,
                new Dictionary<string, string[]>() {
                    [taskItem.ResultFileExt![1..].ToUpperInvariant()] = [taskItem.ResultFileExt!]
                }
            );

            if (saveFile == null || string.IsNullOrEmpty(saveFile.Path))
                return false;

            try {
                await Task.Run(() => File.Copy(taskItem.Data.ResultFilePath, saveFile.Path, overwrite: true));
                GlobalMessageUtil.ShowSuccess($"{LanguageUtil.GetI18n(Constants.I18n.Project_Export_Success)} {saveFile.Path}");
                return true;
            }
            catch (Exception ex) {
                ArcLog.GetLogger<SuperResolutionViewModel>().Error(ex);
                GlobalMessageUtil.ShowException(ex);
                return false;
            }
        }

        private async void ImportResult(SuperResolutionTaskItem taskItem) {
            try { await taskItem.PreserveAsync(() => ImportResultAsync(taskItem), import: true); }
            catch (Exception ex) {
                ArcLog.GetLogger<SuperResolutionViewModel>().Error(ex);
                GlobalMessageUtil.ShowException(ex);
            }
        }

        private async Task<bool> ImportResultAsync(SuperResolutionTaskItem taskItem) {
            if (string.IsNullOrEmpty(taskItem.Data.ResultFilePath)) {
                GlobalMessageUtil.ShowError(Constants.I18n.Text_File_Not_Available, isNeedLocalizer: true);
                return false;
            }

            var (found, success) = await PanelMessageCenter.TryInvokeAsync<string, bool>(
                PanelContracts.WpSettings.Id,
                PanelContracts.WpSettings.Action_ImportWallpaper,
                taskItem.Data.ResultFilePath);

            if (!found) {
                GlobalMessageUtil.ShowError("Text_PanelUnavailable", isNeedLocalizer: true);
                ArcLog.GetLogger<SuperResolutionViewModel>().Error("WpSettings panel is not available for previewing file.");
                return false;
            }

            if (success)
                GlobalMessageUtil.ShowSuccess(LanguageUtil.GetI18n(Constants.I18n.Add_To_Lib_Success));
            else
                GlobalMessageUtil.ShowError(Constants.I18n.InfobarMsg_ImportErr, isNeedLocalizer: true);
            return success;
        }

        private void OnTasksCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) {
            HasTasks = Tasks.Count > 0;
        }

        internal static bool CanImportResult(string? path) => !VideoEnhancementRules.IsSupportedInput(path)
            || string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase);

        private bool _disposed;
        private bool _isPreviewing;
        private bool _isComparing;
        public void Dispose() {
            if (_disposed) return;

            Tasks.CollectionChanged -= OnTasksCollectionChanged;
            LanguageUtil.LanguageUpdated -= OnLanguageUpdated;
            foreach (var task in Tasks) {
                task.Cts.Cancel();
                if (task.IsCompleted && task.WorkingDirectory != null) _ = FileUtil.TryDeleteDirectoryAsync(task.WorkingDirectory);
            }
            Tasks.Clear();
            _disposed = true;
        }

        /// <summary>
        /// 最多同时执行 2 个任务，避免占用过多的 CPU 与 内存（超分模型过于占内存了）
        /// </summary>
        private readonly SemaphoreSlim _concurrencyGate = new(MaxConcurrency, MaxConcurrency);
        private const int MaxConcurrency = 2;
        private readonly SuperResolutionPipeline _pipeline;
    }
}
