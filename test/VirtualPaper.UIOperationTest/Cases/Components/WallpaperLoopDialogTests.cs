using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.UIOperationTest.Infrastructure;
using VirtualPaper.WpSettingsPanel.Utils;
using VirtualPaper.WpSettingsPanel.Utils.Interfaces;
using VirtualPaper.WpSettingsPanel.Views;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Cases;

internal static class WallpaperLoopDialogTests {
    public static async Task RunAsync(UiTestContext context) {
        var entries = Enumerable.Range(0, 180).Select(i => new WallpaperIndexEntry {
            Uid = $"wall-{i:D3}", Title = $"Wallpaper {i:D3}", FType = FileType.FImage
        }).ToArray();
        var group = new WallpaperLoopGroup { Name = "Rotation fixture", WallpaperUids = entries.Take(80).Select(entry => entry.Uid).ToArray() };
        var store = new WallpaperLoopStore(Path.Combine(context.Root, "wallpaper_loops.json"));
        await store.SaveAsync([group]);
        var index = new Mock<IWallpaperIndexService>();
        var initialized = new TaskCompletionSource<bool>(); initialized.SetResult(true);
        index.SetupGet(item => item.Initialized).Returns(initialized);
        index.Setup(item => item.Query(0, int.MaxValue)).Returns(entries);
        index.Setup(item => item.GetOrganization(It.IsAny<string>())).Returns(new WallpaperOrganization());
        var page = await context.OpenAsync<LocalizationTestPage>(new());
        var dialog = new WallpaperLoopManagerDialog(index.Object, store) { XamlRoot = page.XamlRoot };
        var list = (ListView)dialog.FindName("WallpaperList");
        var progress = (ProgressRing)dialog.FindName("RowProgress");
        bool disabledList = false, watchEdits = false;
        int resets = 0;
        int closedCount = 0;
        dialog.Closed += (_, _) => closedCount++;
        var shown = dialog.ShowAsync().AsTask();
        long enabledToken = list.RegisterPropertyChangedCallback(Control.IsEnabledProperty, (_, _) => {
            if (watchEdits && !list.IsEnabled) disabledList = true;
        });
        try {
            await context.WaitAsync(() => list.Items.Count >= 30 && list.IsEnabled && !progress.IsActive, "Load rotation fixture");
            await context.WaitForLayoutAsync();
            var body = (Grid)dialog.FindName("BodyGrid");
            var dialogRoot = (Grid)dialog.FindName("DialogRoot");
            double contentTop = body.TransformToVisual(dialogRoot).TransformPoint(new Windows.Foundation.Point()).Y;
            double contentHeight = body.ActualHeight;
            var rows = (ObservableCollection<WallpaperLoopWallpaperItem>)list.ItemsSource;
            var original = rows.ToDictionary(row => row.Uid);
            rows.CollectionChanged += Changed;
            void Changed(object? sender, NotifyCollectionChangedEventArgs args) { if (args.Action == NotifyCollectionChangedAction.Reset) resets++; }
            disabledList = false;
            watchEdits = true;

            // Reproduce x:Bind's recycled-container ordering: its toggle value
            // can change while Tag still refers to a different previous member.
            var toggle = Toggle(list, 0);
            toggle.Tag = rows[1];
            toggle.IsChecked = false;
            toggle.Tag = rows[0];
            toggle.IsChecked = true;
            await context.WaitForLayoutAsync();
            await context.WaitAsync(() => !progress.IsActive, "Settle recycled toggle bindings");
            Check(!dialog.IsPrimaryButtonEnabled, "A recycled toggle wrote to the previous member");

            toggle.IsChecked = false;
            await context.WaitAsync(() => !rows[0].IsEnabled && !progress.IsActive, "Disable one wallpaper incrementally");
            Check(!original[group.WallpaperUids[0]].IsEnabled, "The clicked row did not update its own state");
            Check(rows.Skip(1).All(row => row.IsEnabled), "Disabling one item changed another enabled member");
            Check(ReferenceEquals(original[group.WallpaperUids[0]], rows[0]), "The refresh replaced a retained row");
            Check(resets == 0, "Disabling one member reset the entire collection");
            Check(!disabledList, "A single-item change disabled the whole list");
            await context.WaitForLayoutAsync();
            CheckBodyPosition();
            toggle.IsChecked = true;
            Check(!dialog.IsPrimaryButtonEnabled && ((Border)dialog.FindName("UnsavedStatus")).Visibility == Visibility.Collapsed,
                "Restoring the saved state left an unsaved warning");
            await context.WaitForLayoutAsync();
            CheckBodyPosition();
            toggle.IsChecked = false;
            await SaveAsync();
            Check((await store.LoadAsync()).Single().DisabledWallpaperUids.SequenceEqual([group.WallpaperUids[0]]),
                "Saving one toggle disabled unrelated wallpapers");
            await context.WaitForLayoutAsync();

            // Consecutive switches must preserve every row identity and its stored position.
            Toggle(list, 1).IsChecked = false;
            Toggle(list, 2).IsChecked = false;
            await context.WaitAsync(() => !rows[1].IsEnabled && !rows[2].IsEnabled && !progress.IsActive, "Apply consecutive toggles");
            Check(rows.Select(row => row.Uid).SequenceEqual(group.WallpaperUids.Take(rows.Count)), "Toggling reordered members");
            Check(rows.All(row => ReferenceEquals(row, original[row.Uid])), "Toggling replaced a member row");
            await SaveAsync();
            var saved = (await store.LoadAsync()).Single();
            Check(saved.DisabledWallpaperUids.ToHashSet().SetEquals(group.WallpaperUids.Take(3)), "Consecutive toggles lost or expanded the disabled set");
            Check(!disabledList && resets == 0, "Consecutive toggles globally disabled or rebuilt the list");
            Check(rows.All(row => group.WallpaperUids.Contains(row.Uid)), "The member list exposed wallpapers outside its group");
            rows.CollectionChanged -= Changed;
            list.UnregisterPropertyChangedCallback(Control.IsEnabledProperty, enabledToken);
            enabledToken = 0;
            context.Evidence["DisabledWallpapers"] = saved.DisabledWallpaperUids;
            context.Evidence["CollectionResets"] = resets;
            context.Evidence["ListStayedEnabled"] = !disabledList;

            // The picker must preserve this unsaved name and existing membership.
            ((TextBox)dialog.FindName("GroupName")).Text = "Unsaved group name";
            byte[] beforePicking = await File.ReadAllBytesAsync(Path.Combine(context.Root, "wallpaper_loops.json"));
            // Edit the AutoSuggestBox's input, then open Add before its debounce fires.
            var memberSearch = (AutoSuggestBox)dialog.FindName("SourceSearch");
            var memberInput = FeedbackTestWindow.Descendants<TextBox>(memberSearch).First();
            memberInput.Text = "Wallpaper 079";
            var picker = await OpenPickerAsync();
            var cards = (GridView)picker.FindName("Wallpapers");
            Check(cards.Items.OfType<WallpaperIndexEntry>().All(entry => !group.WallpaperUids.Contains(entry.Uid)),
                "The picker offered enabled or disabled members already in this group");
            cards.SelectedItems.Add(cards.Items[0]); cards.SelectedItems.Add(cards.Items[1]);
            ((ToggleButton)picker.FindName("Favorites")).IsChecked = true;
            await context.WaitAsync(() => cards.Items.Count == 0 && !((ProgressRing)picker.FindName("Progress")).IsActive,
                "Filter without losing hidden selection");
            Check((picker.CanAdd && dialog.IsPrimaryButtonEnabled) && ((TextBlock)picker.FindName("SelectedCount")).Text.Contains('2'),
                "Filtering dropped the selected wallpapers");
            ((ToggleButton)picker.FindName("Favorites")).IsChecked = false;
            await context.WaitAsync(() => cards.Items.Count >= 30 && cards.SelectedItems.Count == 2, "Restore selected cards after filtering");
            Invoke(DialogButton("CloseButton"));
            await WaitForManagerAsync();
            Check(((TextBox)dialog.FindName("GroupName")).Text == "Unsaved group name", "Canceling the picker discarded the group draft");
            byte[] afterCancel = await File.ReadAllBytesAsync(Path.Combine(context.Root, "wallpaper_loops.json"));
            Check(beforePicking.SequenceEqual(afterCancel),
                "Canceling the picker wrote user configuration");
            await context.WaitAsync(() => rows.Count == 1 && rows[0].Uid == group.WallpaperUids[79] && !progress.IsActive,
                "Resume the pending member search after canceling Add");
            memberInput.Text = "";
            await context.WaitAsync(() => rows.Count >= 30 && !progress.IsActive, "Restore unfiltered members");

            picker = await OpenPickerAsync();
            cards = (GridView)picker.FindName("Wallpapers");
            cards.SelectedItems.Add(cards.Items[0]); cards.SelectedItems.Add(cards.Items[1]);
            cards.ScrollIntoView(cards.Items[cards.Items.Count - 1]);
            // Items arrive in batches before their native containers are ready for input.
            await context.WaitAsync(() => cards.Items.Count > 30 && cards.ContainerFromIndex(30) != null,
                "Realize the next picker page");
            await context.WaitForLayoutAsync();
            cards.SelectedItems.Add(cards.Items[30]);
            Check(cards.SelectedItems.Count == 3 && picker.CanAdd, "The picker did not retain all three selected cards");
            string[] added = cards.SelectedItems.Cast<WallpaperIndexEntry>().Select(entry => entry.Uid).ToArray();
            Invoke(DialogButton("PrimaryButton"));
            await WaitForManagerAsync();
            Check(((TextBox)dialog.FindName("GroupName")).Text == "Unsaved group name", "Adding wallpapers replaced the group draft");
            byte[] afterPicking = await File.ReadAllBytesAsync(Path.Combine(context.Root, "wallpaper_loops.json"));
            Check(beforePicking.SequenceEqual(afterPicking),
                "Adding to a draft saved before explicit confirmation");
            await SaveAsync();
            saved = (await store.LoadAsync()).Single();
            context.Evidence["BatchSelection"] = new { Selected = added, Confirmed = picker.SelectedWallpaperUids,
                SavedName = saved.Name, SavedMembers = saved.WallpaperUids };
            Check(saved.Name == "Unsaved group name" && saved.WallpaperUids.Length == 83,
                $"Batch add lost the draft or selected membership: selected {added.Length}, confirmed {picker.SelectedWallpaperUids.Length}, saved {saved.WallpaperUids.Length}");
            Check(saved.WallpaperUids.Take(80).SequenceEqual(group.WallpaperUids) && added.All(saved.WallpaperUids.Contains),
                "Batch add changed the old order or dropped a selection");
            Check(saved.DisabledWallpaperUids.ToHashSet().SetEquals(group.WallpaperUids.Take(3)), "Batch add changed existing disabled members");
            context.Evidence["BatchAdded"] = added;

            // Cancel a picker while its asynchronous filter/page work is pending.
            picker = await OpenPickerAsync();
            ((ToggleButton)picker.FindName("Favorites")).IsChecked = true;
            Invoke(DialogButton("CloseButton"));
            await WaitForManagerAsync();
            Check((await store.LoadAsync()).Single().WallpaperUids.SequenceEqual(saved.WallpaperUids),
                "Canceling a loading picker changed saved membership");

            // Close while a reset is pending. Native container teardown must not
            // start further edits or leave a queued callback touching closed UI.
            ((ToggleButton)dialog.FindName("FavoritesOnly")).IsChecked = true;
            dialog.Hide();
            await shown;
            await context.WaitAsync(() => list.ItemsSource == null, "Release closed rotation view");
            await context.WaitForLayoutAsync();
            Check((await store.LoadAsync()).Single().DisabledWallpaperUids.ToHashSet().SetEquals(saved.DisabledWallpaperUids),
                "Closing changed the saved group");

            async Task SaveAsync() {
                await context.WaitAsync(() => dialog.IsPrimaryButtonEnabled, "Enable save for changed groups");
                watchEdits = false;
                Invoke(DialogButton("PrimaryButton"));
                await context.WaitAsync(() => !dialog.IsPrimaryButtonEnabled && !((ProgressRing)dialog.FindName("LoadProgress")).IsActive,
                    "Save the rotation draft");
                watchEdits = true;
            }

            void CheckBodyPosition() {
                double top = body.TransformToVisual(dialogRoot).TransformPoint(new Windows.Foundation.Point()).Y;
                Check(Math.Abs(top - contentTop) < 0.5 && Math.Abs(body.ActualHeight - contentHeight) < 0.5,
                    "The unsaved badge moved or resized the manager content");
            }

            async Task<WallpaperLoopAddPicker> OpenPickerAsync() {
                var button = (Button)dialog.FindName("AddWallpapersButton");
                await context.WaitAsync(() => button.IsEnabled, "Enable wallpaper picker");
                Invoke(button);
                await context.WaitAsync(() => dialog.ActivePicker is { IsLoaded: true } active
                    && ((GridView)active.FindName("Wallpapers")).Items.Count >= 30
                    && !((ProgressRing)active.FindName("Progress")).IsActive, "Open wallpaper multi-select picker");
                await context.WaitForLayoutAsync();
                Check(dialog.IsLoaded && closedCount == 0, "Opening the picker hid or closed the manager");
                var pickerGrid = (GridView)dialog.ActivePicker!.FindName("Wallpapers");
                var panel = (ItemsWrapGrid)pickerGrid.ItemsPanelRoot;
                double width = pickerGrid.ActualWidth - pickerGrid.Padding.Left - pickerGrid.Padding.Right;
                int columns = Math.Max(1, (int)(width / 176));
                Check(width - columns * panel.ItemWidth < columns + 1, "Picker cards left unused column space");
                var card = (DependencyObject)pickerGrid.ContainerFromIndex(0);
                var typeBadge = FeedbackTestWindow.Descendants<Border>(card).Single(border => border.Name == "TypeBadge");
                Check(typeBadge.VerticalAlignment == VerticalAlignment.Top && typeBadge.HorizontalAlignment == HorizontalAlignment.Left,
                    "The picker type badge must match the library's top-left position");
                return dialog.ActivePicker!;
            }

            async Task WaitForManagerAsync() {
                await context.WaitAsync(() => dialog.ActivePicker == null && dialog.IsLoaded && list.IsEnabled && !progress.IsActive,
                    "Return to the existing rotation draft");
                Check(closedCount == 0, "The manager closed while switching picker layers");
                await context.WaitForLayoutAsync();
            }

            Button DialogButton(string name) => FeedbackTestWindow.Descendants<Button>(dialog)
                // AutoSuggestBox also has a CloseButton; invoke only the dialog's native commands.
                .Except(FeedbackTestWindow.Descendants<Button>((DependencyObject)dialog.Content))
                .Single(button => button.Name == name);
        }
        finally {
            if (enabledToken != 0) list.UnregisterPropertyChangedCallback(Control.IsEnabledProperty, enabledToken);
            if (!shown.IsCompleted) {
                // Failed fixtures may contain drafts. Force only this isolated
                // dialog closed without saving or suppressing the original failure.
                dialog.Closing += (_, args) => args.Cancel = false;
                dialog.ActivePicker?.Cancel();
                dialog.Hide();
                await shown;
            }
            LocalizationTestPage.ReleaseLocalization(dialog);
            if (dialog.Content is DependencyObject content) LocalizationTestPage.ReleaseLocalization(content);
        }
    }

    private static ToggleButton Toggle(ListView list, int index) => FeedbackTestWindow.Descendants<ToggleButton>(
        (DependencyObject)list.ContainerFromIndex(index)).Single();
}
