using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.UIComponent.Utils;
using Windows.Graphics;

namespace VirtualPaper.UIOperationTest.Infrastructure;

internal sealed class UiTestContext : IDisposable {
    private readonly Window _window;
    private readonly string _progressPath;
    private Page? _page;
    private Exception? _unhandled;
    private RectInt32? _initialWindowBounds;
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "VirtualPaper.UIOperationTest", Guid.NewGuid().ToString("N"));
    public Dictionary<string, object?> Evidence { get; } = [];

    public UiTestContext(Window window, string progressPath) {
        _window = window;
        _progressPath = progressPath;
        Directory.CreateDirectory(Root);
        Application.Current.UnhandledException += OnUnhandled;
        var position = window.AppWindow.Position;
        var size = window.AppWindow.Size;
        Evidence["HostWindow"] = new { position.X, position.Y, size.Width, size.Height };
    }

    internal static void InitializeHostWindow(Window window) {
        var workArea = SystemUtil.GetDisplayArea(window, DisplayAreaFallback.Nearest).WorkArea;
        double scale = Native.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(window)) / 96d;
        Check(scale > 0 && workArea.Width > 32 && workArea.Height > 32, "The test host needs a usable display work area");
        // Ordinary cases start compact; explicit layout cases can request their own size.
        var size = new SizeInt32(Math.Min((int)Math.Ceiling(960 * scale), workArea.Width - 32),
            Math.Min((int)Math.Ceiling(720 * scale), workArea.Height - 32));
        window.AppWindow.MoveAndResize(CenterInWorkArea(workArea, size));
    }

    private static RectInt32 CenterInWorkArea(RectInt32 workArea, SizeInt32 size) => new(
        workArea.X + (workArea.Width - size.Width) / 2,
        workArea.Y + (workArea.Height - size.Height) / 2, size.Width, size.Height);

    public Task ActivateHostAsync() {
        _window.Activate();
        return ApplicationUi.ActivateOwnedWindowAsync(WinRT.Interop.WindowNative.GetWindowHandle(_window));
    }

    private void OnUnhandled(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs args) {
        try { RecordStep($"Unhandled UI exception (0x{args.Exception.HResult:X8}): {args.Exception}"); }
        catch (Exception ex) { Debug.WriteLine($"Could not record the UI exception: {ex}"); }
        _unhandled ??= args.Exception;
        args.Handled = true;
    }

    public async Task<TPage> OpenAsync<TPage>(FrameworkPayload payload) where TPage : Page {
        RecordStep($"Open {typeof(TPage).Name}: dispose previous page");
        (_page as IDisposable)?.Dispose();
        var frame = new Frame();
        _window.Content = frame;
        Check(frame.Navigate(typeof(TPage), payload), "Page navigation failed");
        RecordStep($"Open {typeof(TPage).Name}: navigated");
        _page = (TPage)frame.Content;
        _window.Activate();
        nint window = WinRT.Interop.WindowNative.GetWindowHandle(_window);
        try {
            await ApplicationUi.ActivateOwnedWindowAsync(window);
            await WaitAsync(() => _page.IsLoaded && _page.ActualWidth > 0 && _page.ActualHeight > 0
                && GetForegroundWindow() == window, "Activate and lay out test window");
        }
        catch (TimeoutException) {
            Evidence["HostWindowState"] = new {
                Window = window.ToInt64(), Foreground = GetForegroundWindow().ToInt64(),
                _page.IsLoaded, _page.ActualWidth, _page.ActualHeight
            };
            SaveFailureSnapshot("host-activation-timeout");
            throw;
        }
        await WaitForLayoutAsync();
        RecordStep($"Open {typeof(TPage).Name}: ready");
        return (TPage)_page;
    }

    public void RecordStep(string message) =>
        File.AppendAllText(_progressPath, $"{DateTimeOffset.Now:O} STEP {message}{Environment.NewLine}");

    public async Task WaitForLayoutAsync() {
        bool rendered = false;
        void OnRendering(object? sender, object args) => rendered = true;
        CompositionTarget.Rendering += OnRendering;
        try { await WaitAsync(() => rendered, "Render test window layout"); }
        finally { CompositionTarget.Rendering -= OnRendering; }
    }

    public async Task ResizeAsync(int width, int height) {
        var position = _window.AppWindow.Position;
        var currentSize = _window.AppWindow.Size;
        _initialWindowBounds ??= new RectInt32(position.X, position.Y, currentSize.Width, currentSize.Height);
        double scale = _page?.XamlRoot?.RasterizationScale ?? 1;
        var size = new SizeInt32((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale));
        var workArea = SystemUtil.GetDisplayArea(_window, DisplayAreaFallback.Nearest).WorkArea;
        Evidence["ResizeRequest"] = new { Width = width, Height = height, Scale = scale,
            PhysicalWidth = size.Width, PhysicalHeight = size.Height, WorkAreaWidth = workArea.Width, WorkAreaHeight = workArea.Height };
        // Keep the requested layout coverage exact; do not silently turn a wide case into a narrow one.
        Check(size.Width <= workArea.Width && size.Height <= workArea.Height,
            $"Required test window {size.Width}x{size.Height} exceeds the display work area {workArea.Width}x{workArea.Height} (scale={scale})");
        var bounds = CenterInWorkArea(workArea, size);
        RecordStep($"Resize host: {width}x{height} DIP, {size.Width}x{size.Height} pixels");
        _window.AppWindow.MoveAndResize(bounds);
        try {
            await WaitAsync(() => _window.AppWindow.Size.Width == size.Width && _window.AppWindow.Size.Height == size.Height
                && _window.AppWindow.Position.X == bounds.X && _window.AppWindow.Position.Y == bounds.Y,
                "Resize owned layout window");
        }
        catch (TimeoutException ex) {
            Evidence["ResizeFailure"] = new { RequestedWidth = size.Width, RequestedHeight = size.Height,
                ActualWidth = _window.AppWindow.Size.Width, ActualHeight = _window.AppWindow.Size.Height, Scale = scale };
            throw new TimeoutException($"Layout window requested {size.Width}x{size.Height}, actual " +
                $"{_window.AppWindow.Size.Width}x{_window.AppWindow.Size.Height} (scale={scale}).", ex);
        }
        await WaitForLayoutAsync();
    }

    public void SaveFailureSnapshot(string name) {
        string path = Path.Combine(VirtualPaper.Common.Constants.CommonPaths.LogDir, "UIOperation", name + ".png");
        WindowSnapshot.Save(WinRT.Interop.WindowNative.GetWindowHandle(_window), path);
        Evidence["HostFailureScreenshot"] = path;
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();

    public async Task WaitAsync(Func<bool> condition, string operation = "UI operation") {
        var timer = Stopwatch.StartNew();
        while (true) {
            await Task.Yield();
            if (_unhandled != null) throw new InvalidOperationException("Unhandled UI exception", _unhandled);
            if (condition()) return;
            if (timer.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException($"{operation} did not complete");
            await Task.Delay(20);
        }
    }

    public static T Pattern<T>(FrameworkElement control, PatternInterface pattern) where T : class {
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(control)
            ?? throw new InvalidOperationException($"No automation peer for {control.Name}");
        return peer.GetPattern(pattern) as T
            ?? throw new InvalidOperationException($"{control.Name} does not expose {pattern}");
    }

    public static void Invoke(Button button) => Pattern<IInvokeProvider>(button, PatternInterface.Invoke).Invoke();
    public static void Check(bool condition, string message) {
        if (!condition) throw new InvalidOperationException(message);
    }

    public void Dispose() {
        try {
            RecordStep("Dispose test page");
            (_page as IDisposable)?.Dispose();
            _window.Content = null;
            if (_initialWindowBounds is { } bounds) _window.AppWindow.MoveAndResize(bounds);
            if (_unhandled != null) throw new InvalidOperationException("Unhandled UI exception", _unhandled);
        }
        finally {
            Application.Current.UnhandledException -= OnUnhandled;
            Directory.Delete(Root, recursive: true);
        }
    }
}
