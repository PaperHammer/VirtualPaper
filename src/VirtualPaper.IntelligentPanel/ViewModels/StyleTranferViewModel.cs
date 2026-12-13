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
using VirtualPaper.IntelligentPanel.Models;
using VirtualPaper.IntelligentPanel.Services;
using VirtualPaper.ML.StyleTransfer.Interfaces;
using VirtualPaper.ML.StyleTransfer;
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.Models.Mvvm;
using VirtualPaper.UIComponent;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.UIComponent.Utils.PanelBus.WpSettingsArgs;

namespace VirtualPaper.IntelligentPanel.ViewModels {
    public partial class StyleTranferViewModel : ObservableObject, IDisposable {
        public ObservableCollection<StyleTransferTaskItem> Tasks { get; } = [];

        private bool _hasTasks;
        public bool HasTasks {
            get => _hasTasks;
            set {
                if (_hasTasks == value) return;

                _hasTasks = value;
                OnPropertyChanged();
            }
        }

        public StyleTranferViewModel(IMediaEnhancementService mediaEnhancement) {
            ArgumentNullException.ThrowIfNull(mediaEnhancement);
            _mediaEnhancement = mediaEnhancement;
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

        internal bool AddTask(StyleTransferData data) {
            if (IsClosing || _disposed || data == null || string.IsNullOrEmpty(data.SourceFilePath) || string.IsNullOrEmpty(data.StyleFilePath)) return false;

            var taskItem = new StyleTransferTaskItem(data);
            taskItem.RemoveCommand = new RelayCommand(() => RemoveTask(taskItem), () => !taskItem.IsPreserving);
            taskItem.PreviewCommand = new RelayCommand(async () => await PreviewResultAsync(taskItem), () => taskItem.IsCompleted && !taskItem.IsOpeningPreview);
            taskItem.SaveCommand = new RelayCommand(async () => await SaveResultAsync(taskItem), () => taskItem.IsCompleted && !taskItem.IsPreserving);
            taskItem.ImportCommand = new RelayCommand(() => ImportResult(taskItem), () => taskItem.IsCompleted && !taskItem.IsPreserving);

            Tasks.Add(taskItem);
            taskItem.Execution = ProcessTaskAsync(taskItem);

            return true;
        }

        private async Task ProcessTaskAsync(StyleTransferTaskItem taskItem) {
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

                taskItem.Status = TaskStatus.Running;

                var data = taskItem.Data;
                tempDir = Path.Combine(Constants.CommonPaths.TempDir, Path.GetRandomFileName());
                Directory.CreateDirectory(tempDir);

                string ext = Path.GetExtension(data.SourceFilePath);
                string tmpOutPath_style = Path.Combine(tempDir, "styled.png");
                string tmpOutPath_realesrgan = Path.Combine(tempDir, "upscaled.png");
                string resultPath = Path.Combine(tempDir, $"result{ext}");

                if (data.Strength == 0) {
                    // 零强度保留原始文件，既不加载模型，也不经过高清重建
                    await Task.Run(() => {
                        ct.ThrowIfCancellationRequested();
                        File.Copy(data.SourceFilePath, resultPath);
                        // 安装包中的只读素材也可作为输入，生成的临时结果仍需能够正常清理
                        File.SetAttributes(resultPath, FileAttributes.Normal);
                        ct.ThrowIfCancellationRequested();
                    }, ct);
                }
                else {
                    var adain = AppServiceLocator.Services.GetRequiredService<IStyleTransfer>();
                    using (taskItem.ObserveInference(adain)) {
                        await Task.Run(() => {
                            ct.ThrowIfCancellationRequested();
                            adain.LoadModel();
                            ct.ThrowIfCancellationRequested();
                            adain.RunAndSave(data.SourceFilePath, data.StyleFilePath, tmpOutPath_style, alpha: data.Strength, ct: ct);
                        }, ct);
                    }

                    // 风格迁移后固定通过超分恢复原图尺寸，GPU 选项只决定此阶段的设备
                    var progress = new Progress<MediaEnhancementProgress>(update => {
                        if (update.Inference is { } state) taskItem.UpdateBackend(state);
                    });
                    await _mediaEnhancement.RunAsync(
                        new(tmpOutPath_style, tmpOutPath_realesrgan, data.Width, data.Height) { UseGpu = data.UseGpu }, progress, ct);
                    resultPath = await Task.Run(() => StyleTransferImageProcessing.SaveResult(
                        data.SourceFilePath, tmpOutPath_realesrgan, resultPath, data.PreserveColor, ct), ct);
                }
                await data.SetResultAsync(resultPath);

                ct.ThrowIfCancellationRequested();

                taskItem.NotifyResultChanged();
                taskItem.Status = TaskStatus.RanToCompletion;

                _ = FileUtil.TryDeleteFileAsync(tmpOutPath_style);
                _ = FileUtil.TryDeleteFileAsync(tmpOutPath_realesrgan);
            }
            catch (OperationCanceledException) {
                taskItem.Status = TaskStatus.Canceled;
                CleanupTaskFiles(taskItem, tempDir);
                GlobalMessageUtil.ShowCanceled();
            }
            catch (Exception ex) {
                CleanupTaskFiles(taskItem, tempDir);
                taskItem.SetFailureReason(ex);
                ArcLog.GetLogger<StyleTranferViewModel>().Error(ex);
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
        private static void CleanupTaskFiles(StyleTransferTaskItem taskItem, string? tempDir) {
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

        private async void RemoveTask(StyleTransferTaskItem taskItem) {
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
                ArcLog.GetLogger<StyleTranferViewModel>().Error(ex);
                GlobalMessageUtil.ShowException(ex);
                return;
            }
            finally { taskItem.IsRemoving = false; }

            taskItem.Cts.Dispose();

            // 对于已完成的任务，结果文件也需要清理
            if (taskItem.IsCompleted && taskItem.Data.ResultFilePath != null) {
                _ = FileUtil.TryDeleteFileAsync(taskItem.Data.ResultFilePath);
            }
        }

        internal async Task PreviewResultAsync(StyleTransferTaskItem taskItem) {
            if (_disposed || IsClosing || taskItem.IsClosing || taskItem.IsOpeningPreview) return;
            taskItem.IsOpeningPreview = true;
            try {
                if (!taskItem.IsCompleted || string.IsNullOrEmpty(taskItem.Data.ResultFilePath)) {
                    GlobalMessageUtil.ShowError(Constants.I18n.Text_File_Not_Available, isNeedLocalizer: true);
                    return;
                }

                var (found, _) = await PanelMessageCenter.TryInvokeAsync<PreviewFileArgs, bool>(
                    PanelContracts.WpSettings.Id,
                    PanelContracts.WpSettings.Action_PreviewFile,
                    new PreviewFileArgs(taskItem.Data.ResultFilePath, ArcPageContextManager.GetContext<Intelligent>()));

                if (!found) {
                    GlobalMessageUtil.ShowError("Text_PanelUnavailable", isNeedLocalizer: true);
                    ArcLog.GetLogger<StyleTranferViewModel>().Error("WpSettings panel is not available for previewing file.");
                }
            }
            catch (Exception ex) { ArcLog.GetLogger<StyleTranferViewModel>().Error(ex); GlobalMessageUtil.ShowException(ex); }
            finally { taskItem.IsOpeningPreview = false; }
        }

        private async Task SaveResultAsync(StyleTransferTaskItem taskItem) {
            try { await taskItem.PreserveAsync(() => ExportResultAsync(taskItem), import: false); }
            catch (Exception ex) {
                ArcLog.GetLogger<StyleTranferViewModel>().Error(ex);
                GlobalMessageUtil.ShowException(ex);
            }
        }

        private async Task<bool> ExportResultAsync(StyleTransferTaskItem taskItem) {
            if (string.IsNullOrEmpty(taskItem.Data.ResultFilePath)) {
                GlobalMessageUtil.ShowError(Constants.I18n.Text_File_Not_Available, isNeedLocalizer: true);
                return false;
            }

            var suggestFilename = Path.GetFileNameWithoutExtension(taskItem.SourceFilePath) + taskItem.ResultFileExt;
            var saveFile = await WindowsStoragePickers.PickSaveFileAsync(
                WindowConsts.WindowHandle,
                suggestFilename,
                new Dictionary<string, string[]>() {
                    [taskItem.ResultFileExt![1..].ToUpper()] = [taskItem.ResultFileExt!]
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
                ArcLog.GetLogger<StyleTranferViewModel>().Error(ex);
                GlobalMessageUtil.ShowException(ex);
                return false;
            }
        }

        private async void ImportResult(StyleTransferTaskItem taskItem) {
            try { await taskItem.PreserveAsync(() => ImportResultAsync(taskItem), import: true); }
            catch (Exception ex) {
                ArcLog.GetLogger<StyleTranferViewModel>().Error(ex);
                GlobalMessageUtil.ShowException(ex);
            }
        }

        private async Task<bool> ImportResultAsync(StyleTransferTaskItem taskItem) {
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
                ArcLog.GetLogger<StyleTranferViewModel>().Error("WpSettings panel is not available for previewing file.");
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

        private bool _disposed;
        public void Dispose() {
            if (_disposed) return;

            Tasks.CollectionChanged -= OnTasksCollectionChanged;
            LanguageUtil.LanguageUpdated -= OnLanguageUpdated;
            foreach (var task in Tasks) task.Cts.Cancel();
            Tasks.Clear();
            _disposed = true;
        }

        /// <summary>
        /// 最多同时执行 3 个任务，避免占用过多的 CPU 与 内存
        /// </summary>
        private readonly SemaphoreSlim _concurrencyGate = new(MaxConcurrency, MaxConcurrency);
        private const int MaxConcurrency = 3;
        private readonly IMediaEnhancementService _mediaEnhancement;
    }
}
