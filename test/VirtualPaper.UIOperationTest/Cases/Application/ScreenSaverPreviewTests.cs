using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows.Automation;
using Empty = Google.Protobuf.WellKnownTypes.Empty;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.UIOperationTest.Infrastructure;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Cases;

internal static class ScreenSaverPreviewTests {
    public static async Task RunAsync(UiTestContext context) {
        await using var session = new AppProcessSession();
        await session.StartAsync(settings => {
            settings.WaitingTime = 60;
            settings.ApplicationTheme = AppTheme.Light;
            settings.SystemBackdrop = AppSystemBackdrop.Default;
        });
        string payload = Environment.GetEnvironmentVariable("VIRTUALPAPER_TEST_BUILTIN_PAYLOAD")
            ?? Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("VIRTUALPAPER_TEST_CORE_EXE"))!, "BuiltInWallpapers");
        string source = Path.Combine(payload, "vp-emerald-morning", "vp-emerald-morning.png");
        Check(File.Exists(source), "Bundled Emerald Morning source is missing");
        var fixture = await WallpaperFixture.ImportAsync(session, source);
        fixture.Data.Title = "Emerald Morning";
        await fixture.Data.SaveMetadataAsync();
        await fixture.ApplyAsync();
        var root = fixture.Root;
        string folder = Path.Combine(Constants.CommonPaths.LogDir, "UIOperation", "ScreenSaverMedia");
        Directory.CreateDirectory(folder);
        string sizeLabel = string.Empty;
        await Task.Run(() => {
            ApplicationUi.Select(ApplicationUi.Find(root, "Library.Tab.ScreenSaver"));
            ((ExpandCollapsePattern)ApplicationUi.Find(root, "ScreenSaver.Options").GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
            Toggle(root, "ScreenSaver.ShowClock", true);
            Toggle(root, "ScreenSaver.ShowDate", true);
            Toggle(root, "ScreenSaver.ShowTitle", true);
            ApplicationUi.SelectComboIndex(ApplicationUi.Find(root, "ScreenSaver.Overlay.Position"), 0, 5);
            ApplicationUi.SelectComboIndex(ApplicationUi.Find(root, "ScreenSaver.Overlay.TitlePosition"), 1, 5);
            ApplicationUi.SelectComboIndex(ApplicationUi.Find(root, "ScreenSaver.Overlay.TimeStyle"), 1, 3);
            ApplicationUi.SelectComboIndex(ApplicationUi.Find(root, "ScreenSaver.Overlay.DateStyle"), 2, 3);
            sizeLabel = ApplicationUi.SelectComboIndex(ApplicationUi.Find(root, "ScreenSaver.Overlay.Size"), 2, 3);
            ApplicationUi.SetText(ApplicationUi.Find(root, "ScreenSaver.Overlay.Opacity"), "85");
            Toggle(root, "ScreenSaver.Overlay.Drift", true);
            ApplicationUi.Find(root, "ScreenSaver.Preview").SetFocus();
        });
        await WaitSettingsAsync(session, settings => {
            var overlay = settings.ScreenSaverOverlay;
            return !settings.IsScreenSaverOn && !settings.IsRunningLock && overlay.ShowClock && overlay.ShowDate && overlay.ShowTitle
                && overlay.Position == 0 && overlay.TitlePosition == 1 && overlay.TimeStyle == 1 && overlay.DateStyle == 2
                && overlay.Size == 2
                && Math.Abs(overlay.Opacity - 0.85) < 0.001 && overlay.Drift;
        });
        await Task.Run(() => {
            ApplicationUi.BringIntoView(ApplicationUi.Find(root, "ScreenSaver.Overlay.Position"));
            WindowSnapshot.Save(fixture.Ui.MainWindowHandle, Path.Combine(folder, "information-settings.png"));
        });
        var effects = new List<object>();
        context.Evidence["ScreenSaverEffects"] = effects;
        var effectChoices = Enum.GetValues<ScrEffect>();
        foreach (var effect in effectChoices) {
            await Task.Run(() => ApplicationUi.SelectComboIndex(ApplicationUi.Find(root, "ScreenSaver.Effect"), (int)effect, effectChoices.Length));
            await WaitSettingsAsync(session, settings => (int)settings.ScreenSaverEffect == (int)effect);
            await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(root, "ScreenSaver.Preview")));
            Process? saver = null;
            nint window = 0;
            await AppProcessSession.WaitAsync(() => {
                saver ??= session.FindChild(Constants.ModuleName.ScrSaver);
                if (saver == null) return Task.FromResult(false);
                Check(!saver.HasExited, "Preview exited before showing its content");
                window = FindPreviewWindow(saver.Id);
                return Task.FromResult(window != 0);
            }, "Preview screen saver window");
            using var owned = saver!;
            _ = owned.Handle;
            // 只检查本次进程的窗口；累计日志中的上一次成功回执不能证明这次已就绪
            try {
                await AppProcessSession.WaitAsync(() => Task.Run(() =>
                    ReadText(window).Any(value => value.Contains("Emerald Morning", StringComparison.Ordinal))),
                    "Current preview wallpaper title rendered");
            }
            catch {
                WindowSnapshot.Save(window, Path.Combine(folder, "failed-preview.png"));
                var details = await Task.Run(() => AutomationElement.FromHandle(window).FindAll(TreeScope.Subtree, Condition.TrueCondition)
                    .Cast<AutomationElement>().Select(item => new { item.Current.Name, item.Current.AutomationId,
                        Type = item.Current.ControlType.ProgrammaticName, item.Current.IsOffscreen,
                        Bounds = item.Current.BoundingRectangle.ToString() }).ToArray());
                File.WriteAllText(Path.Combine(folder, "failed-preview-tree.json"), JsonSerializer.Serialize(details));
                throw;
            }
            var texts = await Task.Run(() => ReadText(window));
            Check(texts.Any(text => System.Text.RegularExpressions.Regex.IsMatch(text, "(?:^|\\s)\\d{2}:\\d{2}(?:\\s|$)")), "Preview did not render the chosen 24-hour format");
            Check(texts.Any(text => text.Contains(DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.Ordinal)), "Preview did not render the chosen date format");
            string image = Path.Combine(folder, effect.ToString().ToLowerInvariant() + ".png");
            nint captureWindow = 0;
            // 内容就绪回执早于原生合成器提交首帧，等待实际画面，不能把黑帧当作截图
            await AppProcessSession.WaitAsync(async () => {
                captureWindow = await Task.Run(() => CaptureRenderedWindow(owned.Id, image));
                return captureWindow != 0;
            }, "Rendered screen saver composition frame");
            Check(File.Exists(image) && new FileInfo(image).Length > 1000, "Preview capture is missing");
            CheckRenderedWallpaper(image);
            await Task.Run(() => ApplicationUi.WakeScreenSaverAsync(captureWindow, owned));
            Check(owned.ExitCode == 0, "Preview did not exit normally after input");
            effects.Add(new { Effect = effect.ToString(), ProcessId = owned.Id, ExitedNormally = true, Screenshot = image });
            await WaitSettingsAsync(session, settings => !settings.IsScreenSaverOn && !settings.IsRunningLock);
        }
        await session.CloseUiAsync();
        var reopened = await session.OpenUiAsync();
        await Task.Run(() => {
            var view = AutomationElement.FromHandle(reopened.MainWindowHandle);
            ApplicationUi.Select(ApplicationUi.Find(view, "App.Navigation.Library"));
            ApplicationUi.Select(ApplicationUi.Find(view, "Library.Tab.ScreenSaver"));
            Check(((TogglePattern)ApplicationUi.Find(view, "ScreenSaver.ShowTitle").GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState == ToggleState.On,
                "Title choice did not survive reopening");
            ApplicationUi.BringIntoView(ApplicationUi.Find(view, "ScreenSaver.Overlay.TitlePosition"));
            Check(ApplicationUi.SelectedLabel(ApplicationUi.Find(view, "ScreenSaver.Overlay.TitlePosition")) == "Bottom right", "Title position did not survive reopening");
            Check(ApplicationUi.SelectedLabel(ApplicationUi.Find(view, "ScreenSaver.Overlay.TimeStyle")) == "24-hour (15:09)", "Time format did not survive reopening");
            ApplicationUi.BringIntoView(ApplicationUi.Find(view, "ScreenSaver.Overlay.Size"));
            Check(ApplicationUi.SelectedLabel(ApplicationUi.Find(view, "ScreenSaver.Overlay.Size")) == sizeLabel, "Changed text size did not survive reopening");
        });
        await session.StopAsync();
        session.RecordEvidence(context);
        Check(((string[])context.Evidence["RuntimeErrors"]!).Length == 0, "Screen saver preview logged a runtime error");
        context.Evidence["PreviewOptionsSaveReopenAndAllEffectsVerified"] = true;
        context.Evidence["ScreenshotsCaptured"] = true;
    }

    private static string[] ReadText(nint window) => AutomationElement.FromHandle(window)
        .FindAll(TreeScope.Subtree, Condition.TrueCondition)
        .Cast<AutomationElement>().Where(item => !item.Current.IsOffscreen).Select(item => item.Current.Name).ToArray();

    private static nint FindPreviewWindow(int processId) => AutomationElement.RootElement
        .FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, processId))
        .Cast<AutomationElement>().Where(item => item.Current.AutomationId == "ScreenSaver.Window" && !item.Current.IsOffscreen)
        .OrderBy(item => item.Current.BoundingRectangle.Left)
        .Select(item => (nint)item.Current.NativeWindowHandle).FirstOrDefault();

    private static void CheckRenderedWallpaper(string path) {
        using var image = new System.Drawing.Bitmap(path);
        var colors = new HashSet<int>();
        int visible = 0, detailed = 0, total = 0;
        for (int y = 0; y < image.Height; y += Math.Max(1, image.Height / 30)) {
            for (int x = 0; x < image.Width; x += Math.Max(1, image.Width / 40)) {
                var pixel = image.GetPixel(x, y);
                colors.Add(pixel.ToArgb());
                if (pixel.R + pixel.G + pixel.B > 60) visible++;
                if (pixel.R + pixel.G + pixel.B is > 60 and < 650) detailed++;
                total++;
            }
        }
        Check(colors.Count > 24 && visible > total * 0.3 && detailed > total * 0.3,
            "Preview did not capture a detailed wallpaper frame; black or blank frames are not accepted");
    }

    private static nint CaptureRenderedWindow(int processId, string path) {
        // WebView2Wpf 的合成窗口与逻辑窗口分离；多屏时选择本次进程实际显示内容的窗口
        foreach (nint candidate in DesktopPlayerWindow.FindVisibleTopLevels(processId)) {
            File.Delete(path);
            WindowSnapshot.Save(candidate, path);
            if (!File.Exists(path)) continue;
            try { CheckRenderedWallpaper(path); return candidate; }
            catch (InvalidOperationException) { }
        }
        return 0;
    }

    private static void Toggle(AutomationElement root, string id, bool enabled) {
        var control = ApplicationUi.Find(root, id);
        ApplicationUi.BringIntoView(control);
        var toggle = (TogglePattern)control.GetCurrentPattern(TogglePattern.Pattern);
        if (toggle.Current.ToggleState != (enabled ? ToggleState.On : ToggleState.Off)) toggle.Toggle();
    }

    private static Task WaitSettingsAsync(AppProcessSession session, Func<Grpc_SettingsData, bool> predicate) =>
        AppProcessSession.WaitAsync(async () => predicate(await session.Settings.GetSettingsAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(2))), "Screen saver settings saved through UI");

}
