using Microsoft.UI.Xaml;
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
        using var super = new SuperResolutionViewModel();
        using var style = new StyleTranferViewModel();
        string source = Path.Combine(context.Root, "source.png");
        WallpaperLibraryTests.WriteImage(source, 8, 8);
        string reason = "Unable to process the selected image. " + string.Concat(Enumerable.Repeat("Detailed failure information. ", 25));
        SuperResolutionTaskItem SuperItem(TaskStatus status) => new(new SuperResolutionData(source, "1 KB", ".png", 8, 8,
            EnhanceMode.SuperResolution, 2, 16, 16)) { Status = status };
        StyleTransferTaskItem StyleItem(TaskStatus status) => new(new StyleTransferData(source, "1 KB", ".png", 8, 8,
            source, "Custom style", "1 KB", ".png")) { Status = status };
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
                        Check(FeedbackTestWindow.Descendants<TextBlock>(view).Any(text =>
                            AutomationProperties.GetAutomationId(text) == "Intelligent.Task.Status"
                            && text.Text == LanguageUtil.GetI18n(Constants.I18n.Text_Task_Status_Failed)),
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
                comparison.ClearImages();
                Check(slider.BeforeImageSource == null && slider.AfterImageSource == null,
                    "Closed comparison must release its image references");
            }
            finally { completed.Cts.Dispose(); }
            context.Evidence["FailureDetailsPreservedAcrossLanguagesAndThemes"] = true;
            context.Evidence["EnhancementRowsRemainPlainAndComparisonClippingUpdates"] = true;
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
