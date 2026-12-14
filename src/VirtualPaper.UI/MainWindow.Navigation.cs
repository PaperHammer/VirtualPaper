using System;
using System.Linq;
using System.Threading;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using VirtualPaper.AppSettingsPanel;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.EditPanel;
using VirtualPaper.IntelligentPanel;
using VirtualPaper.UI.Services;
using VirtualPaper.UIComponent.Navigation;
using VirtualPaper.UIComponent.Templates;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.UIComponent.Utils.Extensions;
using VirtualPaper.WpSettingsPanel;
using Windows.System;
using Windows.UI.Core;
using WinUIEx.Messaging;

namespace VirtualPaper.UI;

public sealed partial class MainWindow {
    private void InitializeNavigation() {
        Nav_WpSettings.Tag = typeof(WpSettings);
        Nav_Edit.Tag = typeof(Edit);
        Nav_AppSettings.Tag = typeof(AppSettings);
        Nav_Intelligent.Tag = typeof(Intelligent);
        // ArcWindowHost 已消费普通方向键，这里只接管明确的返回组合键
        _backKeyHandler = Navigation_PreviewKeyDown;
        MainHost.AppRoot.AddHandler(UIElement.PreviewKeyDownEvent, _backKeyHandler, true);
        _backPointerHandler = Navigation_PointerPressed;
        MainHost.AppRoot.AddHandler(UIElement.PointerPressedEvent, _backPointerHandler, true);
        _backMessages = new WindowMessageMonitor(this);
        _backMessages.WindowMessageReceived += Navigation_WindowMessageReceived;
    }

    private void DisposeNavigation() {
        _navigationRequests.Stop();
        if (_backNavigationPage != null) _backNavigationPage.BackNavigationChanged -= Page_BackNavigationChanged;
        _backNavigationPage = null;
        if (_backKeyHandler != null) MainHost.AppRoot.RemoveHandler(UIElement.PreviewKeyDownEvent, _backKeyHandler);
        if (_backPointerHandler != null) MainHost.AppRoot.RemoveHandler(UIElement.PointerPressedEvent, _backPointerHandler);
        if (_backMessages != null) {
            _backMessages.WindowMessageReceived -= Navigation_WindowMessageReceived;
            _backMessages.Dispose();
            _backMessages = null;
        }
        _backKeyHandler = null;
        _backPointerHandler = null;
    }

