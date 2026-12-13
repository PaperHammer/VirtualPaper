using Microsoft.UI.Xaml;
using Microsoft.Extensions.DependencyInjection;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.ML.SuperResolution.Interfaces;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using VirtualPaper.Common;
using VirtualPaper.IntelligentPanel.Models;
using VirtualPaper.IntelligentPanel.ViewModels;
using VirtualPaper.IntelligentPanel.Views.StyleTransferComp;
using VirtualPaper.IntelligentPanel.Views.SuperResolutionComp;
using VirtualPaper.IntelligentPanel.Views.Comp;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.UIComponent.Styles;
using VirtualPaper.UIOperationTest.Infrastructure;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Cases;

internal static class IntelligentFeedbackTests {
    public static async Task RunAsync(UiTestContext context) {
        var page = await context.OpenAsync<LocalizationTestPage>(new());
        var enhancement = AppServiceLocator.Services.GetRequiredService<IMediaEnhancementService>();
        using var super = new SuperResolutionViewModel(enhancement);
        using var style = new StyleTranferViewModel(enhancement);
        string source = Path.Combine(context.Root, "source.png");
        WallpaperLibraryTests.WriteImage(source, 8, 8);
        string reason = "Unable to process the selected image. " + string.Concat(Enumerable.Repeat("Detailed failure information. ", 25));
        SuperResolutionTaskItem SuperItem(TaskStatus status) => new(new SuperResolutionData(source, "1 KB", ".png", 8, 8,
            EnhanceMode.SuperResolution, 2, 16, 16)) { Status = status };
        StyleTransferTaskItem StyleItem(TaskStatus status) => new(new StyleTransferData(source, "1 KB", ".png", 8, 8,
            source, "Custom style", "1 KB", ".png")) { Status = status };
        static void SetStatus(IntelligentTaskItem task, TaskStatus status) {
            if (task is SuperResolutionTaskItem enhancement) enhancement.Status = status;
            else ((StyleTransferTaskItem)task).Status = status;
        }
        var superFailed = SuperItem(TaskStatus.Faulted);
        var styleFailed = StyleItem(TaskStatus.Faulted);
        superFailed.SetFailureReason(new IOException(reason));
        styleFailed.SetFailureReason(new IOException(reason));
        super.Tasks.Add(superFailed);
        super.Tasks.Add(SuperItem(TaskStatus.Canceled));
        style.Tasks.Add(styleFailed);
        style.Tasks.Add(StyleItem(TaskStatus.Canceled));
        try {
            foreach (string locale in new[] { "en-US", "ru-RU" }) {
                await LanguageUtil.SetLanguageAsync(locale);
                foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark }) {
                    page.RequestedTheme = theme;
                    foreach (var (view, failed) in new (UserControl, IntelligentTaskItem)[] {
                        (new SuperResolutionTasksView { Tasks = super.Tasks }, superFailed),
                        (new StyleTransferTasksView { Tasks = style.Tasks }, styleFailed)
                    }) {
                        page.ShowContent(view);
                        string rowId = failed is SuperResolutionTaskItem ? "Intelligent.SuperResolution.Task" : "Intelligent.StyleTransfer.Task";
                        await context.WaitAsync(() => view.IsLoaded && FeedbackTestWindow.Descendants<FrameworkElement>(view)
                            .Count(item => AutomationProperties.GetAutomationId(item) == rowId) == 2,
                            "Render failed and canceled task rows");
                        if (view is SuperResolutionTasksView) {
                            var thumbnails = FeedbackTestWindow.Descendants<MediaThumbnail>(view).ToArray();
                            Check(thumbnails.Length == 2 && thumbnails.All(thumbnail => thumbnail.SourcePath == source
                                && thumbnail.Width == 96 && thumbnail.Height == 64 && Grid.GetColumn(thumbnail) == 0),
                                "Enhancement task rows must keep bounded source thumbnails in their left column");
                            await context.WaitAsync(() => thumbnails.All(thumbnail =>
                                FeedbackTestWindow.Descendants<Image>(thumbnail).Any(image => image.Source != null)),
                                "Load enhancement row image thumbnails");
                        }
                        var reasonBlocks = FeedbackTestWindow.Descendants<TextBlock>(view).Where(text =>
                            AutomationProperties.GetAutomationId(text) == "Intelligent.Task.FailureReason").ToArray();
                        Check(reasonBlocks.Count(text => text.Visibility == Visibility.Visible) == 1,
                            "Canceled tasks displayed a failure reason or the failed task lost its reason");
                        var brief = reasonBlocks.Single(text => text.Visibility == Visibility.Visible);
                        Check(brief.Text == reason && brief.MaxLines == 2, "Failure summary is incomplete or unbounded");
                        Check(FeedbackTestWindow.Descendants<ContentControl>(view).Any(status =>
                            AutomationProperties.GetAutomationId(status) == "Intelligent.Task.Status"
                            && AutomationProperties.GetName(status) == LanguageUtil.GetI18n(Constants.I18n.Text_Task_Status_Failed)),
                            "Task failure status did not follow the selected language");
                        string parameters = failed is StyleTransferTaskItem styleTask
                            ? styleTask.ParametersText : ((SuperResolutionTaskItem)failed).ParametersText;
                        Check(FeedbackTestWindow.Descendants<TextBlock>(view).Any(text =>
                            AutomationProperties.GetAutomationId(text) == "Intelligent.Task.Parameters"
                            && ReferenceEquals(text.DataContext, failed) && text.Text == parameters
                            && text.Visibility == Visibility.Visible && text.TextWrapping == TextWrapping.Wrap),
                            "Task parameters did not follow the submitted options or selected language");
                        Check(!FeedbackTestWindow.Descendants<TextBlock>(view).Any(text =>
                            AutomationProperties.GetAutomationId(text) == "Intelligent.Task.Backend"),
                            "Task rows must not show CPU/GPU backend badges");
                        if (failed is SuperResolutionTaskItem) {
                            Check(!FeedbackTestWindow.Descendants<Expander>(view).Any(), "Enhancement rows must not expand");
                            Check(ToolTipService.GetToolTip(brief) as string == reason, "Plain rows must retain the full failure tooltip");
                            var buttons = FeedbackTestWindow.Descendants<Button>(view).Where(button =>
                                ReferenceEquals(button.DataContext, failed)).ToArray();
                            string[] actions = ["Preview", "Compare", "Import"];
                            for (int column = 0; column < actions.Length; column++) {
                                var button = buttons.Single(item => AutomationProperties.GetAutomationId(item) == "Intelligent.Task." + actions[column]);
                                var label = FeedbackTestWindow.Descendants<TextBlock>(button).Single();
                                Check(Grid.GetRow(button) == 0 && Grid.GetColumn(button) == column
                                    && double.IsNaN(button.Height)
                                    && label.TextWrapping == TextWrapping.Wrap && !label.IsTextTrimmed,
                                    "Preview, Compare and Import must share the first row and wrap localized labels without truncation");
                            }
                            Check(buttons.Single(item => AutomationProperties.GetAutomationId(item) == "Intelligent.Task.Compare")
                                .Content is TextBlock compareLabel && compareLabel.Text == LanguageUtil.GetI18n(Constants.I18n.Text_Compare),
                                "Compare label must follow the selected language");
                        }
                        else {
                            var expander = FeedbackTestWindow.Descendants<Expander>(view).Single(item => ReferenceEquals(item.DataContext, failed));
                            expander.IsExpanded = true;
                            await context.WaitForLayoutAsync();
                            var full = FeedbackTestWindow.Descendants<TextBlock>(expander).Single(text =>
                                text.Text == reason && text.IsTextSelectionEnabled);
                            Check(full.Text == reason && full.MaxLines == 0 && !full.IsTextTrimmed,
                                "Expanded failure details were truncated or could not be selected");
                        }
                        Check(!FeedbackTestWindow.Descendants<ProgressBar>(view).Any(),
                            "Task rows must not retain the old footer progress bars");
                        var indicator = FeedbackTestWindow.Descendants<ProgressRing>(view).Single(ring =>
                            AutomationProperties.GetAutomationId(ring) == "Intelligent.Task.Progress"
                            && ReferenceEquals(ring.DataContext, failed));
                        Check(!indicator.IsActive && indicator.Visibility == Visibility.Collapsed,
                            "Failed task must not animate a processing ring");
                        SetStatus(failed, TaskStatus.Running);
                        await context.WaitForLayoutAsync();
                        Check(indicator.IsActive && indicator.IsIndeterminate && indicator.Visibility == Visibility.Visible,
                            "Running tasks must show a continuously animated activity ring");
                        var taskTiming = FeedbackTestWindow.Descendants<TaskTimingText>(view).Single(control =>
                            ReferenceEquals(control.DataContext, failed));
                        Check(failed.HasTiming && taskTiming.Visibility == Visibility.Visible
                            && FeedbackTestWindow.Descendants<TextBlock>(taskTiming).Single().Text == failed.TimingText,
                            "Running tasks must show the shared time estimate and elapsed time");
                        var status = FeedbackTestWindow.Descendants<ContentControl>(view).Single(control =>
                            AutomationProperties.GetAutomationId(control) == "Intelligent.Task.Status"
                            && ReferenceEquals(control.DataContext, failed));
                        Check(AutomationProperties.GetName(status) == LanguageUtil.GetI18n(Constants.I18n.Text_Task_Status_Processing)
                            && FeedbackTestWindow.Descendants<TextBlock>(status).Single().Visibility == Visibility.Collapsed,
                            "Processing must remain accessible without displaying the old status text");
                        foreach (var state in new[] { TaskStatus.WaitingToRun, TaskStatus.RanToCompletion, TaskStatus.Faulted }) {
                            SetStatus(failed, state);
                            await context.WaitForLayoutAsync();
                            Check(!indicator.IsActive && indicator.Visibility == Visibility.Collapsed
                                && FeedbackTestWindow.Descendants<TextBlock>(status).Single().Visibility == Visibility.Visible,
                                "Only running tasks should animate; settled and queued tasks keep their text status");
                            Check(FeedbackTestWindow.Descendants<TextBlock>(taskTiming).Single().Text == failed.TimingText,
                                "Finished tasks must retain their measured elapsed time");
                        }
                    }
                }
            }
            // Verify removal/rebinding, rather than assuming a clean data template.
            var final = new SuperResolutionTasksView { Tasks = super.Tasks };
            page.ShowContent(final);
            await context.WaitAsync(() => FeedbackTestWindow.Descendants<FrameworkElement>(final)
                .Count(item => AutomationProperties.GetAutomationId(item) == "Intelligent.SuperResolution.Task") == 2);
            super.Tasks.Remove(superFailed);
            super.Tasks.Add(SuperItem(TaskStatus.RanToCompletion));
            await context.WaitAsync(() => !FeedbackTestWindow.Descendants<TextBlock>(final).Any(text =>
                AutomationProperties.GetAutomationId(text) == "Intelligent.Task.FailureReason" && text.Visibility == Visibility.Visible),
                "New/canceled rows must not retain a removed task's failure");
            string result = Path.Combine(context.Root, "comparison-result.png");
            WallpaperLibraryTests.WriteImage(result, 16, 16);
            var completed = SuperItem(TaskStatus.RanToCompletion);
            try {
                completed.Data.SetResult(result);
                var comparison = new SuperResolutionComparisonView(completed, video: false);
                page.ShowContent(comparison);
                await context.WaitForLayoutAsync();
                var slider = FeedbackTestWindow.Descendants<ImageCompareSlider>(comparison).Single();
                Check(!slider.AutoAnimate && slider.SplitRatio == 0.5, "Comparison must start centered in manual mode");
                var after = FeedbackTestWindow.Descendants<Image>(slider).Single(image => image.Name == "AfterImage");
                foreach (double position in new[] { 0.25, 0.75 }) {
                    slider.SplitRatio = position;
                    await context.WaitForLayoutAsync();
                    Check(ElementCompositionPreview.GetElementVisual(after).Clip is InsetClip clip
                        && Math.Abs(clip.RightInset - slider.ActualWidth * (1 - position)) < 1,
                        "Comparison clipping did not follow the divider position");
                }
                comparison.Dispose();
                Check(slider.BeforeImageSource == null && slider.AfterImageSource == null,
                    "Closed comparison must release its image references");
            }
            finally { completed.Cts.Dispose(); }
            // 视频缩略图走真实首帧解码，质量修复保持原尺寸也不能显示占位图
            string videoSource = Path.Combine(context.Root, "thumbnail-video.mp4");
            using (var writer = new OpenCvSharp.VideoWriter(videoSource, OpenCvSharp.VideoCaptureAPIs.MSMF,
                OpenCvSharp.FourCC.FromString("H264"), 30, new OpenCvSharp.Size(320, 240))) {
                Check(writer.IsOpened(), "Create the video thumbnail fixture");
                using var frame = new OpenCvSharp.Mat(240, 320, OpenCvSharp.MatType.CV_8UC3, new OpenCvSharp.Scalar(40, 70, 150));
                for (int index = 0; index < 3; index++) writer.Write(frame);
            }
            var videoTask = new SuperResolutionTaskItem(new SuperResolutionData(videoSource, "1 KB", ".mp4", 320, 240,
                EnhanceMode.QualityRestore, 1, 320, 240)) { Status = TaskStatus.RanToCompletion };
            try {
                var videoView = new SuperResolutionTasksView { Tasks = [videoTask] };
                page.ShowContent(videoView);
                await context.WaitAsync(() => FeedbackTestWindow.Descendants<MediaThumbnail>(videoView).Any(thumbnail =>
                    FeedbackTestWindow.Descendants<Image>(thumbnail).Any(image => image.Source != null)
                    && FeedbackTestWindow.Descendants<FontIcon>(thumbnail).Single().Visibility == Visibility.Collapsed),
                    "Render a quality-restoration video task's actual first-frame thumbnail");
                page.ShowContent(null);
            }
            finally { videoTask.Cts.Dispose(); }
            context.Evidence["FailureDetailsPreservedAcrossLanguagesAndThemes"] = true;
            context.Evidence["QualityRestoreVideoThumbnailDecoded"] = true;
            context.Evidence["EnhancementRowsRemainPlainAndComparisonClippingUpdates"] = true;
            context.Evidence["TaskActivityRingsFollowLifecycle"] = true;
            context.Evidence["CanceledAndNewRowsDoNotShowOldFailures"] = true;
            context.Evidence["FixtureKind"] = "Production task controls and language-refresh owners with controlled task states";
        }
        catch {
            context.SaveFailureSnapshot("intelligent-feedback-failure");
            throw;
        }
        finally {
            await LanguageUtil.SetLanguageAsync("en-US");
            page.ShowContent(null);
            var tasks = super.Tasks.Cast<IntelligentTaskItem>().Concat(style.Tasks).Append(superFailed).Distinct().ToArray();
            super.Dispose();
            style.Dispose();
            foreach (var task in tasks) task.Cts.Dispose();
        }
    }
}
