using System;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace VirtualPaper.UIComponent.Templates;

public abstract partial class ArcPage {
    /// <summary>当前页内的导航容器；使用原生 Frame 历史，不另存页面或参数</summary>
    protected virtual Frame? BackNavigationFrame => null;

    public event EventHandler? BackNavigationChanged;

    public virtual bool CanGoBack => (BackNavigationFrame?.Content as ArcPage)?.CanGoBack == true
        || BackNavigationFrame?.CanGoBack == true;

    /// <summary>优先返回最内层页面；已由页内处理时，主导航不再消耗历史</summary>
    public virtual bool TryGoBack(NavigationTransitionInfo transition) {
        var frame = BackNavigationFrame;
        if ((frame?.Content as ArcPage)?.TryGoBack(transition) == true) return true;
        if (frame?.CanGoBack != true) return false;
        frame.GoBack(transition);
        return true;
    }

    // 浮层打开或关闭会改变当前容器，也需重新绑定返回状态
    protected void RefreshBackNavigation() {
        // IsLoaded 可先于 Unloaded 回调变为 false，迟到通知也应立即解绑
        if (!IsLoaded) { DetachBackNavigation(); return; }
        var frame = BackNavigationFrame;
        if (!ReferenceEquals(_backFrame, frame)) {
            DetachBackNavigation();
            _backFrame = frame;
            if (_backFrame != null) _backFrame.Navigated += BackFrame_Navigated;
        }
        var page = frame?.Content as ArcPage;
        if (!ReferenceEquals(_backPage, page)) {
            if (_backPage != null) _backPage.BackNavigationChanged -= BackPage_Changed;
            _backPage = page;
            if (_backPage != null) _backPage.BackNavigationChanged += BackPage_Changed;
        }
        BackNavigationChanged?.Invoke(this, EventArgs.Empty);
    }

    private void BackFrame_Navigated(object sender, NavigationEventArgs e) => RefreshBackNavigation();
    private void BackPage_Changed(object? sender, EventArgs e) => RefreshBackNavigation();

    private void DetachBackNavigation() {
        if (_backFrame != null) _backFrame.Navigated -= BackFrame_Navigated;
        if (_backPage != null) _backPage.BackNavigationChanged -= BackPage_Changed;
        _backFrame = null;
        _backPage = null;
    }

    private Frame? _backFrame;
    private ArcPage? _backPage;
}
