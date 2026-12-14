using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Linq;
using System.Threading.Tasks;
using VirtualPaper.Common.Utils.DI;
using System.Collections.Generic;
using VirtualPaper.Common.Utils.ThreadContext;
using VirtualPaper.EditPanel.Views;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.UIComponent.Attributes;
using VirtualPaper.UIComponent.Navigation;
using VirtualPaper.UIComponent.Navigation.Interfaces;
using VirtualPaper.UIComponent.Templates;
using VirtualPaper.UIComponent.Utils;
using Workloads.Utils.DraftUtils.Interfaces;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace VirtualPaper.EditPanel {
    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    [KeepAlive]
    public sealed partial class Edit : ArcPage, IConfirmClose {
        public override Type ArcType => typeof(Edit);
        protected override Frame? BackNavigationFrame => FrameCardComp;

        // 工作区保留工程实例，返回只交给其中的添加浮层，不跳回配置页丢失未保存工程
        public override bool CanGoBack => FrameCardComp.Content is WorkSpace workspace ? workspace.CanGoBack : base.CanGoBack;
        public override bool TryGoBack(NavigationTransitionInfo transition) => FrameCardComp.Content is WorkSpace workspace
            ? workspace.TryGoBack(transition) : base.TryGoBack(transition);

        public Edit() {
            this.InitializeComponent();
            ArcContext.AttachLoadingComponent(this.MainHost.LoadingControlHost);
        }

        public async Task<bool> CanCloseAsync() {
            if (FrameCardComp.Content is IConfirmClose currentSubPage) {
                bool canClose = await currentSubPage.CanCloseAsync();

                if (!canClose) {
                    return false;
                }
            }

            return true;
        }

        #region navigate
        private void FrameCardComp_Loaded(object sender, RoutedEventArgs e) {
            if (_ready.Task.IsCompleted) return;
            Payload = new FrameworkPayload() {
                [NaviPayloadKey.EditPage.ToString()] = this,
            };
            NavigateByState(EditPanelState.ConfigSpace);
            _ready.TrySetResult();
        }

        public async Task OpenProjectsAsync(IReadOnlyList<string> paths) {
            await _ready.Task;
            while (true) {
                // Reuse the workspace that owns unsaved projects.
                if (FrameCardComp.Content is not WorkSpace) {
                    Payload?.Remove(NaviPayloadKey.Project);
                    NavigateByState(EditPanelState.WorkSpace);
                }
                if (FrameCardComp.Content is not WorkSpace workspace)
                    throw new InvalidOperationException("The project workspace is not available.");
                await workspace.Ready;
                // Initial loading can fail and navigate back to the start page.
                if (!ReferenceEquals(FrameCardComp.Content, workspace)) continue;
                await workspace.OpenProjectsAsync(paths);
                return;
            }
        }

        public void NavigateByState(EditPanelState nextPanel, params NaviPayloadData[] naviPayloadDatas) {
            CrossThreadInvoker.InvokeOnUIThread(() => {
                Type targetPageType;
                switch (nextPanel) {
                    case EditPanelState.ConfigSpace:
                        targetPageType = typeof(ConfigSpace);
                        break;
                    case EditPanelState.WorkSpace:
                        targetPageType = typeof(WorkSpace);
                        FrameCardComp.BackStack.Clear();
                        FrameCardComp.ForwardStack.Clear();
                        break;
                    default:
                        return;
                }

                if (targetPageType != null) {
                    if (IsNextPageTarget(targetPageType)) {
                        NavigationAnimation.GoForward(FrameCardComp, AppServiceLocator.Services.GetRequiredService<IUserSettingsClient>().Settings);
                    }
                    else if (IsPreviousPageTarget(targetPageType)) {
                        FrameCardComp.GoBack(NavigationAnimation.CreateTransition(AppServiceLocator.Services.GetRequiredService<IUserSettingsClient>().Settings));
                    }
                    else {
                        Payload?.AddRange(naviPayloadDatas);
                        FrameCardComp.Navigate(targetPageType, Payload, NavigationAnimation.CreateTransition(AppServiceLocator.Services.GetRequiredService<IUserSettingsClient>().Settings));
                    }
                }
            });
        }

        private bool IsNextPageTarget(Type targetPageType) {
            if (FrameCardComp.ForwardStack.Count > 0) {
                var nextPage = FrameCardComp.ForwardStack.First();
                return nextPage.SourcePageType == targetPageType;
            }
            return false;
        }

        private bool IsPreviousPageTarget(Type targetPageType) {
            if (FrameCardComp.BackStack.Count > 0) {
                var previousPage = FrameCardComp.BackStack.Last();
                return previousPage.SourcePageType == targetPageType;
            }
            return false;
        }
        #endregion
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
