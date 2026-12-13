using System;
using System.Collections.Generic;
using Windows.System;

namespace VirtualPaper.UI.Services;

// 只记录主导航的页面类型，不持有页面、控件或工程；状态继续由原导航缓存管理
internal sealed class MainNavigationHistory(int capacity = 64) {
    internal Type? Current { get; private set; }
    internal Type? Previous => _back.Count == 0 ? null : _back[^1];
    internal bool CanGoBack => _back.Count != 0;

    // 页面构造和导航成功后才更新，重复选中当前项不增加历史
    internal void RecordNavigation(Type page) {
        ArgumentNullException.ThrowIfNull(page);
        if (page == Current) return;
        if (Current != null) {
            if (_back.Count == Math.Max(1, capacity)) _back.RemoveAt(0);
            _back.Add(Current);
        }
        Current = page;
    }

    internal void RecordBack(Type page) {
        ArgumentNullException.ThrowIfNull(page);
        if (page != Previous) throw new InvalidOperationException("The back destination is no longer current.");
        _back.RemoveAt(_back.Count - 1);
        Current = page;
    }

    private readonly List<Type> _back = [];
}

internal static class MainNavigationInput {
    internal static bool IsBackShortcut(VirtualKey key, VirtualKeyModifiers modifiers) =>
        key == VirtualKey.Left && modifiers == VirtualKeyModifiers.Menu;

    // GET_APPCOMMAND_LPARAM：高字中的设备来源标志不属于命令值
    internal static bool IsBackAppCommand(nint lParam) => ((long)lParam >> 16 & 0x0fff) == 1;
}
