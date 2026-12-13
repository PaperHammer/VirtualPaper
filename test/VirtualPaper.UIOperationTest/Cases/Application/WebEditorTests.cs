using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Windows.Automation;
using VirtualPaper.Common;
using VirtualPaper.UIOperationTest.Infrastructure;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Cases;

internal static class WebEditorTests {
    private const string ProjectName = "ui-web-project";
    private const string Marker = "UI_OPERATION_WEB_EDIT";

    public static async Task CreateFilesSaveReopenAndExportAsync(UiTestContext context, bool hardwareAccelerationEnabled = true) {
        string folder = Path.Combine(context.Root, ProjectName);
        string manifest = Path.Combine(folder, ProjectName + ".vpw");
        string output = Path.Combine(context.Root, "web-project-full.zip");
        await using var session = new AppProcessSession();
        await session.StartAsync(settings => settings.UiHardwareAccelerationEnabled = hardwareAccelerationEnabled);
        await AppProcessSession.WaitForJsonAsync(session.SettingsPath,
            json => json["UiHardwareAccelerationEnabled"]?.GetValue<bool>() == hardwareAccelerationEnabled);
        context.Evidence["HardwareAccelerationStartupPreference"] = hardwareAccelerationEnabled;
        context.Evidence["CoreProcessId"] = session.CoreId;
        var ui = await session.OpenUiAsync();
        nint ownerWindow = ui.MainWindowHandle;
        var root = await Task.Run(() => {
            var window = AutomationElement.FromHandle(ownerWindow);
            ApplicationUi.Select(ApplicationUi.Find(window, "App.Navigation.Projects"));
            ApplicationUi.Invoke(ApplicationUi.Find(window, "Projects.New"));
            var templates = ApplicationUi.Find(window, "Projects.Templates");
            var items = templates.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
            Check(items.Count == 2, "Project creation did not display the expected templates");
            ApplicationUi.Select(items[1]);
            ApplicationUi.SetText(ApplicationUi.Find(window, "Projects.Name"), ProjectName);
            ApplicationUi.SetText(ApplicationUi.Find(window, "Projects.Location"), context.Root);
            ApplicationUi.Invoke(ApplicationUi.Find(window, "Projects.Create"));
            try { ApplicationUi.Find(window, "WebEditor.Files"); }
            catch {
                WindowSnapshot.Save(ownerWindow, Path.Combine(Constants.CommonPaths.LogDir, "UIOperation", "web-project-created.png"));
                context.Evidence["InitialUiControls"] = window.FindAll(TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>()
                    .Where(element => !string.IsNullOrEmpty(element.Current.AutomationId) || element.Current.ControlType == ControlType.TreeItem)
                    .Select(element => $"{element.Current.ControlType.ProgrammaticName} {element.Current.AutomationId}: {element.Current.Name} enabled={element.Current.IsEnabled} offscreen={element.Current.IsOffscreen}")
                    .Take(150).ToArray();
                throw;
            }
            return window;
        });
        await AppProcessSession.WaitForJsonAsync(manifest, json => json["name"]?.GetValue<string>() == ProjectName);
        Check(File.Exists(Path.Combine(folder, "index.html")), "Created web project has no entry file");
        context.Evidence["ProjectCreated"] = true;
        await Task.Run(() => {
            CreateItem(root, ownerWindow, "WebEditor.NewFolder", "assets");
            CreateItem(root, ownerWindow, "WebEditor.NewFile", "cancelled.txt", cancel: true);
            CreateItem(root, ownerWindow, "WebEditor.NewFile", "notes.txt");
        });
        await AppProcessSession.WaitAsync(() => Task.FromResult(Directory.Exists(Path.Combine(folder, "assets"))
            && File.Exists(Path.Combine(folder, "notes.txt"))), "Web folder and file created on disk");
        Check(!File.Exists(Path.Combine(folder, "cancelled.txt")), "Cancelling creation added a web file");
        await Task.Run(() => {
            OpenItemMenu(root, ownerWindow, "notes.txt", "WebEditor.DeleteFile");
        });
        await AppProcessSession.WaitAsync(() => Task.FromResult(!File.Exists(Path.Combine(folder, "notes.txt"))), "Web file deleted on disk");
        context.Evidence["CreateCancelAndDeleteVerified"] = true;
        await Task.Run(() => {
            OpenEditorFile(ownerWindow, root, Path.Combine(folder, "index.html"));
        });
        await WaitForEditorStatusAsync(root, "Saved");
        await HardwareAccelerationTests.VerifyWebViewAsync(context, ui, hardwareAccelerationEnabled);
        try { await VerifyTreeFocusPolicyAsync(context, ui, root, folder); }
        catch {
            await Task.Run(() => {
                var focused = AutomationElement.FocusedElement;
                context.Evidence["WebTreeFocusFailure"] = ApplicationUi.IsProcessOwnedBy(focused.Current.ProcessId, ui.Id)
                    ? $"{focused.Current.ControlType.ProgrammaticName} {focused.Current.ClassName} {focused.Current.Name} {focused.Current.HelpText}"
                    : "Focus left this test UI";
                context.Evidence["WebTreeRows"] = ApplicationUi.Find(root, "WebEditor.Files").FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem)).Cast<AutomationElement>()
                    .Select(row => new { row.Current.Name, row.Current.HelpText, row.Current.IsOffscreen, Bounds = row.Current.BoundingRectangle.ToString() }).ToArray();
                WindowSnapshot.Save(ownerWindow, Path.Combine(Constants.CommonPaths.LogDir, "UIOperation", "web-keyboard-failure.png"));
            });
            throw;
        }
        await Task.Run(() => ApplicationUi.TypeAtEditorSurface(ownerWindow,
            ApplicationUi.Find(root, "WebEditor.CodeSurface", visible: true), "<!-- " + Marker + " -->"));
        await WaitForEditorStatusAsync(root, "Unsaved");
        await Task.Run(() => {
            ApplicationUi.Expand(ApplicationUi.Find(root, "Project.File"));
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Project.File.Save", visible: true));
        });
        try {
            await AppProcessSession.WaitAsync(async () => (await AppProcessSession.ReadTextSharedAsync(Path.Combine(folder, "index.html"))).Contains(Marker,
                StringComparison.Ordinal), "Monaco UI edit saved to entry file");
        }
        catch {
            context.Evidence["EntryAfterSave"] = await File.ReadAllTextAsync(Path.Combine(folder, "index.html"));
            await Task.Run(() => WindowSnapshot.Save(ownerWindow,
                Path.Combine(Constants.CommonPaths.LogDir, "UIOperation", "web-editor-after-save.png")));
            throw;
        }
        await AppProcessSession.WaitForJsonAsync(manifest, json => HasPath(json, "assets") && !HasPath(json, "notes.txt"));
        context.Evidence["CodeEditSaved"] = true;
        await session.CloseUiAsync();
        ui = await session.OpenUiAsync();
        ownerWindow = ui.MainWindowHandle;
        await Task.Run(() => {
            root = AutomationElement.FromHandle(ownerWindow);
            ApplicationUi.Select(ApplicationUi.Find(root, "App.Navigation.Projects"));
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Projects.Open"));
            NativeFileDialog.OpenFile(ui, ownerWindow, manifest);
            FindItem(root, "assets");
            OpenEditorFile(ownerWindow, root, Path.Combine(folder, "index.html"));
            var editor = ApplicationUi.Find(root, "WebEditor.CodeSurface", visible: true);
            Check(string.Equals(editor.Current.Name, Path.Combine(folder, "index.html"), StringComparison.OrdinalIgnoreCase),
                "Reopened editor did not load the entry file path");
        });
        await WaitForEditorStatusAsync(root, "Saved");
        await Task.Run(() => {
            WindowSnapshot.Save(ownerWindow, Path.Combine(Constants.CommonPaths.LogDir, "UIOperation", "web-reopened.png"));
            ApplicationUi.Expand(ApplicationUi.Find(root, "Project.File"));
            ApplicationUi.Expand(ApplicationUi.Find(root, "Project.File.Export", visible: true));
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Project.File.ExportFullZip", visible: true));
            NativeFileDialog.SaveFile(ui, ownerWindow, output);
        });
        await AppProcessSession.WaitAsync(() => {
            try {
                // SaveFilePicker creates an empty destination first. Do not lock
                // that placeholder while the exporter deletes and recreates it.
                if (!File.Exists(output) || new FileInfo(output).Length < 22) return Task.FromResult(false);
                using var archive = ZipFile.OpenRead(output);
                var entry = archive.GetEntry("index.html");
                if (entry == null) return Task.FromResult(false);
                using var reader = new StreamReader(entry.Open());
                Check(reader.ReadToEnd().Contains(Marker, StringComparison.Ordinal), "Exported archive lost the UI code edit");
                Check(archive.GetEntry(ProjectName + ".vpw") != null, "Full archive omitted the web project manifest");
                Check(archive.GetEntry("notes.txt") == null, "Exported archive restored a deleted file");
                context.Evidence["ArchiveEntries"] = archive.Entries.Select(item => item.FullName).ToArray();
                return Task.FromResult(true);
            }
            catch (IOException) { return Task.FromResult(false); }
            catch (InvalidDataException) { return Task.FromResult(false); }
        }, "Web project archive exported");
        await VerifySaveAsAsync(context, session, ui, root, folder, manifest);
        await session.StopAsync();
        session.RecordEvidence(context);
        Check(((string[])context.Evidence["RuntimeErrors"]!).Length == 0, "Web editor logged a runtime error; inspect report evidence");
        context.Evidence["CreateFilesSaveReopenAndExportVerified"] = true;
        context.Evidence["RendererTextOcrVerified"] = false;
    }

    private static async Task VerifyTreeFocusPolicyAsync(UiTestContext context, Process ui, AutomationElement root, string folder) {
        nint owner = ui.MainWindowHandle;
        await Task.Run(() => ApplicationUi.ActivateOwnedWindowAsync(owner));
        await Task.Run(() => {
            var tree = ApplicationUi.Find(root, "WebEditor.Files", visible: true);
            var search = ApplicationUi.Find(root, "contentSearchBox");
            var entry = FindItem(root, "index.html", Path.Combine(folder, "index.html"));
            Focus(search);
            KeepFocus(Windows.System.VirtualKey.Tab);
            KeepFocus(Windows.System.VirtualKey.Tab, shift: true);
            Focus(entry);
            KeepFocus(Windows.System.VirtualKey.Tab);
            KeepFocus(Windows.System.VirtualKey.Tab, shift: true);
            KeepFocus(Windows.System.VirtualKey.Up);
            KeepFocus(Windows.System.VirtualKey.Down);
            // Shift+F10 is allowed by the window policy and provides an
            // observable keyboard action alongside the blocked navigation keys.
            ApplicationUi.OpenContextMenu(owner, entry);
            ApplicationUi.Find(root, "WebEditor.DeleteFile", visible: true);
            ApplicationUi.DismissFlyout(owner);
            ApplicationUi.WaitUntilGone(root, "WebEditor.DeleteFile");
            context.Evidence["WebTreeFocusPolicyVerified"] = new {
                OuterTreeKeyboardFocusable = tree.Current.IsKeyboardFocusable,
                UiaItemFocus = true, TabAndShiftTabBlocked = true, TreeArrowKeysBlocked = true, ContextMenu = true
            };
        });

        static void Focus(AutomationElement element) {
            element.SetFocus();
            UiOperationWait.Until(() => AutomationElement.FocusedElement.Equals(element), focused => focused, "Focus the requested tree/search control");
        }

        void KeepFocus(Windows.System.VirtualKey key, bool shift = false) {
            var expected = AutomationElement.FocusedElement;
            ApplicationUi.PressKey(owner, key, shift);
            // ArcWindowHost explicitly blocks Tab/F6 and non-text interaction
            // keys. Observe the negative result across several UI dispatches.
            var elapsed = Stopwatch.StartNew();
            do {
                Check(AutomationElement.FocusedElement.Equals(expected), "Window focus policy allowed an unexpected focus change: " + key);
                Thread.Sleep(25);
            } while (elapsed.Elapsed < TimeSpan.FromMilliseconds(250));
        }
    }

    private static async Task VerifySaveAsAsync(UiTestContext context, AppProcessSession session, Process ui,
        AutomationElement root, string originalFolder, string originalManifest) {
        nint owner = ui.MainWindowHandle;
        string originalEntry = Path.Combine(originalFolder, "index.html");
        byte[] sourceEntry = await File.ReadAllBytesAsync(originalEntry);
        byte[] sourceManifest = await File.ReadAllBytesAsync(originalManifest);
        const string unsaved = "<!-- UI_OPERATION_WEB_SAVE_AS -->";
        string destination = Directory.CreateDirectory(Path.Combine(context.Root, "ui-web-copy")).FullName;
        string copyManifest = Path.Combine(destination, "ui-web-copy.vpw");
        string copyEntry = Path.Combine(destination, "index.html");
        await Task.Run(() => ApplicationUi.TypeAtEditorSurface(owner,
            ApplicationUi.Find(root, "WebEditor.CodeSurface", visible: true), unsaved));
        await WaitForEditorStatusAsync(root, "Unsaved");
        await Task.Run(() => {
            ApplicationUi.Expand(ApplicationUi.Find(root, "Project.File"));
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Project.File.SaveAs", visible: true));
            NativeFileDialog.Cancel(ui, owner);
        });
        await WaitForEditorStatusAsync(root, "Unsaved");
        Check(Enumerable.SequenceEqual(sourceEntry, await File.ReadAllBytesAsync(originalEntry)), "Cancelling Save As changed the original entry");
        Check(!File.Exists(copyManifest), "Cancelling Save As created a project");

        await Task.Run(() => {
            ApplicationUi.Expand(ApplicationUi.Find(root, "Project.File"));
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Project.File.SaveAs", visible: true));
            NativeFileDialog.ChooseFolder(ui, owner, destination);
        });
        await AppProcessSession.WaitForJsonAsync(copyManifest, json => json["name"]?.GetValue<string>() == "ui-web-copy");
        await WaitForEditorStatusAsync(root, "Saved");
        Check((await File.ReadAllTextAsync(copyEntry)).Contains(unsaved), "Save As lost the unsaved editor content");
        Check(Enumerable.SequenceEqual(sourceEntry, await File.ReadAllBytesAsync(originalEntry)), "Save As saved edits into the original entry");
        Check(Enumerable.SequenceEqual(sourceManifest, await File.ReadAllBytesAsync(originalManifest)), "Save As changed the original manifest");
        Check(Directory.Exists(Path.Combine(destination, "assets")), "Save As omitted an empty asset directory");
        Check(!File.Exists(Path.Combine(destination, ProjectName + ".vpw")), "Save As retained the old project manifest name");
        await Task.Run(() => {
            var editor = ApplicationUi.Find(root, "WebEditor.CodeSurface", visible: true);
            Check(string.Equals(editor.Current.Name, copyEntry, StringComparison.OrdinalIgnoreCase), "Save As did not switch the active editor path");
            ApplicationUi.TypeAtEditorSurface(owner, editor, "<!-- UI_OPERATION_COPY_ONLY -->");
        });
        await WaitForEditorStatusAsync(root, "Unsaved");
        await Task.Run(() => {
            ApplicationUi.Expand(ApplicationUi.Find(root, "Project.File"));
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Project.File.Save", visible: true));
        });
        await AppProcessSession.WaitAsync(async () => (await File.ReadAllTextAsync(copyEntry)).Contains("UI_OPERATION_COPY_ONLY"), "Save uses the copied project");
        Check(Enumerable.SequenceEqual(sourceEntry, await File.ReadAllBytesAsync(originalEntry)), "Saving the copy changed the original project");
        await WaitForEditorStatusAsync(root, "Saved");

        string archivePath = Path.Combine(context.Root, "web-copy-full.zip");
        await Task.Run(() => {
            ApplicationUi.Expand(ApplicationUi.Find(root, "Project.File"));
            ApplicationUi.Expand(ApplicationUi.Find(root, "Project.File.Export", visible: true));
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Project.File.ExportFullZip", visible: true));
            NativeFileDialog.SaveFile(ui, owner, archivePath);
        });
        await AppProcessSession.WaitAsync(() => {
            try {
                using var zip = ZipFile.OpenRead(archivePath);
                return Task.FromResult(zip.GetEntry("ui-web-copy.vpw") != null && zip.GetEntry(ProjectName + ".vpw") == null);
            }
            catch (IOException) { return Task.FromResult(false); }
            catch (InvalidDataException) { return Task.FromResult(false); }
        }, "Copied Web project exported");
        await session.CloseUiAsync();
        ui = await session.OpenUiAsync();
        owner = ui.MainWindowHandle;
        await Task.Run(() => {
            root = AutomationElement.FromHandle(owner);
            ApplicationUi.Select(ApplicationUi.Find(root, "App.Navigation.Projects"));
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Projects.Open"));
            NativeFileDialog.OpenFile(ui, owner, copyManifest);
            OpenEditorFile(owner, root, copyEntry);
        });
        await WaitForEditorStatusAsync(root, "Saved");
        await Task.Run(() => {
            Check(string.Equals(ApplicationUi.Find(root, "WebEditor.CodeSurface", visible: true).Current.Name, copyEntry, StringComparison.OrdinalIgnoreCase),
                "Reopening the copy used the original project");
            ApplicationUi.Expand(ApplicationUi.Find(root, "Project.File"));
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Project.File.Open", visible: true));
            NativeFileDialog.OpenFile(ui, owner, originalManifest);
            OpenEditorFile(owner, root, originalEntry);
        });
        await WaitForEditorStatusAsync(root, "Saved");
        Check(Enumerable.SequenceEqual(sourceEntry, await File.ReadAllBytesAsync(originalEntry)), "The original project changed after reopen");
        context.Evidence["SaveAsCancelledWithoutSavingSource"] = true;
        context.Evidence["SaveAsIncludesUnsavedContent"] = true;
        context.Evidence["SaveAsSwitchesSessionAndPreservesSource"] = true;
        context.Evidence["SaveAsBothProjectsReopenAndCopyExports"] = true;
    }

    private static bool HasPath(JsonNode json, string path) => json["files"]!.AsArray().Any(item =>
        string.Equals(item?["path"]?.GetValue<string>()?.TrimEnd('/'), path, StringComparison.OrdinalIgnoreCase));

    private static void CreateItem(AutomationElement root, nint ownerWindow, string action, string name, bool cancel = false) {
        OpenItemMenu(root, ownerWindow, ProjectName, action);
        ApplicationUi.SetText(ApplicationUi.Find(root, "Dialog.ItemName", visible: true), name);
        ApplicationUi.Invoke(ApplicationUi.Find(root, cancel ? "SecondaryButton" : "PrimaryButton", visible: true));
        ApplicationUi.WaitUntilGone(root, "Dialog.ItemName");
        if (!cancel) FindItem(root, name);
    }

    private static void OpenItemMenu(AutomationElement root, nint ownerWindow, string name, string action) {
        using var foreground = ApplicationUi.Foreground(ownerWindow);
        try {
            ApplicationUi.OpenContextMenu(ownerWindow, FindItem(root, name));
            ApplicationUi.Invoke(ApplicationUi.Find(root, action, visible: true));
        }
        catch {
            string path = Path.Combine(Constants.CommonPaths.LogDir, "UIOperation", "web-file-menu");
            WindowSnapshot.Save(ownerWindow, path + ".png");
            File.WriteAllLines(path + ".txt", root.FindAll(TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>()
                .Where(item => !item.Current.IsOffscreen)
                .Select(item => $"{item.Current.ControlType.ProgrammaticName} {item.Current.AutomationId} {item.Current.Name} {item.Current.BoundingRectangle}"));
            throw;
        }
    }

    internal static AutomationElement FindItem(AutomationElement root, string name, string? path = null) {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(10)) {
            var item = ApplicationUi.Find(root, "WebEditor.Files", visible: true).FindAll(TreeScope.Descendants,
                new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem),
                    new PropertyCondition(AutomationElement.NameProperty, name))).Cast<AutomationElement>()
                // 文件选择器关闭后工程仍可能在初始化，过早点击禁用的文件树会丢失打开操作
                .FirstOrDefault(element => !element.Current.IsOffscreen && element.Current.IsEnabled
                    && (path == null || string.Equals(element.Current.HelpText, path, StringComparison.OrdinalIgnoreCase)));
            if (item != null) return item;
            Thread.Sleep(100);
        }
        throw new TimeoutException("Web file tree item not found: " + (path ?? name));
    }

    internal static void OpenEditorFile(nint owner, AutomationElement root, string path) {
        // 多个工程可有同名入口，按当前可见文件树和完整路径定位，避免点到其他工程
        ApplicationUi.InvokeItem(owner, FindItem(root, Path.GetFileName(path), path));
        AppProcessSession.WaitAsync(() => Task.Run(() => root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "WebEditor.CodeSurface"))
                .Cast<AutomationElement>().Any(element => !element.Current.IsOffscreen
                    && string.Equals(element.Current.Name, path, StringComparison.OrdinalIgnoreCase)
                    && element.Current.ItemStatus == "Saved")), "UIA or keyboard opens the requested editor model: " + path).GetAwaiter().GetResult();
    }

    internal static async Task WaitForEditorStatusAsync(AutomationElement root, string expected) {
        try {
            await AppProcessSession.WaitAsync(() => Task.Run(() =>
                ApplicationUi.Find(root, "WebEditor.CodeSurface", visible: true).Current.ItemStatus == expected), "Monaco status " + expected);
        }
        catch {
            string diagnostic = Path.Combine(Constants.CommonPaths.LogDir, "UIOperation", "web-editor-status-failure");
            WindowSnapshot.Save(root.Current.NativeWindowHandle, diagnostic + ".png");
            await Task.Run(() => File.WriteAllLines(diagnostic + ".txt", root.FindAll(TreeScope.Descendants, Condition.TrueCondition)
                .Cast<AutomationElement>().Select(element => $"{element.Current.ControlType.ProgrammaticName} {element.Current.AutomationId} {element.Current.Name} path={element.Current.HelpText} visible={!element.Current.IsOffscreen} enabled={element.Current.IsEnabled} {element.Current.BoundingRectangle}")));
            throw;
        }
    }
}
