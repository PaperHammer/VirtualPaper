using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.PlayerWeb.Core.ViewModels;
using VirtualPaper.UIComponent.Utils;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace VirtualPaper.PlayerWeb.Core.WebView.Components.General {
    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class GeneralInfo : Page {
        public GeneralInfo() {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e) {
            base.OnNavigatedTo(e);
            if (e.Parameter is FrameworkPayload payload) {
                if (payload.TryGet(GeneralInfoViewModel.PayloadKey, out GeneralInfoViewModel information)) _viewModel = information;
                else if (payload.TryGet(NaviPayloadKey.IWpBasicData.ToString(), out IWpBasicData data)) _viewModel.UpdateData(data);
                // 缓存页面再次进入时，重新绑定当前信息模型，不能继续显示上一份标签
                Bindings.Update();
            }
        }

        private GeneralInfoViewModel _viewModel = new(null);
    }
}