    private void OnNavigationViewSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args) {
        if (NaviContent == null || args.SelectedItemContainer?.Tag is not Type page
            || ReferenceEquals(args.SelectedItemContainer, _synchronizingSelection)) return;
        SubmitNavigation(new(page));
    }

    private bool SubmitNavigation(MainNavigationRequest request, bool deferProcessing = false) {
        // 窗口正在关闭，或导航已停止时，不再接受新的导航请求
        if (Volatile.Read(ref _isClosing) != 0 || _navigationRequests.IsStopped
            || (request.IsBack && !CanHandleBackRequest())) return false;
        // 即使目标等于当前页也先保存，它可能是用户对上一条待处理请求的撤回
        bool needsProcessing = _navigationRequests.Submit(request);
        // 同步入口可接管尚未执行的排队请求，工程打开仍能立即取得编辑器实例
        if (!deferProcessing && !_navigationRequests.IsProcessing) ProcessNavigationRequests();
        // 原生消息只延后执行，请求顺序已保存；相同批次只投递一次
        else if (needsProcessing) {
            if (!DispatcherQueue.TryEnqueue(ProcessNavigationRequests)) {
                _navigationRequests.Stop();
                _navigationRequests.Complete();
                return false;
            }
        }
        return true;
    }

    private void ProcessNavigationRequests() {
        // 同步入口可能已处理排队请求，迟到的 Dispatcher 回调不重入当前导航
        if (_navigationRequests.IsProcessing) return;
        try {
            while (_navigationRequests.TryTake(out var request)) {
                if (Volatile.Read(ref _isClosing) != 0) { _navigationRequests.Stop(); break; }
                try {
                    try {
                        if (request.IsBack) {
                            if (!CanHandleBackRequest()) continue;
                            if (_backNavigationPage?.TryGoBack(NavigationAnimation.CreateTransition(_userSettings.Settings)) == true) continue;
                        }
                        Type? page = request.IsBack ? _navigationHistory.Previous : request.Page;
                        if (page == null || page == _navigationHistory.Current) continue;
                        var options = _userSettings.Settings.NavigationAnimationsEnabled
                            ? new ArcNavigationOptions(ArcNavigationTransition.Fade) : null;
                        NaviContent.Navigate(page, options: options);
                        if (request.IsBack) _navigationHistory.RecordBack(page);
                        else _navigationHistory.RecordNavigation(page);
                    }
                    finally { SynchronizeNavigationSelection(); }
                }
                catch (Exception ex) {
                    // 本次失败不消耗历史，也不丢掉期间提交的最后一个目标
                    ArcLog.GetLogger<MainWindow>().Error(ex);
                    GlobalMessageUtil.ShowException(ex, arcWindow: this);
                }
            }
        }
        finally { _navigationRequests.Complete(); }
    }

    private void SynchronizeNavigationSelection() {
        try {
            // 只忽略本次主动同步的选中项，其他重入选择仍可替换待处理目标
            _synchronizingSelection = _navigationHistory.Current is { } current
                ? NavigationViewControl.MenuItems.Concat(NavigationViewControl.FooterMenuItems)
                    .OfType<NavigationViewItem>().First(item => Equals(item.Tag, current)) : null;
            if (_synchronizingSelection != null) NavigationViewControl.SelectedItem = _synchronizingSelection;
            ArcPage? page = _navigationHistory.Current is { } pageType && NaviContent.PageMap.TryGetValue(pageType, out var active) ? active : null;
            if (!ReferenceEquals(_backNavigationPage, page)) {
                if (_backNavigationPage != null) _backNavigationPage.BackNavigationChanged -= Page_BackNavigationChanged;
                _backNavigationPage = page;
                if (_backNavigationPage != null) _backNavigationPage.BackNavigationChanged += Page_BackNavigationChanged;
            }
            UpdateBackButton();
        }
        finally { _synchronizingSelection = null; }
    }

    private void Page_BackNavigationChanged(object? sender, EventArgs e) => UpdateBackButton();

    private void UpdateBackButton() => NavigationViewControl.IsBackEnabled =
        _backNavigationPage?.CanGoBack == true || _navigationHistory.CanGoBack;

    private bool CanHandleBackRequest() {
        if (_navigationRequests.IsStopped || Volatile.Read(ref _isClosing) != 0 || Volatile.Read(ref _isCheckingClose) != 0
            || _closeCheckTask != null || (!_navigationRequests.IsProcessing
                && !_navigationHistory.CanGoBack && _backNavigationPage?.CanGoBack != true)) return false;
        if (MainGrid.XamlRoot is not { } root || VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
            .Any(popup => popup.IsOpen && popup.Child is not ToolTip)) return false;
        return true;
    }

    private void Navigation_BackRequested(NavigationView sender, NavigationViewBackRequestedEventArgs args) => SubmitNavigation(MainNavigationRequest.Back);

    private void Navigation_PreviewKeyDown(object sender, KeyRoutedEventArgs args) {
        if (args.Key != VirtualKey.Left) return;
        VirtualKeyModifiers modifiers = VirtualKeyModifiers.None;
        if (IsKeyDown(VirtualKey.Menu)) modifiers |= VirtualKeyModifiers.Menu;
        if (IsKeyDown(VirtualKey.Control)) modifiers |= VirtualKeyModifiers.Control;
        if (IsKeyDown(VirtualKey.Shift)) modifiers |= VirtualKeyModifiers.Shift;
        if (IsKeyDown(VirtualKey.LeftWindows) || IsKeyDown(VirtualKey.RightWindows)) modifiers |= VirtualKeyModifiers.Windows;
        if (MainNavigationInput.IsBackShortcut(args.Key, modifiers) && SubmitNavigation(MainNavigationRequest.Back)) args.Handled = true;
    }

    private static bool IsKeyDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private void Navigation_PointerPressed(object sender, PointerRoutedEventArgs args) {
        // WinUI 子控件可消费侧键而不向 HWND 传递 APPCOMMAND，沿用本窗口的路由输入
        if (args.GetCurrentPoint(MainHost.AppRoot).Properties.IsXButton1Pressed
            && SubmitNavigation(MainNavigationRequest.Back)) args.Handled = true;
    }

    private void Navigation_WindowMessageReceived(object? sender, WindowMessageEventArgs args) {
        // 未被子窗口消费的鼠标／浏览器返回命令会传到主窗口，不安装全局输入钩子
        if (args.Message.MessageId != (uint)Native.WM.APPCOMMAND || !MainNavigationInput.IsBackAppCommand(args.Message.LParam)) return;
        // 到达时就记录请求顺序，执行仍离开原生回调，避免延迟的返回覆盖更晚的点击
        if (!IsActive || !SubmitNavigation(MainNavigationRequest.Back, deferProcessing: true)) return;
        args.Handled = true;
        args.Result = 1;
    }

    private readonly MainNavigationHistory _navigationHistory = new();
    private readonly MainNavigationRequests _navigationRequests = new();
    private NavigationViewItem? _synchronizingSelection;
    private ArcPage? _backNavigationPage;
    private KeyEventHandler? _backKeyHandler;
    private PointerEventHandler? _backPointerHandler;
    private WindowMessageMonitor? _backMessages;
}
