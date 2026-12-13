using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using VirtualPaper.Common;
using VirtualPaper.TestSupport;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Infrastructure;

internal static class ApplicationUi {
    public static async Task SelectLanguageAsync(AutomationElement root, string locale) {
        var language = SupportedLanguages.Languages.Single(item => item.Codes[0] == locale);
        string expected = LocalizedTestStrings.Read(AppContext.BaseDirectory, locale, "AppSettings_SelBarItem1_General");
        await Task.Run(() => {
            Select(Find(root, "App.Navigation.Settings"));
            SelectComboIndex(Find(root, "Settings.General.Language"), SupportedLanguages.Languages.IndexOf(language), SupportedLanguages.Languages.Count);
        });
        await AppProcessSession.WaitAsync(() => Task.Run(() => Find(root, "Settings.Tab.General").Current.Name == expected
            && Find(root, "Settings.General.Language").Current.IsEnabled), "Live language " + locale);
    }

    public static void ResizeOwnedWindow(nint window, int width, int height, bool physicalPixels = false) {
        double scale = physicalPixels ? 1 : GetDpiForWindow(window) / 96d;
        Check(scale > 0 && SetWindowPos(window, 0, 0, 0, (int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), 6),
            "Could not resize the owned application window");
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    public static IDisposable Foreground(nint window) => new ForegroundLease(window);

    public static async Task ActivateOwnedWindowAsync(nint window) {
        using var foreground = Foreground(window);
        if (SetForegroundWindow(window) || GetForegroundWindow() == window) return;
        // UIA activation avoids depending on a synthetic title-bar click.
        AutomationElement.FromHandle(window).SetFocus();
        var timer = Stopwatch.StartNew();
        while (GetForegroundWindow() != window && timer.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(50);
        Check(GetForegroundWindow() == window, "The test host did not receive foreground input focus");
    }

    private sealed class ForegroundLease : IDisposable {
        private readonly nint _window;
        private readonly bool _wasTopmost;
        public ForegroundLease(nint window) {
            _window = window;
            _wasTopmost = (GetWindowLongPtr(window, -20).ToInt64() & 8) != 0;
            Check(SetWindowPos(window, -1, 0, 0, 0, 0, 3), "Could not raise the owned test window above desktop overlays");
        }
        public void Dispose() {
            if (!_wasTopmost) SetWindowPos(_window, -2, 0, 0, 0, 0, 0x13);
        }
    }

    public static void Invoke(AutomationElement element) {
        BringIntoView(element);
        ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    public static void Expand(AutomationElement element) {
        BringIntoView(element);
        ((ExpandCollapsePattern)element.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
    }

    public static async Task WithHoveredElementAsync(nint ownerWindow, AutomationElement element, Func<Task> action) {
        using var foreground = Foreground(ownerWindow);
        ClickPointer(ownerWindow, AutomationElement.FromHandle(ownerWindow), 0x0002, 0x0004);
        BringIntoView(element);
        Check(SetForegroundWindow(ownerWindow) || GetForegroundWindow() == ownerWindow, "Could not activate hover owner");
        var bounds = element.Current.BoundingRectangle;
        var point = new NativePoint { X = (int)(bounds.Left + bounds.Width / 2), Y = (int)(bounds.Top + bounds.Height / 2) };
        Check(GetAncestor(WindowFromPoint(point), 2) == ownerWindow, "Hover target is covered by another window");
        Check(GetCursorPos(out var previous), "Could not read the pointer position");
        try {
            var windowBounds = AutomationElement.FromHandle(ownerWindow).Current.BoundingRectangle;
            var outside = new NativePoint { X = (int)(windowBounds.Left + 80), Y = (int)(windowBounds.Top + 12) };
            Check(GetAncestor(WindowFromPoint(outside), 2) == ownerWindow, "The hover reset point is covered by another window");
            HoverAt(outside);
            await Task.Delay(150);
            HoverAt(point);
            await action();
        }
        catch {
            WindowSnapshot.Save(ownerWindow, Path.Combine(Constants.CommonPaths.LogDir, "UIOperation", "hover-target.png"));
            throw;
        }
        finally { SetCursorPos(previous.X, previous.Y); }
    }

    public static async Task VerifyToolTipAsync(nint ownerWindow, AutomationElement element, string expected) {
        using var foreground = Foreground(ownerWindow);
        ClickPointer(ownerWindow, AutomationElement.FromHandle(ownerWindow), 0x0002, 0x0004);
        Check(SetForegroundWindow(ownerWindow) || GetForegroundWindow() == ownerWindow, "Could not activate tooltip owner");
        // A navigation item's center can fall in the gap between its icon and label.
        var label = element.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
        var bounds = (label ?? element).Current.BoundingRectangle;
        var point = new NativePoint { X = (int)(bounds.Left + bounds.Width / 2), Y = (int)(bounds.Top + bounds.Height / 2) };
        Check(GetAncestor(WindowFromPoint(point), 2) == ownerWindow, "The tooltip target is covered by another window");
        Check(GetCursorPos(out var previous), "Could not read the pointer position");
        var windowBounds = AutomationElement.FromHandle(ownerWindow).Current.BoundingRectangle;
        var outside = new NativePoint { X = (int)(windowBounds.Left + 80), Y = (int)(windowBounds.Top + 12) };
        Check(GetAncestor(WindowFromPoint(outside), 2) == ownerWindow, "The tooltip reset point is covered by another window");
        try {
            HoverAt(outside);
            await Task.Delay(150);
            HoverAt(point);
            int processId = element.Current.ProcessId;
            await AppProcessSession.WaitAsync(() => Task.Run(() => {
                try {
                    var windows = AutomationElement.RootElement.FindAll(TreeScope.Children,
                        new PropertyCondition(AutomationElement.ProcessIdProperty, processId)).Cast<AutomationElement>();
                    foreach (var window in windows) {
                        IEnumerable<AutomationElement> tips = window.Current.ControlType == ControlType.ToolTip ? [window] : window.FindAll(TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ToolTip)).Cast<AutomationElement>();
                        foreach (var tip in tips.Where(tip => !tip.Current.IsOffscreen)) {
                            if (tip.Current.Name == expected || tip.FindAll(TreeScope.Descendants,
                                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>()
                                .Any(text => text.Current.Name == expected)) return true;
                        }
                    }
                }
                catch (ElementNotAvailableException) { } // A previous language's tooltip may close during enumeration.
                return false;
            }), "Localized navigation tooltip: " + expected);
        }
        catch (TimeoutException) {
            string snapshot = Path.Combine(Constants.CommonPaths.LogDir, "UIOperation", "navigation-tooltip.png");
            Directory.CreateDirectory(Path.GetDirectoryName(snapshot)!);
            WindowSnapshot.Save(ownerWindow, snapshot);
            GetCursorPos(out var actual);
            File.WriteAllText(Path.ChangeExtension(snapshot, ".txt"),
                $"Target={point.X},{point.Y}; actual={actual.X},{actual.Y}; hit={AutomationElement.FromPoint(new System.Windows.Point(actual.X, actual.Y)).Current.Name}");
            var nodes = AutomationElement.RootElement.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ProcessIdProperty, element.Current.ProcessId))
                .Cast<AutomationElement>().SelectMany(window => new[] { window }.Concat(window.FindAll(TreeScope.Descendants,
                    Condition.TrueCondition).Cast<AutomationElement>()))
                .Where(node => !node.Current.IsOffscreen).Select(node => new {
                    node.Current.AutomationId, node.Current.Name,
                    Type = node.Current.ControlType.ProgrammaticName, Bounds = node.Current.BoundingRectangle.ToString()
                }).ToArray();
            File.WriteAllText(Path.ChangeExtension(snapshot, ".json"), System.Text.Json.JsonSerializer.Serialize(nodes));
            throw;
        }
        finally { SetCursorPos(previous.X, previous.Y); }
    }

    private static void HoverAt(NativePoint point) {
        // Send one real absolute move in virtual-desktop coordinates. Mixing
        // SetCursorPos with an accelerated relative move can miss XAML hit tests.
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77);
        int width = GetSystemMetrics(78), height = GetSystemMetrics(79);
        var move = new NativeInput { Type = 0, Data = new() { Mouse = new() {
            X = (int)(((long)point.X - left) * 65536 / width),
            Y = (int)(((long)point.Y - top) * 65536 / height), Flags = 0x0001 | 0x4000 | 0x8000
        } } };
        Check(SendInput(1, [move], Marshal.SizeOf<NativeInput>()) == 1, "Could not send the hover movement");
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

    public static void SetText(AutomationElement element, string value) {
        BringIntoView(element);
        if (element.Current.ControlType != ControlType.Edit)
            element = element.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)) ?? element;
        if (!element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)) {
            element = element.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit))
                ?? throw new InvalidOperationException("No editable text control");
            pattern = element.GetCurrentPattern(ValuePattern.Pattern);
        }
        ((ValuePattern)pattern).SetValue(value);
    }

    public static void OpenContextMenu(nint ownerWindow, AutomationElement element) {
        BringIntoView(element);
        Check(SetForegroundWindow(ownerWindow) || GetForegroundWindow() == ownerWindow, "Could not activate the test UI");
        element.SetFocus();
        var keys = new NativeInput[] {
            new() { Type = 1, Data = new() { Keyboard = new() { Key = 0x10 } } },
            new() { Type = 1, Data = new() { Keyboard = new() { Key = 0x79 } } },
            new() { Type = 1, Data = new() { Keyboard = new() { Key = 0x79, Flags = 2 } } },
            new() { Type = 1, Data = new() { Keyboard = new() { Key = 0x10, Flags = 2 } } }
        };
        Check(AutomationElement.FocusedElement.Equals(element), "The requested context-menu item did not receive keyboard focus");
        GetWindowThreadProcessId(GetForegroundWindow(), out int foregroundProcess);
        Check(foregroundProcess == element.Current.ProcessId, "The context-menu owner lost activation before opening its menu");
        Check(SendInput((uint)keys.Length, keys, Marshal.SizeOf<NativeInput>()) == keys.Length,
            "Could not send the complete context-menu key sequence.");
    }

    public static void InvokeWithKeyboard(nint ownerWindow, AutomationElement element) {
        using var foreground = Foreground(ownerWindow);
        BringIntoView(element);
        Check(SetForegroundWindow(ownerWindow) || GetForegroundWindow() == ownerWindow, "Could not activate the keyboard input owner");
        element.SetFocus();
        Check(AutomationElement.FocusedElement.Equals(element), "The requested control did not receive keyboard focus");
        // Space activates buttons without invoking a ContentDialog's default
        // command; Enter invokes focused tree/list items.
        ushort key = element.Current.ControlType == ControlType.Button || element.Current.ControlType == ControlType.SplitButton
            ? (ushort)0x20 : (ushort)0x0D;
        var keys = new NativeInput[] {
            new() { Type = 1, Data = new() { Keyboard = new() { Key = key } } },
            new() { Type = 1, Data = new() { Keyboard = new() { Key = key, Flags = 2 } } }
        };
        Check(GetForegroundWindow() == ownerWindow, "The keyboard input owner lost activation before invocation");
        Check(SendInput((uint)keys.Length, keys, Marshal.SizeOf<NativeInput>()) == keys.Length,
            "Could not activate the focused control with the keyboard");
    }

    public static void InvokeItem(nint ownerWindow, AutomationElement element) {
        // A template's named Grid is not the ListViewItem that owns invocation.
        while (element.Current.ControlType != ControlType.ListItem && element.Current.ControlType != ControlType.TreeItem)
            element = TreeWalker.ControlViewWalker.GetParent(element)
                ?? throw new InvalidOperationException("No item container owns the requested element");
        BringIntoView(element);
        if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke)) ((InvokePattern)invoke).Invoke();
        else InvokeWithKeyboard(ownerWindow, element);
    }

    public static void PressKey(nint ownerWindow, Windows.System.VirtualKey key, bool shift = false) {
        GetWindowThreadProcessId(ownerWindow, out int ownerProcess);
        GetWindowThreadProcessId(GetForegroundWindow(), out int foregroundProcess);
        Check(IsProcessOwnedBy(foregroundProcess, ownerProcess)
            && IsProcessOwnedBy(AutomationElement.FocusedElement.Current.ProcessId, ownerProcess),
            "The test UI lost keyboard focus before " + key);
        uint extended = key is Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down
            or Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right
            or Windows.System.VirtualKey.Home or Windows.System.VirtualKey.End ? 1u : 0;
        static NativeInput Key(ushort code, uint flags = 0) => new() { Type = 1, Data = new() { Keyboard = new() { Key = code, Flags = flags } } };
        NativeInput[] keys = shift
            ? [Key(0x10), Key((ushort)key, extended), Key((ushort)key, extended | 2), Key(0x10, 2)]
            : [Key((ushort)key, extended), Key((ushort)key, extended | 2)];
        Check(SendInput((uint)keys.Length, keys, Marshal.SizeOf<NativeInput>()) == keys.Length,
            "Could not send the complete " + key + " key sequence");
    }

    public static void CommitToken(nint ownerWindow, AutomationElement input, string value) {
        using var foreground = Foreground(ownerWindow);
        Check(SetForegroundWindow(ownerWindow) || GetForegroundWindow() == ownerWindow, "Could not activate the token editor");
        SetText(input, value);
        input.SetFocus();
        Check(GetForegroundWindow() == ownerWindow, "The token editor lost focus before Enter");
        var keys = new NativeInput[] {
            new() { Type = 1, Data = new() { Keyboard = new() { Key = 0x0D } } },
            new() { Type = 1, Data = new() { Keyboard = new() { Key = 0x0D, Flags = 2 } } }
        };
        Check(SendInput((uint)keys.Length, keys, Marshal.SizeOf<NativeInput>()) == keys.Length, "Could not commit the token with Enter");
    }

    public static void OpenPointerContextMenu(nint ownerWindow, AutomationElement element) => ClickPointer(ownerWindow, element, 0x0008, 0x0010);

    public static T OpenPointerContextMenu<T>(nint ownerWindow, AutomationElement element, Func<T> waitForMenu) {
        T result = default!;
        ClickPointer(ownerWindow, element, 0x0008, 0x0010, () => result = waitForMenu());
        return result;
    }

    public static void ClickPointerElement(nint ownerWindow, AutomationElement element, Action? afterInput = null) {
        using var foreground = Foreground(ownerWindow);
        ClickPointer(ownerWindow, element, 0x0002, 0x0004, afterInput);
    }

    public static async Task WakeScreenSaverAsync(nint ownerWindow, Process screenSaver, bool usePointer = false) {
        GetWindowThreadProcessId(ownerWindow, out int ownerProcess);
        Check(ownerProcess == screenSaver.Id, "The wake window no longer belongs to this screen saver");
        using var foreground = Foreground(ownerWindow);
        if (!usePointer) {
            Check(SetForegroundWindow(ownerWindow) || GetForegroundWindow() == ownerWindow, "Could not activate the owned screen saver for keyboard wake");
            var keys = new NativeInput[] {
                new() { Type = 1, Data = new() { Keyboard = new() { Key = 0x1B } } },
                new() { Type = 1, Data = new() { Keyboard = new() { Key = 0x1B, Flags = 2 } } }
            };
            Check(SendInput((uint)keys.Length, keys, Marshal.SizeOf<NativeInput>()) == keys.Length, "Could not send keyboard wake input");
            await screenSaver.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            return;
        }
        // Core 接收全局原始输入，唤醒无需抢占焦点；仍只在本次屏保窗口内发送真实输入
        var bounds = AutomationElement.FromHandle(ownerWindow).Current.BoundingRectangle;
        var point = new NativePoint { X = (int)(bounds.Left + bounds.Width / 2), Y = (int)(bounds.Top + bounds.Height / 2) };
        Check(GetCursorPos(out var previous), "Could not read the wake pointer position");
        // Keep a clear displacement even when the pointer already rests near the center.
        if (Math.Abs((long)point.X - previous.X) < 16 && Math.Abs((long)point.Y - previous.Y) < 16)
            point.X += 32;
        Check(GetAncestor(WindowFromPoint(point), 2) == ownerWindow, "Screen saver wake target is covered by another window");
        Check(SetCursorPos(point.X, point.Y), "Could not position wake pointer");
        try {
            mouse_event(0x0001, 1, 0, 0, 0);
            // Core reads the cursor position when handling raw input; restoring it early can hide the movement.
            await screenSaver.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally { SetCursorPos(previous.X, previous.Y); }
    }

    public static void BackShortcut(nint ownerWindow) {
        using var foreground = Foreground(ownerWindow);
        Check(SetForegroundWindow(ownerWindow) || GetForegroundWindow() == ownerWindow, "Could not activate the test UI for Back");
        keybd_event(0x12, 0, 0, 0); // Alt
        try {
            keybd_event(0x25, 0, 1, 0); // Extended Left
            keybd_event(0x25, 0, 3, 0);
        }
        finally { keybd_event(0x12, 0, 2, 0); }
    }

    public static void BackPointer(nint ownerWindow, AutomationElement element, Action afterInput) {
        using var foreground = Foreground(ownerWindow);
        ClickPointer(ownerWindow, element, 0x0080, 0x0100, afterInput, buttonData: 1);
    }

    private static void ClickPointer(nint ownerWindow, AutomationElement element, uint down, uint up, Action? afterInput = null, uint buttonData = 0) {
        BringIntoView(element);
        Check(SetForegroundWindow(ownerWindow) || GetForegroundWindow() == ownerWindow, "Could not activate the test UI");
        var bounds = element.Current.BoundingRectangle;
        var point = new NativePoint { X = (int)(bounds.Left + Math.Min(80, bounds.Width / 2)),
            Y = (int)(bounds.Top + Math.Min(12, bounds.Height / 2)) };
        nint hit = WindowFromPoint(point);
        GetWindowThreadProcessId(hit, out int processId);
        Check(processId == element.Current.ProcessId || GetAncestor(hit, 2) == ownerWindow,
            "Pointer target is covered by another application's window");
        Check(GetCursorPos(out var previous) && SetCursorPos(point.X, point.Y), "Could not position the pointer over the owned row");
        try {
            mouse_event(down, 0, 0, buttonData, 0);
            mouse_event(up, 0, 0, buttonData, 0);
            // Explorer handles notification clicks asynchronously. Keep the
            // pointer on the icon until the expected menu has actually opened.
            afterInput?.Invoke();
        }
        finally { SetCursorPos(previous.X, previous.Y); }
    }

    public static void TypeAtEditorSurface(nint ownerWindow, AutomationElement surface, string text) {
        using var foreground = Foreground(ownerWindow);
        Check(SetForegroundWindow(ownerWindow) || GetForegroundWindow() == ownerWindow, "Could not activate the editor window");
        GetWindowThreadProcessId(ownerWindow, out int ownerProcess);
        // A renderer's accessibility fragment may include unrelated views.
        // Focus the browser's editable peer by its exact file path, rather than
        // selecting the first editable descendant after Save As/reopening.
        string path = surface.Current.Name;
        Check(!string.IsNullOrWhiteSpace(path), "The current editor file path is empty");
        // Move through the file tree before re-entering the browser. A modal
        // Save As can leave the DOM's old focus intact after the host loses it.
        var tree = Find(AutomationElement.FromHandle(ownerWindow), "WebEditor.Files", visible: true);
        var file = tree.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem))
            .Cast<AutomationElement>().First(control => control.Current.HelpText.Equals(path, StringComparison.OrdinalIgnoreCase));
        BringIntoView(file);
        UiOperationWait.Until(() => {
            file.SetFocus();
            return AutomationElement.FocusedElement.Equals(file);
        }, focused => focused, "Focus the current file before entering its editor");
        var editor = UiOperationWait.Until(() => surface.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.IsKeyboardFocusableProperty, true),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false))).Cast<AutomationElement>().FirstOrDefault(control =>
                IsProcessOwnedBy(control.Current.ProcessId, ownerProcess)
                && control.Current.Name.Contains(path, StringComparison.OrdinalIgnoreCase)), control => control != null,
            "Ready editor focus target for the current file")!;
        editor.SetFocus();
        int editorProcess = UiOperationWait.Until(() => {
            var focused = AutomationElement.FocusedElement;
            int process = focused.Current.ProcessId;
            return process != ownerProcess && focused.Current.ControlType == ControlType.Edit
                && IsProcessOwnedBy(process, ownerProcess)
                && focused.Current.Name.Contains(path, StringComparison.OrdinalIgnoreCase) ? process : 0;
        }, process => process != 0, "Focus the requested browser editor", timeout: TimeSpan.FromSeconds(5));
        nint activeWindow = GetForegroundWindow();
        GetWindowThreadProcessId(activeWindow, out int activeProcess);
        Check(IsProcessOwnedBy(activeProcess, ownerProcess), $"The owned editor window lost activation before typing: foreground={activeWindow}/{activeProcess}, expected UI={ownerProcess}, editorProcess={editorProcess}");
        keybd_event(0x11, 0, 0, 0);
        try {
            keybd_event(0x24, 0, 1, 0);
            keybd_event(0x24, 0, 3, 0);
        }
        finally { keybd_event(0x11, 0, 2, 0); }
        var input = new NativeInput[text.Length * 2];
        for (int i = 0; i < text.Length; i++) {
            input[i * 2] = new() { Type = 1, Data = new() { Keyboard = new() { Scan = text[i], Flags = 4 } } };
            input[i * 2 + 1] = new() { Type = 1, Data = new() { Keyboard = new() { Scan = text[i], Flags = 6 } } };
        }
        for (int i = 0; i < input.Length; i += 2) {
            // IntelliSense reports its suggestion as accessibility focus while
            // keys still go to the editor. Keep the owned renderer/foreground
            // checks without requiring the original edit peer to stay focused.
            var focused = AutomationElement.FocusedElement;
            nint foregroundWindow = GetForegroundWindow();
            GetWindowThreadProcessId(foregroundWindow, out int foregroundProcess);
            Check(IsProcessOwnedBy(foregroundProcess, ownerProcess) && focused.Current.ProcessId == editorProcess,
                $"The owned browser editor lost keyboard focus during typing: foreground={foregroundWindow}/{foregroundProcess}, UI={ownerProcess}, editor={focused.Current.ProcessId}/{editorProcess}, class={focused.Current.ClassName}");
            Check(SendInput(2, [input[i], input[i + 1]], Marshal.SizeOf<NativeInput>()) == 2,
                "Could not send text to the owned editor surface: " + Marshal.GetLastWin32Error());
            Thread.Sleep(20); // Pace real key events so browser input is not flooded in one dispatch.
        }
    }

    internal static bool IsProcessOwnedBy(int processId, int ownerId) {
        var visited = new HashSet<int>();
        try {
            while (processId > 0 && visited.Add(processId)) {
                if (processId == ownerId) return true;
                using var process = Process.GetProcessById(processId);
                using var parent = VirtualPaper.Common.Utils.PInvoke.Native.ParentProcessUtilities.GetParentProcess(process.Handle);
                if (parent == null) return false;
                processId = parent.Id;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or System.ComponentModel.Win32Exception) { }
        return false;
    }

    public static void DismissFlyout(nint ownerWindow) {
        Check(SetForegroundWindow(ownerWindow) || GetForegroundWindow() == ownerWindow, "Could not activate the test UI");
        keybd_event(0x1B, 0, 0, 0);
        keybd_event(0x1B, 0, 2, 0);
    }

    public static void ReplaceTextWithKeyboard(nint ownerWindow, AutomationElement element, string text) {
        using var foreground = Foreground(ownerWindow);
        Check(SetForegroundWindow(ownerWindow) || GetForegroundWindow() == ownerWindow, "Could not activate the text input owner");
        element.SetFocus();
        Check(AutomationElement.FocusedElement.Equals(element) && GetForegroundWindow() == ownerWindow,
            "The owned text input did not receive keyboard focus");
        ReplaceFocusedText(ownerWindow, text);
    }

    public static void ReplaceTextWithKeyboard(nint ownerWindow, nint edit, string text) {
        using var foreground = Foreground(ownerWindow);
        Check(GetAncestor(edit, 2) == ownerWindow, "The native edit no longer belongs to this picker");
        Check(SetForegroundWindow(ownerWindow) || GetForegroundWindow() == ownerWindow, "Could not activate the native text input owner");
        Check(PostMessage(ownerWindow, 0x0028, edit, 1), "Could not focus the native filename edit"); // WM_NEXTDLGCTL
        uint thread = GetWindowThreadProcessId(ownerWindow, out _);
        UiOperationWait.Until(() => {
            var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
            return GetGUIThreadInfo(thread, ref info) && info.Focus == edit;
        }, focused => focused, "Focus the native filename edit");
        ReplaceFocusedText(ownerWindow, text);
    }

    private static void ReplaceFocusedText(nint ownerWindow, string text) {
        Check(GetForegroundWindow() == ownerWindow, "The text input owner lost activation before replacing text");
        keybd_event(0x11, 0, 0, 0); // Ctrl+A replaces the existing filename, including its suggested extension.
        try {
            keybd_event(0x41, 0, 0, 0);
            keybd_event(0x41, 0, 2, 0);
        }
        finally { keybd_event(0x11, 0, 2, 0); }
        var input = new NativeInput[text.Length * 2];
        for (int i = 0; i < text.Length; i++) {
            input[i * 2] = new() { Type = 1, Data = new() { Keyboard = new() { Scan = text[i], Flags = 4 } } };
            input[i * 2 + 1] = new() { Type = 1, Data = new() { Keyboard = new() { Scan = text[i], Flags = 6 } } };
        }
        Check(GetForegroundWindow() == ownerWindow, "The text input owner lost activation before typing");
        Check(SendInput((uint)input.Length, input, Marshal.SizeOf<NativeInput>()) == input.Length,
            "Could not send the complete text to the owned control");
    }

    public static void WaitUntilGone(AutomationElement root, string id) {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(5)) {
            try {
                if (Matches(root, id, includePopups: true).All(element => element.Current.IsOffscreen)) return;
            }
            catch (ElementNotAvailableException) {
                try { _ = root.Current.ProcessId; }
                catch (ElementNotAvailableException) { return; } // The containing window itself closed.
            }
            Thread.Sleep(100);
        }
        throw new TimeoutException($"UI element did not close: {id}");
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nuint extraInfo);
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int processId);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, nuint extraInfo);
    [StructLayout(LayoutKind.Sequential)] private struct NativeInput { public uint Type; public NativeInputData Data; }
    [StructLayout(LayoutKind.Explicit)] private struct NativeInputData {
        [FieldOffset(0)] public NativeKeyboard Keyboard;
        [FieldOffset(0)] public NativeMouse Mouse;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeKeyboard { public ushort Key, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeMouse { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, NativeInput[] inputs, int size);
    [StructLayout(LayoutKind.Sequential)] private struct GuiThreadInfo {
        public uint Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    public static AutomationElement Find(AutomationElement root, string id, bool visible = false, bool enabled = true) {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(10)) {
            try {
                var element = Matches(root, id, includePopups: visible).FirstOrDefault(item => (!enabled || item.Current.IsEnabled) && (!visible || !item.Current.IsOffscreen));
                if (element != null) return element;
            }
            catch (ElementNotAvailableException) { }
            Thread.Sleep(100);
        }
        throw new TimeoutException($"UI Automation element not found: {id}");
    }

    public static AutomationElement FindWindow(int processId, string descendantId) {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(10)) {
            foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ProcessIdProperty, processId))) {
                try {
                    if (window.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.AutomationIdProperty, descendantId)) is { } control
                        && !control.Current.IsOffscreen) return window;
                }
                catch (ElementNotAvailableException) { }
            }
            Thread.Sleep(100);
        }
        throw new TimeoutException($"Window in process {processId} with control {descendantId} not found");
    }

    public static AutomationElement DialogButton(AutomationElement root, string id) {
        // TabView also exposes a CloseButton. Wait for the real dialog and
        // restrict lookup to it instead of accidentally closing an editor tab.
        var parent = Find(root, "PrimaryButton", visible: true);
        while ((parent = TreeWalker.RawViewWalker.GetParent(parent)) != null) {
            var buttons = parent.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
                .Cast<AutomationElement>().Where(e => !e.Current.IsOffscreen && e.Current.IsEnabled).ToArray();
            if (!buttons.Any(e => e.Current.AutomationId == "SecondaryButton")) continue;
            var matches = buttons.Where(e => e.Current.AutomationId == id).ToArray();
            if (matches.Length == 1) return matches[0];
        }
        throw new InvalidOperationException("Unsaved dialog ancestor not found");
    }

    private static IEnumerable<AutomationElement> Matches(AutomationElement root, string id, bool includePopups) {
        var condition = new PropertyCondition(AutomationElement.AutomationIdProperty, id);
        foreach (AutomationElement element in root.FindAll(TreeScope.Descendants, condition)) yield return element;
        if (!includePopups) yield break;
        // WinUI can expose a flyout as a separate top-level automation window,
        // especially after another flyout has reused its popup host. Stay within
        // this exact UI process; never search other running application instances.
        foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children,
            new PropertyCondition(AutomationElement.ProcessIdProperty, root.Current.ProcessId))) {
            if (window.Equals(root)) continue;
            foreach (AutomationElement element in window.FindAll(TreeScope.Descendants, condition)) yield return element;
        }
    }

    public static void Select(AutomationElement element) {
        BringIntoView(element);
        if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection))
            ((SelectionItemPattern)selection).Select();
        else
            ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    public static void BringIntoView(AutomationElement element) {
        if (!element.Current.IsOffscreen) return;
        if (element.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var scrollItem)) {
            ((ScrollItemPattern)scrollItem).ScrollIntoView();
            for (int i = 0; element.Current.IsOffscreen && i < 10; i++) Thread.Sleep(100);
            if (!element.Current.IsOffscreen) return;
            // 部分 WinUI 控件提供 ScrollItem，但不会滚动外层页面，继续查找实际滚动容器
        }
        var parent = TreeWalker.ControlViewWalker.GetParent(element);
        while (parent != null) {
            if (parent.TryGetCurrentPattern(ScrollPattern.Pattern, out var scrolling)) {
                var scroll = (ScrollPattern)scrolling;
                if (scroll.Current.VerticallyScrollable) {
                    scroll.SetScrollPercent(ScrollPattern.NoScroll, 0);
                    Thread.Sleep(100);
                }
                for (int i = 0; element.Current.IsOffscreen && scroll.Current.VerticallyScrollable && i < 10; i++) {
                    scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.LargeIncrement);
                    Thread.Sleep(100);
                }
                if (!element.Current.IsOffscreen) return;
            }
            parent = TreeWalker.ControlViewWalker.GetParent(parent);
        }
        Check(!element.Current.IsOffscreen, $"No scroll container for {element.Current.AutomationId}");
    }

    public static string SelectComboIndex(AutomationElement combo, int index, int count, bool closesWindow = false) {
        BringIntoView(combo);
        var expand = (ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern);
        expand.Expand();
        try {
            var timer = Stopwatch.StartNew();
            AutomationElementCollection items;
            do {
                items = combo.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
                if (items.Count == count) break;
                Thread.Sleep(100);
            } while (timer.Elapsed < TimeSpan.FromSeconds(5));
            Check(items.Count == count, $"Expected {count} options in {combo.Current.AutomationId}, found {items.Count}");
            string label = items[index].Current.Name;
            ((SelectionItemPattern)items[index].GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            return label;
        }
        finally {
            // Backdrop changes close the UI; language changes temporarily disable
            // this control while saving. Neither permits a trailing Collapse call.
            if (!closesWindow && combo.Current.IsEnabled) expand.Collapse();
        }
    }

    public static string SelectedLabel(AutomationElement combo) {
        var selected = ((SelectionPattern)combo.GetCurrentPattern(SelectionPattern.Pattern)).Current.GetSelection();
        Check(selected.Length == 1, $"Expected one selection in {combo.Current.AutomationId}");
        return selected[0].Current.Name;
    }
}
