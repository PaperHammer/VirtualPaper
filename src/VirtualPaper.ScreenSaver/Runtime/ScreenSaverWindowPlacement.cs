using System.Windows;
using System.Windows.Interop;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.Common.Utils.PInvoke;

namespace VirtualPaper.ScreenSaver.Runtime;

// 每个顶层窗口按自身显示器 DPI 布局，定位始终使用显示器物理像素
internal sealed class ScreenSaverWindowPlacement : IDisposable {
    public ScreenSaverWindowPlacement(Window window, ScreenSaverDisplay display) {
        _window = window;
        _display = display;
        window.SourceInitialized += SourceInitialized;
        window.Closed += WindowClosed;
    }

    public void Update(ScreenSaverDisplay display) { _display = display; Apply(); }

    private void SourceInitialized(object? sender, EventArgs args) {
        _source = HwndSource.FromHwnd(new WindowInteropHelper(_window).Handle);
        _source?.AddHook(WindowMessage);
        Apply();
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled) {
        if (message == 0x02E0) // WM_DPICHANGED：先让 WPF 更新缩放，再恢复全屏物理边界
            _window.Dispatcher.BeginInvoke(() => { if (!_disposed) Apply(); });
        return 0;
    }

    private void Apply() {
        if (_disposed) return;
        nint handle = new WindowInteropHelper(_window).Handle;
        if (handle != 0) Native.SetWindowPos(handle, Native.HWND_TOPMOST, _display.X, _display.Y, _display.Width, _display.Height, (int)Native.SWP_NOACTIVATE);
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        _window.SourceInitialized -= SourceInitialized;
        _window.Closed -= WindowClosed;
        if (_source is { IsDisposed: false }) _source.RemoveHook(WindowMessage);
    }

    private void WindowClosed(object? sender, EventArgs args) => Dispose();

    private readonly Window _window;
    private ScreenSaverDisplay _display;
    private HwndSource? _source;
    private bool _disposed;
}
