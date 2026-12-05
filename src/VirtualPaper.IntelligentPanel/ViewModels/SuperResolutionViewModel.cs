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
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.ML.SuperResolution.Image;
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

        public SuperResolutionViewModel() {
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
                using var model = await AppServiceLocator.Services.GetRequiredService<IInferenceModelProvider<ISuperResolution>>()
                    .AcquireAsync(data.UseGpu, ct);
                bool isVideo = VideoSuperResolution.IsSupportedInput(data.SourceFilePath);
                using var interpolation = isVideo && data.UseFrameInterpolation
                    ? await AppServiceLocator.Services.GetRequiredService<IInferenceModelProvider<IFrameInterpolator>>().AcquireAsync(data.UseGpu, ct)
                    : null;
                ct.ThrowIfCancellationRequested();
                taskItem.Status = TaskStatus.Running;
                tempDir = Path.Combine(Constants.CommonPaths.TempDir, Path.GetRandomFileName());
                Directory.CreateDirectory(tempDir);
                taskItem.WorkingDirectory = tempDir;

                string ext = Path.GetExtension(data.SourceFilePath);
                string tmpOutPath_realesrgan = Path.Combine(tempDir, $"upscaled{ext}");
                string? sourcePreview = null, resultPreview = null;

                var superResolution = model.Model;
                using (taskItem.ObserveInference(superResolution)) {
                    using var interpolationObservation = interpolation == null ? null : taskItem.ObserveInference(interpolation.Model);
                    await Task.Run(() => {
                        ct.ThrowIfCancellationRequested();

                        superResolution.LoadModel();
                        interpolation?.Model.LoadModel();

                        ct.ThrowIfCancellationRequested();
                    }, ct);
                    if (isVideo) {
                        taskItem.IsIndeterminate = false;
                        var progress = new Progress<double>(value => taskItem.Progress = value);
                        await VideoSuperResolution.RunAsync(superResolution, data.SourceFilePath, tmpOutPath_realesrgan,
                            data.TargetWidth, data.TargetHeight, progress, ct, data.OutputFrameRate, interpolation?.Model);
                        sourcePreview = Path.Combine(tempDir, "source-preview.png");
                        resultPreview = Path.Combine(tempDir, "result-preview.png");
                        await VideoSuperResolution.ReadInfoAsync(data.SourceFilePath, sourcePreview, ct);
                        await VideoSuperResolution.ReadInfoAsync(tmpOutPath_realesrgan, resultPreview, ct);
                    }
                    else await Task.Run(() => ImageSuperResolution.RunAndSave(superResolution, data.SourceFilePath, tmpOutPath_realesrgan,
                        data.Width, data.Height, data.TargetWidth, data.TargetHeight, ct), ct);
                    ct.ThrowIfCancellationRequested();
                    data.SetResult(tmpOutPath_realesrgan);
                    data.SetPreviews(sourcePreview, resultPreview);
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

        internal async Task PreviewResultAsync(SuperResolutionTaskItem taskItem) {
            if (_isPreviewing || _disposed) return;
            _isPreviewing = true;
            try {
                if (!taskItem.IsCompleted || !File.Exists(taskItem.SourcePreviewPath) || !File.Exists(taskItem.ResultPreviewPath)
                    || !File.Exists(taskItem.Data.ResultFilePath)) {
                    GlobalMessageUtil.ShowError(Constants.I18n.Text_File_Not_Available, isNeedLocalizer: true);
                    return;
                }

                if (!await AppServiceLocator.Services.GetRequiredService<IIntelligentTaskDialogs>().ShowComparisonAsync(taskItem)) return;

                // 非 MP4 结果保持原容器，由系统关联的播放器打开，不创建格式转换副本
                if (VideoSuperResolution.IsSupportedInput(taskItem.ResultFilePath) && !CanImportResult(taskItem.ResultFilePath)) {
                    var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(taskItem.ResultFilePath!);
                    if (!await Windows.System.Launcher.LaunchFileAsync(file)) throw new InvalidOperationException("The video could not be opened in the associated player.");
                    return;
                }

                var (found, _) = await PanelMessageCenter.TryInvokeAsync<PreviewFileArgs, bool>(
                    PanelContracts.WpSettings.Id,
                    PanelContracts.WpSettings.Action_PreviewFile,
                    new PreviewFileArgs(taskItem.Data.ResultFilePath, ArcPageContextManager.GetContext<Intelligent>()));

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

        internal static bool CanImportResult(string? path) => !VideoSuperResolution.IsSupportedInput(path)
            || string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase);

        private bool _disposed;
        private bool _isPreviewing;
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
    }
}
