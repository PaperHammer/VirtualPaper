using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.UIComponent.Dialogs;
using VirtualPaper.WpSettingsPanel.Utils;
using VirtualPaper.WpSettingsPanel.Utils.Interfaces;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Common.Utils.ThreadContext;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.Models;
using VirtualPaper.UIComponent.Templates;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.WpSettingsPanel.ViewModels;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace VirtualPaper.WpSettingsPanel.Views {
    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class ScreenSaver : ArcPage {
        public override Type ArcType => typeof(ScreenSaver);

        public ScreenSaver() {
            this.InitializeComponent();
            this.Unloaded += ScreenSaver_Unloaded;            
            _viewModel = AppServiceLocator.Services.GetRequiredService<ScreenSaverViewModel>();
            this.DataContext = _viewModel;            
        }

        private void ScreenSaver_Unloaded(object sender, RoutedEventArgs e) {
            this.DataContext = null;
            this.Unloaded -= ScreenSaver_Unloaded;
        }

        private async void Preview_Click(object sender, RoutedEventArgs e) {
            if (!_viewModel.CanPreview) return;
            try {
                if (!await _viewModel.PreviewAsync() && IsLoaded)
                    GlobalMessageUtil.ShowInfo("ScreenSaver_PreviewUnavailable", isNeedLocalizer: true);
            }
            catch (Exception ex) {
                ArcLog.GetLogger<ScreenSaver>().Error(ex);
                if (IsLoaded) GlobalMessageUtil.ShowErrorWithDetails("ScreenSaver_PreviewUnavailable", ex.Message, isNeedLocalizer: true);
            }
        }

        private void Page_Loaded(object sender, RoutedEventArgs e) {
            _sourcesLifetime?.Cancel();
            _sourcesLifetime?.Dispose();
            _sourcesLifetime = new CancellationTokenSource();
            if (_displayMonitors != null) _displayMonitors.MonitorChanged -= DisplayMonitors_Changed;
            _displayMonitors = AppServiceLocator.Services.GetRequiredService<IMonitorManagerClient>();
            _displayMonitors.MonitorChanged += DisplayMonitors_Changed;
            _viewModel.UpdateDisplayMonitors(_displayMonitors.Monitors);
            _ = RefreshSourcesAsync(_sourcesLifetime.Token);
            _viewModel.ProcsFiltered.CollectionChanged += WhiteList_CollectionChanged;
            UpdateWhiteListEmptyState();
            _ = _viewModel.ListenForClients();
        }

        private void Page_Unloaded(object sender, RoutedEventArgs e) {
            _sourcesLifetime?.Cancel();
            _sourcesLifetime?.Dispose();
            _sourcesLifetime = null;
            if (_displayMonitors != null) _displayMonitors.MonitorChanged -= DisplayMonitors_Changed;
            _displayMonitors = null;
            _viewModel.ProcsFiltered.CollectionChanged -= WhiteList_CollectionChanged;
            _viewModel.StopListenForClients();
        }

        

        private void RightClickMenuItem_Click(object sender, RoutedEventArgs e) {
            var item = (sender as FrameworkElement).DataContext;
            var procInfo = item as ProcInfo;
            _viewModel.RemoveFromWhiteScr(procInfo);
        }

        private void RemoveWhiteListItem_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement { DataContext: ProcInfo procInfo }) {
                _viewModel.RemoveFromWhiteScr(procInfo);
            }
        }

        private void WhiteList_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) {
            UpdateWhiteListEmptyState();
        }

        private void UpdateWhiteListEmptyState() {
            bool hasApps = _viewModel.ProcsFiltered.Count > 0;
            FilteredListView.Visibility = hasApps ? Visibility.Visible : Visibility.Collapsed;
            WhiteListEmptyState.Visibility = hasApps ? Visibility.Collapsed : Visibility.Visible;
            bool isSearching = !string.IsNullOrEmpty(TargetProName.Text);
            EmptyListTitle.Text = LanguageUtil.GetI18n(
                isSearching ? "ScreenSaver_WhiteListNoResults" : "ScreenSaver_WhiteListEmpty");
            EmptyListDescription.Text = LanguageUtil.GetI18n(
                isSearching ? "ScreenSaver_WhiteListNoResultsDescription" : "ScreenSaver_WhiteListEmptyDescription");
        }

        // Whenever text changes in any of the filtering text boxes, the following function is called:
        private void OnFilterChanged(object sender, TextChangedEventArgs e) {
            // This is a Linq query that selects only items that return True after being passed through
            // the Filter function, and adds all of those selected items to filtered.
            var filtered = _viewModel._whiteListScr.Where(Filter);
            Remove_NonMatching(filtered);
            AddBack_Procs(filtered);
            UpdateWhiteListEmptyState();
        }

        /* When the text in any filter is changed, perform a check on each item in the original
        proc list to see if the item should be displayed, taking into account all three of the
        filters currently applied. If the item passes all three checks for all three filters,
        the function returns true and the item is added to the filtered list above. */
        private bool Filter(ProcInfo proc) {
            return proc.ProcName.Contains(TargetProName.Text, StringComparison.InvariantCultureIgnoreCase);
        }

        /* These functions go through the current list being displayed (procsFiltered), and remove
        any items not in the filtered collection (any items that don'T belong), or add back any items
        from the original allProcs list that are now supposed to be displayed (i.e. when backspace is hit). */
        private void Remove_NonMatching(IEnumerable<ProcInfo> procInfos) {
            for (int i = _viewModel.ProcsFiltered.Count - 1; i >= 0; i--) {
                var item = _viewModel.ProcsFiltered[i];
                // If proc is not in the filtered argument list, remove it from the ListView's source.
                if (!procInfos.Contains(item)) {
                    _viewModel.ProcsFiltered.Remove(item);
                }
            }
        }

        private void AddBack_Procs(IEnumerable<ProcInfo> procInfos) {
            foreach (var item in procInfos) {
                // If item in filtered list is not currently in ListView's source collection, add it back in
                if (!_viewModel.ProcsFiltered.Contains(item)) {
                    _viewModel.ProcsFiltered.Add(item);
                }
            }
        }

        private async Task RefreshSourcesAsync(CancellationToken token) {
            try {
                var groups = await new WallpaperLoopStore().LoadAsync(token);
                token.ThrowIfCancellationRequested();
                _viewModel.UpdateSourceGroups(groups);
                string uid = _viewModel.SourceWallpaperUid;
                if (!string.IsNullOrEmpty(uid)) {
                    var index = AppServiceLocator.Services.GetRequiredService<IWallpaperIndexService>();
                    await index.Initialized.Task.WaitAsync(token);
                    var name = await Task.Run(() => index.Query(0, int.MaxValue).FirstOrDefault(item => item.Uid.Equals(uid, StringComparison.OrdinalIgnoreCase))?.DisplayName, token);
                    token.ThrowIfCancellationRequested();
                    if (_viewModel.SourceWallpaperUid == uid) _viewModel.UpdateSourceWallpaperName(name);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { ArcLog.GetLogger<ScreenSaver>().Error(ex); }
        }

        private async void ChooseWallpaper_Click(object sender, RoutedEventArgs e) {
            if (_choosing || _sourcesLifetime == null) return;
            _choosing = true;
            var token = _sourcesLifetime.Token;
            WallpaperLoopAddPicker? picker = null;
            ArcContentDialog? dialog = null;
            EventHandler? changed = null, completed = null;
            try {
                var index = AppServiceLocator.Services.GetRequiredService<IWallpaperIndexService>();
                await index.Initialized.Task.WaitAsync(token);
                var query = await Task.Run(() => new WallpaperLoopQuery(index.Query(0, int.MaxValue).Where(item =>
                    item.FType is Common.FileType.FImage or Common.FileType.FGif or Common.FileType.FVideo or Common.FileType.FWebZip),
                    uid => index.GetOrganization(uid).Favorite), token);
                token.ThrowIfCancellationRequested();
                picker = new WallpaperLoopAddPicker(query, new WallpaperLoopGroup(), singleSelection: true) {
                    Width = Math.Min(640, Math.Max(240, XamlRoot.Size.Width - 120)),
                    Height = Math.Min(440, Math.Max(180, XamlRoot.Size.Height - 230)),
                };
                dialog = new ArcContentDialog {
                    XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Content = picker,
                    Title = LanguageUtil.GetI18n("ScreenSaver_ChooseWallpaper"),
                    PrimaryButtonText = LanguageUtil.GetI18n("Text_Confirm"), CloseButtonText = LanguageUtil.GetI18n("Text_Cancel"),
                    IsPrimaryButtonEnabled = false,
                };
                changed = (_, _) => dialog.IsPrimaryButtonEnabled = picker.CanAdd;
                completed = (_, _) => dialog.Hide();
                picker.CanAddChanged += changed;
                picker.Completed += completed;
                dialog.PrimaryButtonClick += (_, _) => picker.Confirm();
                await dialog.ShowAsync();
                token.ThrowIfCancellationRequested();
                if (picker.Confirmed && picker.SelectedWallpaperUids.FirstOrDefault() is { } uid) {
                    _viewModel.SetSourceWallpaper(uid, picker.SelectedWallpaperName ?? uid);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { ArcLog.GetLogger<ScreenSaver>().Error(ex); GlobalMessageUtil.ShowException(ex); }
            finally {
                if (picker != null) { picker.CanAddChanged -= changed; picker.Completed -= completed; picker.Dispose(); }
                if (dialog != null) dialog.Content = null;
                _choosing = false;
            }
        }

        private CancellationTokenSource? _sourcesLifetime;
        private void DisplayMonitors_Changed(object? sender, EventArgs args) => CrossThreadInvoker.InvokeOnUIThread(() => {
            if (_sourcesLifetime != null && _displayMonitors != null) _viewModel.UpdateDisplayMonitors(_displayMonitors.Monitors);
        });
        private IMonitorManagerClient? _displayMonitors;
        private bool _choosing;
        private readonly ScreenSaverViewModel _viewModel;
    }
}
