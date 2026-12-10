using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace VirtualPaper.UIOperationTest.Infrastructure;

internal static class WindowSnapshot {
    // WebView2 的合成层未必随 PrintWindow 更新，实机像素比较需捕获已置前的本次测试窗口
    public static void SaveVisible(nint hwnd, string path) {
        using var foreground = ApplicationUi.Foreground(hwnd);
        // DWM 的可见边界不含透明的缩放边缘，避免把窗口外的其他界面截进材料
        if (DwmGetWindowAttribute(hwnd, 9, out var bounds, Marshal.SizeOf<Rect>()) != 0)
            throw new InvalidOperationException("Cannot read the owned capture window bounds");
        using var bitmap = new Bitmap(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
        using (var graphics = Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bitmap.Size, CopyPixelOperation.SourceCopy);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bitmap.Save(path, ImageFormat.Png);
    }

    public static void Save(nint hwnd, string path) {
        if (!GetWindowRect(hwnd, out var bounds)) return;
        using var bitmap = new Bitmap(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
        using var graphics = Graphics.FromImage(bitmap);
        nint dc = graphics.GetHdc();
        bool captured;
        try { captured = PrintWindow(hwnd, dc, 2); }
        finally { graphics.ReleaseHdc(dc); }
        if (!captured) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bitmap.Save(path, ImageFormat.Png);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect bounds);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out Rect bounds, int size);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
}
