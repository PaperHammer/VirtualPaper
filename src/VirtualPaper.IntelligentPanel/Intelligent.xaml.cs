using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using System;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.IntelligentPanel.Models;
using VirtualPaper.IntelligentPanel.Utils.Interfaces;
using VirtualPaper.IntelligentPanel.ViewModels;
using VirtualPaper.IntelligentPanel.Views;
using VirtualPaper.IntelligentPanel.Views.Comp;
using VirtualPaper.UIComponent.Navigation;
using VirtualPaper.UIComponent.Templates;
using VirtualPaper.UIComponent.Utils;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace VirtualPaper.IntelligentPanel {
    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class Intelligent : ArcPage {
        public override Type ArcType => typeof(Intelligent);
        protected override Frame? BackNavigationFrame => maskGrid.Visibility == Visibility.Visible ? overlayFrame : ContentFrame;
        public override bool CanGoBack => maskGrid.Visibility == Visibility.Visible || base.CanGoBack;

        public override bool TryGoBack(NavigationTransitionInfo transition) {
            if (base.TryGoBack(transition)) return true;
            if (maskGrid.Visibility != Visibility.Visible) return false;
            HideOverlayPage();
            return true;
        }

        public Intelligent() {
            InitializeComponent();
            Payload = new FrameworkPayload() {
                [NaviPayloadKey.ArcPageContext] = this.ArcContext,
            };
            _viewModel = AppServiceLocator.Services.GetRequiredService<IntelligentViewModel>();
            this.DataContext = _viewModel;
            ArcContext.AttachLoadingComponent(this.MainHost.LoadingControlHost);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e) {
            base.OnNavigatedFrom(e);
            CleanupResources();
        }

        private void CleanupResources() {
            // 清理 ContentFrame
            if (ContentFrame.Content is FrameworkElement content) {
                content.DataContext = null;
            }

            // 清理 overlayFrame
            if (overlayFrame.Content is FrameworkElement overlayContent) {
                overlayContent.DataContext = null;
            }

            // 清理页面引用
            _viewModel.SelectedIntelliPage = null;
        }

        private void SelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs _) {
            SelectorBarItem selectedItem = sender.SelectedItem;
            int currentSelectedIndex = sender.Items.IndexOf(selectedItem);

            Type pageType = currentSelectedIndex switch {
                0 => typeof(StyleTranfer),
                1 => typeof(SuperResolution),
                _ => throw new NotImplementedException(),
            };
            if (ContentFrame.CurrentSourcePageType == pageType) return;
            Payload?.Set(NaviPayloadKey.SelectedIntelliPageIdx, currentSelectedIndex);
            var slideNavigationTransitionEffect = currentSelectedIndex - _previousSelectedIndex > 0 ? SlideNavigationTransitionEffect.FromRight : SlideNavigationTransitionEffect.FromLeft;

            ContentFrame.Navigate(pageType, Payload, NavigationAnimation.CreateTransition(AppServiceLocator.Services.GetRequiredService<IUserSettingsClient>().Settings, slideNavigationTransitionEffect));
        }

        private void ContentFrame_Navigated(object sender, NavigationEventArgs e) {
            int index = e.SourcePageType == typeof(StyleTranfer) ? 0 : 1;
            SelBar.SelectedItem = SelBar.Items[index];
            Payload?.Set(NaviPayloadKey.SelectedIntelliPageIdx, index);
            _previousSelectedIndex = index;
            _viewModel.SelectedIntelliPage = ContentFrame.Content as IIntelligentPage;
        }

        #region overlay page
        private async void AddTaskButton_Click(object sender, RoutedEventArgs e) {
            var intelligentTCS = new ResettableCompletionSource<IIntelliData?>();
            Payload?.Set(NaviPayloadKey.IntelligentCTS, intelligentTCS);
            ShowOverlayPage(typeof(ConfigSpace), Payload);

            try {
                while (true) {
                    var result = await intelligentTCS.Task;
                    if (result == null) {
                        HideOverlayPage();
                        break;
                    }

                    bool acknowledged = false;
                    try { acknowledged = await AppServiceLocator.Services.GetRequiredService<IAiUseNoticeService>().EnsureAcknowledgedAsync(); }
                    catch (Exception ex) { ArcLog.GetLogger<Intelligent>().Error(ex); GlobalMessageUtil.ShowException(ex); }
                    if (!acknowledged) {
                        intelligentTCS.Reset();
                        continue;
                    }
                    
                    var res = _viewModel.AddTask(result);
                    if (res) {
                        GlobalMessageUtil.ShowAutoCloseMessage(LanguageUtil.GetI18n(Constants.I18n.Intelligent_AddTask), InfoBarSeverity.Success, autoCloseDelay: 3000);

                        if (overlayFrame.Content is IIntelligentAddTask ida) {
                            ida.ClearAddTask();
                        }
                        intelligentTCS.Reset();
                    }
                }
            }
            catch (Exception ex) {
                ArcLog.GetLogger<Intelligent>().Error(ex);
            }
        }

        public void ShowOverlayPage(Type pageType, object? parameter) {
            maskGrid.Visibility = Visibility.Visible;
            overlayFrame.Navigate(pageType, parameter, NavigationAnimation.CreateTransition(AppServiceLocator.Services.GetRequiredService<IUserSettingsClient>().Settings));
            RefreshBackNavigation();
        }

        public void HideOverlayPage() {
            if (maskGrid.Visibility != Visibility.Visible) return;
            var completion = Payload?.Get<ResettableCompletionSource<IIntelliData?>>(NaviPayloadKey.IntelligentCTS);
            // 清理页面数据上下文
            if (overlayFrame.Content is FrameworkElement element) {
                element.DataContext = null;
            }

            // 清理 Frame
            overlayFrame.Content = null;
            overlayFrame.DataContext = null;
            Payload?.Remove(NaviPayloadKey.IntelligentCTS);

            maskGrid.Visibility = Visibility.Collapsed;
            RefreshBackNavigation();
            // 返回或点击遮罩都结束添加任务的等待，不留下悬挂的页面会话
            completion?.TrySetResult(null);
        }

        private void MaskGrid_Tapped(object sender, TappedRoutedEventArgs e) {
            HideOverlayPage();
        }

        private void OverlayFrame_Tapped(object sender, TappedRoutedEventArgs e) {
            e.Handled = true;
        }
        #endregion

        private int _previousSelectedIndex = 0;
        private readonly IntelligentViewModel _viewModel;
    }
}
