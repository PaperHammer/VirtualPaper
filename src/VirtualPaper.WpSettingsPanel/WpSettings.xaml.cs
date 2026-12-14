using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Linq;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.UIComponent.Navigation;
using VirtualPaper.UIComponent.Templates;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.WpSettingsPanel.Utils;
using VirtualPaper.WpSettingsPanel.Utils.Interfaces;
using VirtualPaper.WpSettingsPanel.ViewModels;
using VirtualPaper.WpSettingsPanel.Views;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace VirtualPaper.WpSettingsPanel {
    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class WpSettings : ArcPage {
        public override Type ArcType => typeof(WpSettings);
        protected override Frame? BackNavigationFrame => ContentFrame;

        public WpSettings() {
            this.InitializeComponent();
            this.Unloaded += WpSettings_Unloaded;
            _viewModel = AppServiceLocator.Services.GetRequiredService<WpSettingsViewModel>();
            this.DataContext = _viewModel;            
            ArcContext.AttachLoadingComponent(this.MainHost.LoadingControlHost);
        }

        private void WpSettings_Unloaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) {
            this.DataContext = null;
            this.Unloaded -= WpSettings_Unloaded;
        }

        #region nav
        private void NvLocal_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args) {
            try {
                if (args.SelectedItemContainer == null) return;
                Type pageType = args.SelectedItemContainer.Name switch {
                    "Nav_LibraryContents" => typeof(LibraryContents),
                    "Nav_ScreenSaver" => typeof(ScreenSaver),
                    "Nav_LockScreen" => typeof(LockScreenPage),
                    _ => throw new NotImplementedException(),
                };

                if (ContentFrame.CurrentSourcePageType == pageType) return;
                ContentFrame.Navigate(pageType, this, NavigationAnimation.CreateTransition(AppServiceLocator.Services.GetRequiredService<IUserSettingsClient>().Settings));
            }
            catch (Exception ex) {
                ArcLog.GetLogger<WpSettings>().Error(ex);
                GlobalMessageUtil.ShowException(ex, key: ex.Message);
            }
        }

        private void ContentFrame_Navigating(object sender, NavigatingCancelEventArgs e) {
            if (ContentFrame.Content is LibraryContents library) library.ExitSelectionMode();
        }

        private void ContentFrame_Navigated(object sender, NavigationEventArgs e) {
            NvLocal.SelectedItem = e.SourcePageType == typeof(LibraryContents) ? Nav_LibraryContents
                : e.SourcePageType == typeof(ScreenSaver) ? Nav_ScreenSaver : Nav_LockScreen;
            LibraryToolbar.Visibility = e.SourcePageType == typeof(LibraryContents) ? Visibility.Visible : Visibility.Collapsed;
        }
        #endregion

        private void Flyout_Opening(object sender, object e) {
            _viewModel.InitFlyoutData();
            LoopControls.Open(_viewModel.Monitors.ElementAtOrDefault(_viewModel.SelectedMonitorIndex));
        }

        private void ScreenControls_Closed(object sender, object e) => LoopControls.Close();

        private void ScreenMonitor_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
            LoopControls?.SetTarget(((GridView)sender).SelectedItem as VirtualPaper.Models.Cores.Interfaces.IMonitor);

        private void ScreenControls_Opened(object sender, object e) {
            // Translation is a composition property, so it cannot be assigned through a Style setter.
            for (DependencyObject? parent = LoopControls; parent != null; parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(parent)) {
                if (parent is not FlyoutPresenter presenter) continue;
                presenter.Translation = new System.Numerics.Vector3(0, 0, 32);
                break;
            }
        }

        private void LoopControls_ManageRequested(object? sender, EventArgs e) {
            ScreenControlsFlyout.Hide();
            ManageWallpaperLoop_Click(sender ?? this, new RoutedEventArgs());
        }

        private async void ManageEffectPresets_Click(object sender, RoutedEventArgs e) {
            try {
                var dialog = new EffectPresetManagerDialog(AppServiceLocator.Services.GetRequiredService<Utils.Interfaces.IWallpaperIndexService>()) {
                    XamlRoot = XamlRoot, RequestedTheme = ActualTheme
                };
                await dialog.ShowAsync();
            }
            catch (Exception ex) { ArcLog.GetLogger<WpSettings>().Error(ex); GlobalMessageUtil.ShowException(ex); }
        }

        private async void ManageWallpaperLoop_Click(object sender, RoutedEventArgs e) {
            try {
                var dialog = new WallpaperLoopManagerDialog(AppServiceLocator.Services.GetRequiredService<Utils.Interfaces.IWallpaperIndexService>(),
                    AppServiceLocator.Services.GetRequiredService<IWallpaperControlClient>().RefreshWallpaperLoopGroupsAsync) {
                    XamlRoot = XamlRoot,
                    RequestedTheme = ActualTheme
                };
                await dialog.ShowAsync();
            }
            catch (Exception ex) { ArcLog.GetLogger<WpSettings>().Error(ex); GlobalMessageUtil.ShowException(ex); }
        }

        private async void ScreenFit_Click(object sender, RoutedEventArgs e) {
            if (sender is not Control control || !control.IsEnabled) return;
            control.IsEnabled = false;
            try {
                var viewModel = ActivatorUtilities.CreateInstance<ScreenFitViewModel>(AppServiceLocator.Services);
                if (_viewModel.SelectedMonitorIndex >= 0 && _viewModel.SelectedMonitorIndex < _viewModel.Monitors.Count) {
                    string deviceId = _viewModel.Monitors[_viewModel.SelectedMonitorIndex].DeviceId;
                    viewModel.SelectedMonitor = viewModel.Monitors.FirstOrDefault(m => m.DeviceId == deviceId) ?? viewModel.SelectedMonitor;
                }
                viewModel.Imported += data => AppServiceLocator.Services.GetRequiredService<LibraryContentsViewModel>().UpdateLib(data);
                var aiNotice = AppServiceLocator.Services.GetRequiredService<IAiUseNoticeService>();
                var dialog = new ScreenFitDialog(viewModel, aiNotice,
                    AppServiceLocator.Services.GetRequiredService<IWallpaperIndexService>()) { XamlRoot = XamlRoot, RequestedTheme = ActualTheme };
                do {
                    await dialog.ShowAsync();
                    if (!dialog.AiNoticeRequested) break;
                    dialog.ResumeAfterNotice = await aiNotice.EnsureAcknowledgedAsync();
                } while (true);
                if (dialog.Applied) {
                    int index = _viewModel.Monitors.ToList().FindIndex(m => m.DeviceId == viewModel.SelectedMonitor?.DeviceId);
                    if (index >= 0) _viewModel.SelectedMonitorIndex = index;
                    _viewModel.UpdateAdjustWindowCache();
                }
            }
            catch (Exception ex) { ArcLog.GetLogger<WpSettings>().Error(ex); GlobalMessageUtil.ShowException(ex); }
            finally { control.IsEnabled = true; }
        }

        private void OnFilterChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) {
            if (sender.Tag is FilterKey fk) {
                _viewModel.OnFilterChanged(fk, sender.Text);
            }
        }

        private void TagFilter_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                _viewModel.TagKeyword = sender.Text;
        }

        private void TagFilter_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args) {
            if (args.SelectedItem is string tag) {
                sender.Text = tag;
                _viewModel.TagKeyword = tag;
            }
        }

        private void SortLibrary_Click(object sender, RoutedEventArgs e) {
            if (sender is RadioMenuFlyoutItem { Tag: string sort }) _viewModel.SortOrder = Enum.Parse<WallpaperSortOrder>(sort);
        }

        private void SortFlyout_Opening(object sender, object e) {
            foreach (var item in ((MenuFlyout)sender).Items.OfType<RadioMenuFlyoutItem>()) {
                item.IsChecked = item.Tag is string sort && Enum.Parse<WallpaperSortOrder>(sort) == _viewModel.SortOrder;
            }
        }

        private void ClearLibraryFilters_Click(object sender, RoutedEventArgs e) {
            tbSearchName.Text = "";
            _viewModel.ClearLibraryFilters();
        }

        private async void OrganizeSelectedLibraryItems_Click(object sender, RoutedEventArgs e) {
            if (ContentFrame.Content is LibraryContents library && sender is MenuFlyoutItem { Tag: string action }) {
                await library.OrganizeSelectedAsync(action);
            }
        }

        private void OrganizationMenu_Opening(object sender, object e) {
            if (ContentFrame.Content is LibraryContents library && sender is MenuFlyout flyout)
                library.UpdateOrganizationMenu(flyout);
        }

        private void SelectLibraryItems_Click(object sender, RoutedEventArgs e) {
            if (ContentFrame.Content is LibraryContents library) {
                library.EnterSelectionMode();
            }
        }

        private void SelectAllLibraryItems_Click(object sender, RoutedEventArgs e) {
            if (ContentFrame.Content is LibraryContents library) {
                library.SelectAllItems();
            }
        }

        private void InvertLibrarySelection_Click(object sender, RoutedEventArgs e) {
            if (ContentFrame.Content is LibraryContents library) {
                library.InvertSelection();
            }
        }

        private async void DeleteSelectedLibraryItems_Click(object sender, RoutedEventArgs e) {
            if (ContentFrame.Content is LibraryContents library) {
                await library.DeleteSelectedItemsAsync();
            }
        }

        private void CancelLibrarySelection_Click(object sender, RoutedEventArgs e) {
            if (ContentFrame.Content is LibraryContents library) {
                library.ExitSelectionMode();
            }
        }

        internal void UpdateLibrarySelectionState(bool isSelecting, int selectedCount) {
            LibraryActionButtons.Visibility = isSelecting ? Visibility.Collapsed : Visibility.Visible;
            LibraryBrowseTools.Visibility = isSelecting ? Visibility.Collapsed : Visibility.Visible;
            LibrarySelectionTools.Visibility = isSelecting ? Visibility.Visible : Visibility.Collapsed;
            LibrarySelectionCount.Text = string.Format(
                LanguageUtil.GetI18n(Constants.I18n.WpLib_SelectedCount),
                selectedCount);
            DeleteSelectedLibraryItems.IsEnabled = selectedCount > 0;
            OrganizeSelectedLibraryItems.IsEnabled = selectedCount > 0;
        }

        private readonly WpSettingsViewModel _viewModel;
    }
}
