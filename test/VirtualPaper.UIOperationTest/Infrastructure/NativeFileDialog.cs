using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Infrastructure;

internal static class NativeFileDialog {
    public static void OpenFile(Process ui, nint ownerWindow, string path) => ChooseFile(ui, ownerWindow, path);
    public static void OpenFile(Process ui, nint ownerWindow, AutomationElement opener, string path) => InvokeAndChooseFile(ui, ownerWindow, opener, path);
    public static void OpenFiles(Process ui, nint ownerWindow, IReadOnlyList<string> paths, Action<string>? trace = null) {
        Check(paths.Count > 1, "Multi-file acceptance requires more than one input.");
        string directory = Path.GetDirectoryName(Path.GetFullPath(paths[0]))!;
        Check(paths.All(path => string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), directory, StringComparison.OrdinalIgnoreCase)),
            "Native multi-file inputs must share a directory.");
        ChooseFile(ui, ownerWindow, "", directory, trace, paths.Select(Path.GetFileName).ToArray()!);
    }
    public static void SaveFile(Process ui, nint ownerWindow, string path) => ChooseFile(ui, ownerWindow, path);
    public static void ChooseFolder(Process ui, nint ownerWindow, string path) => ChooseFile(ui, ownerWindow, path);
    public static void Cancel(Process ui, nint ownerWindow) => ChooseFile(ui, ownerWindow, null);
    public static void Cancel(Process ui, nint ownerWindow, AutomationElement opener) => InvokeAndChooseFile(ui, ownerWindow, opener, null);

    private static void InvokeAndChooseFile(Process ui, nint ownerWindow, AutomationElement opener, string? path) {
        Check(opener.Current.ProcessId == ui.Id && AutomationElement.FromHandle(ownerWindow).Current.ProcessId == ui.Id,
            "The picker opener must belong to this test UI");
        // Some providers return only after the modal picker closes. Invoke on
        // another MTA worker so this thread can operate the real native dialog.
        var invocation = Task.Run(() => ApplicationUi.Invoke(opener));
        // If selection fails, session cleanup closes the UI. Observe a late
        // provider fault as well; it must not become an unhandled task error.
        _ = invocation.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        ChooseFile(ui, ownerWindow, path, opening: invocation);
        invocation.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
    }

    private static void ChooseFile(Process ui, nint ownerWindow, string? path, string? directory = null,
        Action<string>? trace = null, IReadOnlyList<string>? files = null, Task? opening = null) {
        string log = Path.Combine(VirtualPaper.Common.Constants.CommonPaths.LogDir, "UIOperation", "native-picker.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        void Record(string message) {
            File.AppendAllText(log, $"{DateTime.UtcNow:O} owner={ownerWindow} {message}\n");
            trace?.Invoke(message);
        }
        Record($"Requested {(path == null ? "cancel" : "selection")}: {directory ?? path}");
        try { ChooseFileCore(ui, ownerWindow, path, directory, Record, files, opening); }
        catch (Exception ex) {
            Record(ex.ToString());
            throw;
        }
    }

    private static void ChooseFileCore(Process ui, nint ownerWindow, string? path, string? directory,
        Action<string> trace, IReadOnlyList<string>? files, Task? opening) {
        if (opening != null) {
            ChooseFileWhileInvoking(ui.Id, ownerWindow, path, trace, opening);
            return;
        }
        var timer = Stopwatch.StartNew();
        AutomationElement? dialog = null;
        nint pickerWindow = 0;
        var candidates = new HashSet<string>();
        while (dialog == null && timer.Elapsed < TimeSpan.FromSeconds(10)) {
            try {
                var ownerRoot = AutomationElement.FromHandle(ownerWindow);
                if ((pickerWindow = FindPickerWindow(ownerRoot, ownerWindow)) != 0) {
                    dialog = AutomationElement.FromHandle(pickerWindow);
                    break;
                }
                foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition)) {
                    nint hwnd = window.Current.NativeWindowHandle;
                    if (hwnd == 0) continue;
                    bool owned = window.Current.ProcessId == ui.Id;
                    for (nint owner = GetWindow(hwnd, 4); !owned && owner != 0; owner = GetWindow(owner, 4))
                        owned = owner == ownerWindow;
                    if (owned) {
                        candidates.Add($"{window.Current.ClassName} {window.Current.Name}");
                        if ((pickerWindow = FindPickerWindow(window, ownerWindow)) != 0) {
                            dialog = AutomationElement.FromHandle(pickerWindow);
                            break;
                        }
                    }
                }
            }
            catch (Exception ex) when (IsTransientProviderError(ex)) {
                // Native picker and XAML popup hosts can be replaced during opening.
            }
            if (dialog == null) Thread.Sleep(100);
        }
        if (dialog == null) {
            var root = AutomationElement.FromHandle(ownerWindow);
            var controls = root.FindAll(TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>()
                .Where(item => item.Current.ControlType == ControlType.Window || item.Current.ControlType == ControlType.Button
                    || item.Current.ControlType == ControlType.ComboBox || (item.Current.ControlType == ControlType.Edit
                        && !item.Current.AutomationId.StartsWith("System.", StringComparison.Ordinal)))
                .Take(120).Select(item => $"{item.Current.ControlType.ProgrammaticName}: {item.Current.AutomationId} {item.Current.Name} class={item.Current.ClassName}");
            throw new InvalidOperationException($"No native file dialog owned by the test UI appeared. Owned windows: {string.Join("; ", candidates)}\n{string.Join("\n", controls)}");
        }
        var filename = WaitForFilename(pickerWindow);
        trace($"Picker hwnd={pickerWindow}, class={dialog.Current.ClassName}");
        trace($"Filename: class={filename.Current.ClassName}, id={filename.Current.AutomationId}, directoryNavigation={directory != null}");
        if (directory != null) {
            // Navigate once, then select real Shell rows. Repeating long absolute
            // paths can exceed the native filename edit's text limit.
            SetFilename(pickerWindow, directory);
            trace("Opening the multi-file input directory.");
            InvokeAction(pickerWindow, 1);
            UiOperationWait.Until(() => FindFilename(AutomationElement.FromHandle(pickerWindow)),
                edit => edit != null && edit.TryGetCurrentPattern(ValuePattern.Pattern, out var value)
                    && ((ValuePattern)value).Current.Value.Length == 0,
                "Navigate to the multi-file input folder", IsTransientProviderError, TimeSpan.FromSeconds(5));
            trace("Input directory navigation completed.");
        }
        if (files != null) {
            var selected = UiOperationWait.Until(() => {
                var rows = AutomationElement.FromHandle(pickerWindow).FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)).Cast<AutomationElement>().ToArray();
                return files.Select(file => rows.SingleOrDefault(row => row.Current.Name == file ||
                    row.Current.Name == Path.GetFileNameWithoutExtension(file))).OfType<AutomationElement>().ToArray();
            }, rows => rows.Length == files.Count, "Show all multi-file input rows", IsTransientProviderError, TimeSpan.FromSeconds(5));
            for (int i = 0; i < selected.Length; i++) {
                var selection = (SelectionItemPattern)selected[i].GetCurrentPattern(SelectionItemPattern.Pattern);
                if (i == 0) selection.Select(); else selection.AddToSelection();
            }
            Check(selected.All(row => ((SelectionItemPattern)row.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected),
                "Native picker did not retain every selected file row.");
            trace($"Selected {selected.Length} actual Shell file rows.");
        }
        else if (path != null) {
            SetFilename(pickerWindow, path);
            trace($"Filename selection retained ({path.Length} characters).");
        }
        int actionId = path == null ? 2 : 1;
        InvokeAction(pickerWindow, actionId, () => {
            trace($"Action {actionId} submitted; waiting for the native picker to close.");
            // Observe the actual dialog closing, not just successful submission.
            // A missing/replaced UIA provider is not success.
            UiOperationWait.Until(() => !IsWindow(pickerWindow) || !IsWindowVisible(pickerWindow), closed => closed,
                $"Native picker action {actionId} (hwnd={pickerWindow})", timeout: TimeSpan.FromSeconds(5));
        });
        trace($"Picker action {actionId} completed.");
    }

    private static void ChooseFileWhileInvoking(int uiId, nint ownerWindow, string? path, Action<string> trace, Task opening) {
        // While Invoke is inside a modal handler, even another UIA query may
        // block. Use only owned Win32 controls until the opener returns.
        nint picker = UiOperationWait.Until(() => {
            if (opening.IsFaulted || opening.IsCanceled) opening.GetAwaiter().GetResult();
            return FindOwnedNativePicker(uiId, ownerWindow);
        }, window => window != 0, "Owned native picker after UIA invocation");
        trace($"Picker hwnd={picker}, native controls during UIA invocation");
        if (path != null) {
            nint edit = UiOperationWait.Until(() => FindNativeControl(picker, "Edit", 1148, 1152),
                control => control != 0 && IsWindowVisible(control) && IsWindowEnabled(control), "Ready native filename edit");
            ApplicationUi.ReplaceTextWithKeyboard(picker, edit, path);
            UiOperationWait.Until(() => ReadNativeText(edit, path.Length + 2), value => value == path,
                "Retain the native picker filename");
            trace($"Filename selection retained ({path.Length} characters).");
        }
        int actionId = path == null ? 2 : 1;
        nint button = UiOperationWait.Until(() => FindNativeControl(picker, "Button", actionId),
            control => control != 0 && IsWindowVisible(control) && IsWindowEnabled(control), $"Ready native picker action {actionId}");
        PostButtonClick(picker, button);
        UiOperationWait.Until(() => !IsWindow(picker) || !IsWindowVisible(picker), closed => closed,
            $"Native picker action {actionId} (hwnd={picker})", timeout: TimeSpan.FromSeconds(5));
        trace($"Picker action {actionId} completed.");
    }

    private static void InvokeAction(nint pickerWindow, int actionId, Action? afterInput = null) {
        // Shell list items also use ID 1. Require a button type or the native
        // Button class; some Windows picker versions expose Open as a Pane
        // with no UIA patterns. Keep submission local to this owned control.
        var condition = new AndCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty, actionId.ToString()),
            new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.SplitButton),
                new PropertyCondition(AutomationElement.ClassNameProperty, "Button")));
        var open = UiOperationWait.Until(
            () => AutomationElement.FromHandle(pickerWindow).FindFirst(TreeScope.Descendants, condition),
            control => control is { Current.IsEnabled: true, Current.IsOffscreen: false },
            $"Ready native picker action {actionId}", IsTransientProviderError)!;
        nint button = open.Current.NativeWindowHandle;
        if (button != 0 && open.Current.ClassName == "Button" && GetDlgCtrlID(button) == actionId) {
            PostButtonClick(pickerWindow, button);
            afterInput?.Invoke();
        }
        else {
            ((InvokePattern)open.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            afterInput?.Invoke();
        }
    }

    private static void PostButtonClick(nint picker, nint button) {
        Check(GetAncestor(button, 2) == picker, "The native action no longer belongs to this picker");
        using var foreground = ApplicationUi.Foreground(picker);
        Check(SetForegroundWindow(picker) || GetForegroundWindow() == picker, "Could not activate the owned native picker");
        // Post the button's standard activation, without requiring UIA focus
        // support or synchronously entering its modal handler.
        Check(PostMessage(button, ButtonClick, 0, 0), "Could not submit the owned native picker action: " + Marshal.GetLastWin32Error());
    }

    private static string ReadNativeText(nint edit, int capacity) {
        var text = new System.Text.StringBuilder(capacity);
        Check(SendMessageTimeout(edit, 0x000D, (nuint)capacity, text, 2, 1000, out _) != 0,
            "Could not read the native filename edit"); // WM_GETTEXT, SMTO_ABORTIFHUNG
        return text.ToString();
    }

    private static AutomationElement WaitForFilename(nint pickerWindow) => UiOperationWait.Until(
        () => FindFilename(AutomationElement.FromHandle(pickerWindow)),
        filename => filename is { Current.IsEnabled: true, Current.IsOffscreen: false }
            && filename.TryGetCurrentPattern(ValuePattern.Pattern, out _),
        $"Ready filename control in picker {pickerWindow}", IsTransientProviderError)!;

    private static nint FindOwnedNativePicker(int uiId, nint ownerWindow) {
        nint found = 0;
        EnumWindows((window, _) => {
            if (!IsWindowVisible(window)) return true;
            GetWindowThreadProcessId(window, out int processId);
            bool owned = processId == uiId;
            for (nint owner = GetWindow(window, 4); !owned && owner != 0; owner = GetWindow(owner, 4)) owned = owner == ownerWindow;
            if (!owned) return true;
            string name = WindowClass(window);
            if (name != "#32770") return true;
            if (FindNativeControl(window, "Edit", 1148, 1152) != 0) found = window;
            return found == 0;
        }, 0);
        return found;
    }

    private static nint FindNativeControl(nint window, string className, params int[] ids) {
        nint found = 0;
        EnumChildWindows(window, (child, _) => {
            if (ids.Contains(GetDlgCtrlID(child)) && WindowClass(child) == className) { found = child; return false; }
            return true;
        }, 0);
        return found;
    }

    private static string WindowClass(nint window) {
        var name = new System.Text.StringBuilder(128);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private static void SetFilename(nint pickerWindow, string value) {
        // Use the native edit's input path so Shell receives the same change notifications as user typing.
        // Read-back alone after ValuePattern.SetValue does not establish that its save handler saw the edit.
        bool entered = false;
        UiOperationWait.Until(() => {
            var edit = FindFilename(AutomationElement.FromHandle(pickerWindow));
            if (edit == null || !edit.Current.IsEnabled || edit.Current.IsOffscreen
                || !edit.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)) return false;
            if (!entered) {
                ApplicationUi.ReplaceTextWithKeyboard(pickerWindow, edit, value);
                entered = true;
            }
            // Provider replacement/read-back retries must not resend keys that Shell may still be consuming.
            return ((ValuePattern)pattern).Current.Value == value;
        }, retained => retained, "Retain the picker filename", IsTransientProviderError);
    }

    private static nint FindPickerWindow(AutomationElement root, nint ownerWindow) {
        // Resolve the native root during discovery, inside its retry boundary.
        // A brokered picker may move out of the owner's UIA subtree afterward.
        var ancestor = FindFilename(root);
        while (ancestor != null) {
            nint handle = ancestor.Current.NativeWindowHandle;
            if (handle != 0) {
                nint window = GetAncestor(handle, 2);
                return window != ownerWindow && IsWindowVisible(window) ? window : 0;
            }
            ancestor = TreeWalker.RawViewWalker.GetParent(ancestor);
        }
        return 0;
    }

    private static bool IsTransientProviderError(Exception ex) => ex is ElementNotAvailableException
        || ex is COMException && (ex.HResult == unchecked((int)0x80010012)
            || ex.HResult == unchecked((int)0x80010108) || ex.HResult == unchecked((int)0x80040201));

    private static AutomationElement? FindFilename(AutomationElement root) {
        var host = root.FindFirst(TreeScope.Descendants, new OrCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty, "FileNameControlHost"),
            new PropertyCondition(AutomationElement.AutomationIdProperty, "FolderNameControlHost")));
        return host?.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit))
            ?? root.FindFirst(TreeScope.Descendants, new AndCondition(
                new OrCondition(new PropertyCondition(AutomationElement.AutomationIdProperty, "1148"),
                    // The native folder picker uses the standard edt1 control, not FileNameControlHost.
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "1152")),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)));
    }

    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    private delegate bool EnumWindowCallback(nint window, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowCallback callback, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, EnumWindowCallback callback, nint parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int processId);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, System.Text.StringBuilder name, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(nint window, uint message, nuint wParam, System.Text.StringBuilder text, uint flags, uint timeout, out nuint result);
    private const uint ButtonClick = 0x00F5; // BM_CLICK
    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessage(nint hwnd, uint message, nuint wParam, nint lParam);
}
