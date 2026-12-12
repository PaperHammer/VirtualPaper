using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VirtualPaper.Common.Utils.Files;
using VirtualPaper.Models.Cores;
using VirtualPaper.PlayerWeb.Core.ViewModels;
using VirtualPaper.PlayerWeb.Core.WebView.Components.General;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.UIOperationTest.Infrastructure;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Cases;

internal static class InformationLayoutTests {
    internal static async Task RunAsync(UiTestContext context) {
        var data = new WpBasicData { Title = "Live wallpaper information", Authors = "Information author" };
        var model = new GeneralInfoViewModel(data);
        var payload = new FrameworkPayload { [GeneralInfoViewModel.PayloadKey] = model };
        var page = await context.OpenAsync<GeneralInfo>(payload);
        string longTag = "完整长标签 · Длинный тег · " + new string('W', 90);
        string[][] replacements = [["First", "Second"], [longTag, "Updated"], [], ["Restored"], [longTag, "Final", "Third"]];
        int resets = 0;
        foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark }) {
            page.RequestedTheme = theme;
            foreach (int width in new[] { 740, 480 }) {
                await context.ResizeAsync(width, 760);
                foreach (var tags in replacements) {
                    model.UpdateData(data, tags);
                    var expected = WallpaperTags.Normalize(tags);
                    var list = (ItemsRepeater)page.FindName("TagsList");
                    await context.WaitAsync(() => list.ItemsSource is IReadOnlyCollection<string> source && source.SequenceEqual(expected),
                        "Replace live information tags");
                    await context.WaitForLayoutAsync();
                    for (int index = 0; index < expected.Length; index++) {
                        var item = list.TryGetElement(index);
                        Check(item != null, "A current information tag was not realized");
                        var text = FeedbackTestWindow.Descendants<TextBlock>(item!).Single();
                        Check(text.Text == expected[index] && !text.IsTextTrimmed,
                            $"A replacement tag was stale or trimmed (expected '{expected[index]}', actual '{text.Text}', context '{text.DataContext}', trimmed {text.IsTextTrimmed})");
                        var bounds = item!.TransformToVisual(list).TransformBounds(new(0, 0, item.ActualSize.X, item.ActualSize.Y));
                        Check(bounds.Left >= -1 && bounds.Right <= list.ActualWidth + 1 && bounds.Height > 0,
                            "A full tag overflowed its wrapping container");
                    }
                    resets++;
                }
            }
        }
        page = await context.OpenAsync<GeneralInfo>(payload);
        await context.WaitForLayoutAsync();
        var reopened = (ItemsRepeater)page.FindName("TagsList");
        Check(reopened.ItemsSource is IReadOnlyCollection<string> current && current.SequenceEqual(WallpaperTags.Normalize(replacements[^1])),
            "Reopened information did not bind the latest tag collection");
        context.Evidence["LiveTagReplacements"] = resets;
        context.Evidence["LongTagEmptyRestoreThemesAndWidthsVerified"] = true;
    }
}
