using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using VirtualPaper.AppSettingsPanel.Views;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.UIComponent.Navigation;
using VirtualPaper.UIComponent.Templates;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace VirtualPaper.AppSettingsPanel {
    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class AppSettings : ArcPage {
        public override Type ArcType => typeof(AppSettings);
        protected override Frame? BackNavigationFrame => ContentFrame;

        public AppSettings() {
            this.InitializeComponent();
        }

        private void SelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs _) {
            SelectorBarItem selectedItem = sender.SelectedItem;
            int currentSelectedIndex = sender.Items.IndexOf(selectedItem);

            Type pageType = currentSelectedIndex switch {
                0 => typeof(GeneralSetting),
                1 => typeof(PerformanceSetting),
                2 => typeof(SystemSetting),
                3 => typeof(PrivacySetting),
                4 => typeof(OthersSetting),
                _ => throw new NotImplementedException(),
            };
            if (ContentFrame.CurrentSourcePageType == pageType) return;
            var slideNavigationTransitionEffect = currentSelectedIndex - _previousSelectedIndex > 0 ? SlideNavigationTransitionEffect.FromRight : SlideNavigationTransitionEffect.FromLeft;

            ContentFrame.Navigate(pageType, Payload, NavigationAnimation.CreateTransition(AppServiceLocator.Services.GetRequiredService<IUserSettingsClient>().Settings, slideNavigationTransitionEffect));

            _previousSelectedIndex = currentSelectedIndex;
        }

        private void ContentFrame_Navigated(object sender, Microsoft.UI.Xaml.Navigation.NavigationEventArgs e) {
            // 页面内的管理入口沿用此 Frame，标签选择同步到实际显示的设置页
            int index = e.SourcePageType == typeof(GeneralSetting) ? 0
                : e.SourcePageType == typeof(PerformanceSetting) ? 1
                : e.SourcePageType == typeof(SystemSetting) ? 2
                : e.SourcePageType == typeof(PrivacySetting) ? 3 : 4;
            SelBar.SelectedItem = SelBar.Items[index];
            _previousSelectedIndex = index;
        }

        private int _previousSelectedIndex = 0;
    }
}
