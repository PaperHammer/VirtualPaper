using System.Windows.Automation;
using Empty = Google.Protobuf.WellKnownTypes.Empty;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.TestSupport;
using VirtualPaper.UIOperationTest.Infrastructure;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Cases;

internal static class GeneralSettingsTests {
    public static async Task PrivacyInputAndReopenAsync(UiTestContext context) {
        await using var session = new AppProcessSession();
        await session.StartAsync(settings => {
            settings.Language = "zh-CN";
            settings.ApplicationTheme = AppTheme.Light;
            settings.SystemBackdrop = AppSystemBackdrop.Default;
            settings.InputForward = (InputForwardMode)99;
            settings.MouseInputMovAlways = false;
        });
        var ui = await session.OpenUiAsync();
        var root = await Task.Run(() => OpenGeneral(ui.MainWindowHandle));
        await VerifyPrivacyInputAsync(session, root);
        context.Evidence["PrivacyInputCancelSaveFallbackAndManagementVerified"] = true;
        var inputButton = await Task.Run(() => ApplicationUi.Find(root, "Settings.Privacy.Input.Manage"));
        int[] inputButtonId = inputButton.GetRuntimeId();
        // 外部设置变化后，真实切出再激活窗口，验证页面会重新读取状态
        var updated = await session.Settings.GetSettingsAsync(new Empty());
        updated.InputForward = (VirtualPaper.Grpc.Service.CommonModels.Grpc_InputForwardMode)(int)InputForwardMode.mouse;
        await session.Settings.SetSettingsAsync(updated);
        await context.ActivateHostAsync();
        await Task.Run(() => ApplicationUi.ActivateOwnedWindowAsync(ui.MainWindowHandle));
        string mouse = LocalizedTestStrings.Read(AppContext.BaseDirectory, "zh-CN", Constants.I18n.Settings_Privacy_Mouse);
        await AppProcessSession.WaitAsync(() => Task.Run(() =>
            ApplicationUi.Find(root, "Settings.Privacy.Input.Status").Current.Name == mouse), "Refresh privacy status on window activation");
        await Task.Run(() => Check(inputButton.Current.IsEnabled
            && inputButtonId.SequenceEqual(ApplicationUi.Find(root, "Settings.Privacy.Input.Manage").GetRuntimeId()),
            "Automatic privacy refresh replaced the existing input button"));
        updated.InputForward = (VirtualPaper.Grpc.Service.CommonModels.Grpc_InputForwardMode)(int)InputForwardMode.off;
        await session.Settings.SetSettingsAsync(updated);
        await Task.Run(() => {
            var transform = (TransformPattern)root.GetCurrentPattern(TransformPattern.Pattern);
            Check(transform.Current.CanResize, "Privacy window cannot be resized");
            transform.Resize(1024, 760);
            var size = root.Current.BoundingRectangle;
            context.Evidence["PrivacySmallWindowActual"] = new { size.Width, size.Height };
        });
        context.Evidence["PrivacyActivationRefreshVerified"] = true;
        context.Evidence["PrivacySmallWindow"] = "1024 x 760 requested";
        var captures = new List<string>();
        for (int theme = 0; theme < 2; theme++) {
            if (theme == 1) {
                await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(root, "App.Theme")));
                await AppProcessSession.WaitAsync(async () =>
                    (int)(await session.Settings.GetSettingsAsync(new Empty())).ApplicationTheme == (int)AppTheme.Dark, "Switch privacy page to dark theme");
            }
            for (int languageIndex = 0; languageIndex < SupportedLanguages.Languages.Count; languageIndex++) {
                var language = SupportedLanguages.Languages[languageIndex];
                string locale = language.Codes[0];
                await Task.Run(() => {
                    ApplicationUi.Select(ApplicationUi.Find(root, "Settings.Tab.General"));
                    ApplicationUi.SelectComboIndex(ApplicationUi.Find(root, "Settings.General.Language"), languageIndex, SupportedLanguages.Languages.Count);
                });
                await AppProcessSession.WaitForJsonAsync(session.SettingsPath, json => json["Language"]?.GetValue<string>() == locale);
                string off = LocalizedTestStrings.Read(AppContext.BaseDirectory, locale, Constants.I18n.Text_Off);
                await Task.Run(() => ApplicationUi.Select(ApplicationUi.Find(root, "Settings.Tab.Privacy")));
                // 页面切入后还会异步读取 Core，不能把刚创建的缓存状态当作刷新已完成
                await AppProcessSession.WaitAsync(() => Task.Run(() =>
                    ApplicationUi.Find(root, "Settings.Privacy.Input.Status").Current.Name == off
                    && ApplicationUi.Find(root, "Settings.Privacy.Audio.Status").Current.Name == off),
                    "Privacy displays the latest off states in " + locale);
                await Task.Run(() => {
                    if (locale is "zh-CN" or "ru-RU") {
                        ApplicationUi.BringIntoView(ApplicationUi.Find(root, "Settings.Privacy.Audio.Status"));
                        string capture = Path.Combine(Constants.CommonPaths.LogDir, "UIOperation", $"privacy-{locale}-{theme}.png");
                        WindowSnapshot.Save(ui.MainWindowHandle, capture);
                        captures.Add(capture);
                    }
                });
            }
        }
        await session.CloseUiAsync();
        ui = await session.OpenUiAsync();
        await Task.Run(() => {
            root = OpenGeneral(ui.MainWindowHandle);
            ApplicationUi.Select(ApplicationUi.Find(root, "Settings.Tab.Privacy"));
            ApplicationUi.BringIntoView(ApplicationUi.Find(root, "Settings.Privacy.Audio.Manage"));
        });
        Check(!(await session.Settings.GetSettingsAsync(new Empty())).SystemAudioCaptureEnabled, "Reopening Privacy enabled capture");
        await session.StopAsync();
        session.RecordEvidence(context);
        Check(((string[])context.Evidence["RuntimeErrors"]!).Length == 0, "Privacy test logged runtime errors");
        context.Evidence["PrivacyLanguagesAndBothThemesVerified"] = SupportedLanguages.Languages.Select(item => item.Codes[0]).ToArray();
        context.Evidence["PrivacyScreenshots"] = captures;
    }

    public static Task SaveLanguageThemeAndReopenAsync(UiTestContext context) => SaveLanguageThemeAndReopenAsync(context, verifyPointer: false);

    public static async Task SaveLanguageThemeAndReopenAsync(UiTestContext context, bool verifyPointer) {
        await using var session = new AppProcessSession();
        await session.StartAsync(settings => {
            settings.ApplicationTheme = AppTheme.Light;
            settings.SystemBackdrop = AppSystemBackdrop.Default;
            settings.InputForward = (InputForwardMode)99;
            settings.MouseInputMovAlways = false;
        });
        context.Evidence["CoreProcessId"] = session.CoreId;
        var ui = await session.OpenUiAsync();
        await VerifyMainNavigationAsync(ui.MainWindowHandle, context, verifyPointer);
        var root = await Task.Run(() => {
            var window = AutomationElement.FromHandle(ui.MainWindowHandle);
            ApplicationUi.Select(ApplicationUi.Find(window, "App.Navigation.Settings"));
            ApplicationUi.Invoke(ApplicationUi.Find(window, "App.Theme"));
            return window;
        });
        await AppProcessSession.WaitAsync(async () => (int)(await session.Settings.GetSettingsAsync(new Empty(),
            deadline: DateTime.UtcNow.AddSeconds(1))).ApplicationTheme == (int)AppTheme.Dark, "Theme saved through Core");
        await Task.Run(() => ApplicationUi.SelectComboIndex(ApplicationUi.Find(root, "Settings.General.Backdrop"),
            (int)AppSystemBackdrop.Acrylic, 3, closesWindow: true));
        await AppProcessSession.WaitAsync(async () => (int)(await session.Settings.GetSettingsAsync(new Empty(),
            deadline: DateTime.UtcNow.AddSeconds(1))).SystemBackdrop == (int)AppSystemBackdrop.Acrylic, "Backdrop saved through Core");
        ui = await session.WaitForUiRestartAsync();
        root = await Task.Run(() => OpenGeneral(ui.MainWindowHandle));
        await Task.Run(() => {
            ApplicationUi.Expand(ApplicationUi.Find(root, "Settings.General.WallpaperTransition"));
            ApplicationUi.SelectComboIndex(ApplicationUi.Find(root, "Settings.Transition.Effect"), 2, 4);
            ApplicationUi.SetText(ApplicationUi.Find(root, "Settings.Transition.Duration"), "2");
            ApplicationUi.SelectComboIndex(ApplicationUi.Find(root, "Settings.Transition.Easing"), 1, 4);
        });
        await AppProcessSession.WaitForJsonAsync(session.SettingsPath, json =>
            json["WallpaperTransition"]?["effect"]?.GetValue<string>() == "Slide"
            && json["WallpaperTransition"]?["durationMs"]?.GetValue<int>() == 2000
            && json["WallpaperTransition"]?["easing"]?.GetValue<string>() == "Linear");
        var transition = (await session.Settings.GetSettingsAsync(new Empty())).WallpaperTransition;
        Check(transition is { Effect: 2, DurationMs: 2000, Easing: 1 }, "Transition controls did not persist through Core");
        context.Evidence["WallpaperTransition"] = new { transition.Effect, transition.DurationMs, transition.Easing };
        await Task.Run(() => {
            var autoStart = Toggle(root);
            Check(autoStart.Current.ToggleState == ToggleState.Off, "Auto start did not begin disabled");
            autoStart.Toggle();
        });
        await AppProcessSession.WaitAsync(async () => (await session.Settings.GetSettingsAsync(new Empty(),
            deadline: DateTime.UtcNow.AddSeconds(1))).IsAutoStart, "Auto start preference saved through Core");
        int languageUiId = ui.Id;
        await Task.Run(() => ApplicationUi.SelectComboIndex(ApplicationUi.Find(root, "Settings.General.Language"), 0, SupportedLanguages.Languages.Count));
        await AppProcessSession.WaitAsync(async () => (await session.Settings.GetSettingsAsync(new Empty(),
            deadline: DateTime.UtcNow.AddSeconds(1))).Language == "zh-CN", "Chinese language saved through Core");
        // The language control is re-enabled after SaveAsync completes. Wait for
        // it before reading JSON, so the observer cannot block an exclusive write.
        await AppProcessSession.WaitAsync(() => Task.Run(() =>
            ApplicationUi.Find(root, "Settings.Tab.General").Current.Name == "通用"
            && ApplicationUi.Find(root, "Settings.General.Language").Current.IsEnabled
            && ApplicationUi.SelectedLabel(ApplicationUi.Find(root, "Settings.General.Backdrop")) == "亚克力"),
            "Chinese labels updated in the existing UI");
        await AppProcessSession.WaitForJsonAsync(session.SettingsPath, json =>
            json["ApplicationTheme"]?.GetValue<string>() == nameof(AppTheme.Dark)
            && json["SystemBackdrop"]?.GetValue<string>() == nameof(AppSystemBackdrop.Acrylic)
            && json["IsAutoStart"]?.GetValue<bool>() == true && json["Language"]?.GetValue<string>() == "zh-CN");
        Check(!ui.HasExited && ui.Id == languageUiId, "Changing language restarted the UI process");
        await VerifyPrivacyInputAsync(session, root);
        await Task.Run(() => {
            ApplicationUi.Select(ApplicationUi.Find(root, "Settings.Tab.System"));
            ApplicationUi.Find(root, "Settings.System.ExportLogs", visible: true);
            ApplicationUi.Select(ApplicationUi.Find(root, "Settings.Tab.Others"));
            var logo = ApplicationUi.Find(root, "Settings.Others.AboutLogo", visible: true);
            Check(logo.Current.Name == "Virtual Paper", "About logo lost its accessible name");
            ApplicationUi.Select(ApplicationUi.Find(root, "Settings.Tab.General"));
            Check(Toggle(root).Current.ToggleState == ToggleState.On, "Returning to General lost the auto start setting");
            Check(ApplicationUi.SelectedLabel(ApplicationUi.Find(root, "Settings.General.Language")) == SupportedLanguages.Languages[0].Language,
                "Returning to General lost the language selection");
        });
        await session.CloseUiAsync();
        ui = await session.OpenUiAsync();
        await Task.Run(() => {
            root = AutomationElement.FromHandle(ui.MainWindowHandle);
            ApplicationUi.Select(ApplicationUi.Find(root, "App.Navigation.Settings"));
            Check(ApplicationUi.Find(root, "Settings.Tab.General").Current.Name == "通用", "Reopened UI did not load Chinese resources");
            Check(ApplicationUi.SelectedLabel(ApplicationUi.Find(root, "Settings.General.Backdrop")) == "亚克力",
                "Reopened backdrop did not display the saved value in Chinese");
            Check(ApplicationUi.SelectedLabel(ApplicationUi.Find(root, "Settings.General.Language")) == SupportedLanguages.Languages[0].Language,
                "Reopened UI did not retain the Chinese language selection");
            Check(Toggle(root).Current.ToggleState == ToggleState.On, "Reopened UI did not retain auto start preference");
            ApplicationUi.Expand(ApplicationUi.Find(root, "Settings.General.WallpaperTransition"));
            Check(ApplicationUi.SelectedLabel(ApplicationUi.Find(root, "Settings.Transition.Effect")) == "滑动",
                "Reopened transition did not retain its effect in Chinese");
            Check(ApplicationUi.SelectedLabel(ApplicationUi.Find(root, "Settings.Transition.Easing")) == "匀速",
                "Reopened transition did not retain its motion in Chinese");
            Toggle(root).Toggle();
        });
        // Finish the preceding save before changing language again.
        await AppProcessSession.WaitForJsonAsync(session.SettingsPath, json =>
            json["IsAutoStart"]?.GetValue<bool>() == false && json["Language"]?.GetValue<string>() == "zh-CN");
        languageUiId = ui.Id;
        await Task.Run(() => ApplicationUi.SelectComboIndex(ApplicationUi.Find(root, "Settings.General.Language"), 1, SupportedLanguages.Languages.Count));
        await AppProcessSession.WaitAsync(() => Task.Run(() =>
            ApplicationUi.Find(root, "Settings.Tab.General").Current.Name == "General"
            && ApplicationUi.Find(root, "Settings.General.Language").Current.IsEnabled
            && ApplicationUi.SelectedLabel(ApplicationUi.Find(root, "Settings.General.Backdrop")) == "Acrylic"),
            "English labels updated in the existing UI");
        await AppProcessSession.WaitForJsonAsync(session.SettingsPath, json =>
            json["Language"]?.GetValue<string>() == "en-US" && json["IsAutoStart"]?.GetValue<bool>() == false);
        Check(!ui.HasExited && ui.Id == languageUiId, "Changing back to English restarted the UI process");
        // Traverse the complete advertised catalog in one real application session.
        // Read expected strings independently of the host's current localizer.
        var legalSamples = new List<string>();
        context.Evidence["LegalDocumentSamples"] = legalSamples;
        foreach (var language in SupportedLanguages.Languages) {
            string locale = language.Codes[0];
            await ApplicationUi.SelectLanguageAsync(root, locale);
            await AppProcessSession.WaitForJsonAsync(session.SettingsPath, json => json["Language"]?.GetValue<string>() == locale);
            Check((await session.Settings.GetSettingsAsync(new Empty())).Language == locale, "Core did not retain " + locale);
            Check(!ui.HasExited && ui.Id == languageUiId, "Catalog language switch restarted the UI");
            await Task.Run(() => Check(ApplicationUi.SelectedLabel(ApplicationUi.Find(root, "Settings.General.Language")) == language.Language,
                "Language selector lost its selected value"));
            foreach (var (item, key) in new[] {
                ("Library", "SidebarRepository"), ("Projects", "SidebarProject"), ("Intelligent", "SidebarIntelligentFullName")
            }) {
                string expected = LocalizedTestStrings.Read(AppContext.BaseDirectory, locale, key);
                await Task.Run(async () => {
                    var navigation = ApplicationUi.Find(root, "App.Navigation." + item);
                    Check(navigation.Current.Name == expected, "Localized navigation accessible name: " + item);
                    if (verifyPointer) await ApplicationUi.VerifyToolTipAsync(ui.MainWindowHandle, navigation, expected);
                });
            }
            await VerifyLegalDocumentsAsync(context, root, ui.MainWindowHandle, locale, legalSamples);
        }
        string finalLanguage = SupportedLanguages.Languages[^1].Codes[0];
        await session.CloseUiAsync();
        ui = await session.OpenUiAsync();
        await Task.Run(() => Check(ApplicationUi.Find(OpenGeneral(ui.MainWindowHandle), "Settings.Tab.General").Current.Name ==
            LocalizedTestStrings.Read(AppContext.BaseDirectory, finalLanguage, "AppSettings_SelBarItem1_General"),
            "Reopened UI did not load the saved additional language"));
        await session.StopAsync();
        session.RecordEvidence(context);
        context.Evidence["Theme"] = nameof(AppTheme.Dark);
        context.Evidence["Backdrop"] = nameof(AppSystemBackdrop.Acrylic);
        context.Evidence["ChineseLanguageAndReopenedResourcesVerified"] = true;
        context.Evidence["CoreAutomaticallyRestartedUiForBackdrop"] = true;
        context.Evidence["LanguageUpdatedWithoutUiRestart"] = true;
        context.Evidence["CatalogLanguagesVerified"] = SupportedLanguages.Languages.Select(language => language.Codes[0]).ToArray();
        context.Evidence["FullNavigationAccessibleNamesVerified"] = true;
        context.Evidence["FullNavigationTooltipsVerified"] = verifyPointer;
        context.Evidence["LegalDocumentsAfterEveryLanguageSwitchVerified"] = true;
        context.Evidence["AdditionalLanguageReopened"] = finalLanguage;
        context.Evidence["AutoStartOsRegistrationTested"] = false;
        context.Evidence["BackdropPixelsAndAboutImageDecodeVerified"] = false;
    }

    private static async Task VerifyPrivacyInputAsync(AppProcessSession session, AutomationElement root) {
        var before = await session.Settings.GetSettingsAsync(new Empty());
        string off = LocalizedTestStrings.Read(AppContext.BaseDirectory, "zh-CN", Constants.I18n.Text_Off);
        await Task.Run(() => {
            ApplicationUi.Select(ApplicationUi.Find(root, "Settings.Tab.Privacy"));
            var location = ApplicationUi.Find(root, "Settings.Privacy.Location.Status");
            Check(!string.IsNullOrWhiteSpace(location.Current.Name) && !location.Current.Name.StartsWith("Settings_Privacy_"),
                "Privacy location status was not localized");
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Settings.Privacy.Input.Manage"));
            var dialog = ApplicationUi.Find(root, "Settings.Privacy.Input.Dialog", visible: true);
            var mode = ApplicationUi.Find(dialog, "Settings.Privacy.Input.Mode");
            Check(ApplicationUi.SelectedLabel(mode) == off, "Unknown input mode did not get a safe editor default");
            ApplicationUi.SelectComboIndex(mode, 2, 3);
            ((TogglePattern)ApplicationUi.Find(dialog, "Settings.Privacy.Input.OutsideDesktop")
                .GetCurrentPattern(TogglePattern.Pattern)).Toggle();
            ApplicationUi.Invoke(ApplicationUi.Find(dialog, "CloseButton", visible: true));
            ApplicationUi.WaitUntilGone(root, "Settings.Privacy.Input.Dialog");
        });
        Check(before.Equals(await session.Settings.GetSettingsAsync(new Empty())), "Cancelling privacy input changed Core settings");
        await Task.Run(() => {
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Settings.Privacy.Input.Manage"));
            var dialog = ApplicationUi.Find(root, "Settings.Privacy.Input.Dialog", visible: true);
            Check(ApplicationUi.SelectedLabel(ApplicationUi.Find(dialog, "Settings.Privacy.Input.Mode")) == off,
                "Cancelled input choice leaked into the next editor");
            Check(!ApplicationUi.Find(dialog, "Settings.Privacy.Input.OutsideDesktop", enabled: false).Current.IsEnabled,
                "Pointer forwarding outside the desktop remained enabled for Off");
            ApplicationUi.Invoke(ApplicationUi.Find(dialog, "PrimaryButton", visible: true));
        });
        await AppProcessSession.WaitAsync(async () => {
            var settings = await session.Settings.GetSettingsAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(1));
            return (int)settings.InputForward == (int)InputForwardMode.off && !settings.MouseInputMovAlways;
        }, "Privacy input choice saved through Core");
        var saved = await session.Settings.GetSettingsAsync(new Empty());
        await Task.Run(() => {
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Settings.Privacy.Foreground.Manage"));
            Check(ApplicationUi.Find(root, "Settings.Tab.Performance").GetCurrentPattern(SelectionItemPattern.Pattern)
                is SelectionItemPattern { Current.IsSelected: true }, "Privacy management did not synchronize the settings tab");
            ApplicationUi.Select(ApplicationUi.Find(root, "Settings.Tab.Privacy"));
            Check(ApplicationUi.Find(root, "Settings.Privacy.Input.Status").Current.Name == off,
                "Privacy input status did not survive leaving and reopening the page");
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Settings.Privacy.Audio.Manage"));
            var consent = ApplicationUi.Find(root, "Settings.Privacy.Audio.Consent", visible: true);
            ApplicationUi.Invoke(ApplicationUi.Find(consent, "CloseButton", visible: true));
            ApplicationUi.WaitUntilGone(root, "Settings.Privacy.Audio.Consent");
        });
        Check(saved.Equals(await session.Settings.GetSettingsAsync(new Empty())),
            "Reopening Privacy or following a management link changed settings without an explicit choice");
        Check(!(await session.Settings.GetSettingsAsync(new Empty())).SystemAudioCaptureEnabled,
            "Dismissing the audio consent prompt enabled capture");
    }

    private static async Task VerifyLegalDocumentsAsync(UiTestContext context, AutomationElement root, nint ownerWindow, string locale, List<string> samples) {
        await Task.Run(() => ApplicationUi.Select(ApplicationUi.Find(root, "Settings.Tab.Others")));
        string core = Environment.GetEnvironmentVariable("VIRTUALPAPER_TEST_CORE_EXE")!;
        string source = await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(core)!, "Plugins", "UI", "Legal", locale, "README.md"));
        foreach (var (id, section, key) in new[] {
            ("PrivacyPolicy", "privacy-policy", "Settings_Others_Legal_Privacy"),
            ("AiRights", "ai-processing-and-rights", "Settings_Others_Legal_Ai"),
            ("Copyright", "copyright-and-licenses", "Settings_Others_Legal_Copyright")
        }) {
            context.Evidence["LegalDocumentCurrentSample"] = locale + "/" + section;
            string marker = "<a id=\"" + section + "\"></a>";
            string expectedParagraph = source[(source.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..]
                .Split('\n').Select(line => line.Trim()).First(line => line.Length > 0 && !line.StartsWith('#'));
            await Task.Run(async () => {
                ApplicationUi.Invoke(ApplicationUi.Find(root, "Settings.Others." + id));
                var dialog = ApplicationUi.Find(root, "Settings.Legal.Dialog", visible: true);
                // 对测试拥有的主窗口发送标准返回命令，弹窗不能被底层导航绕过
                _ = Native.SendMessageW(ownerWindow, (int)Native.WM.APPCOMMAND, ownerWindow, (nint)(1 << 16));
                await Task.Delay(100);
                Check(((SelectionItemPattern)ApplicationUi.Find(root, "App.Navigation.Settings", enabled: false).GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected,
                    "Native Back navigated behind a modal dialog");
                Check(!dialog.Current.IsOffscreen, "Native Back closed the modal dialog unexpectedly");
                string title = LocalizedTestStrings.Read(AppContext.BaseDirectory, locale, key);
                var elements = dialog.FindAll(TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>().ToArray();
                Check(elements.Any(element => element.Current.Name == title), "Legal document title did not follow " + locale);
                string[] paragraphs = elements.Where(element => element.Current.AutomationId.StartsWith("Settings.Legal.Paragraph.", StringComparison.Ordinal))
                    .Select(element => element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)
                        ? ((TextPattern)pattern).DocumentRange.GetText(-1) : element.Current.Name).ToArray();
                context.Evidence["LegalDocumentBodySample"] = paragraphs.ElementAtOrDefault(2);
                Check(paragraphs.Any(text => NormalizeWhitespace(text).Contains(NormalizeWhitespace(expectedParagraph), StringComparison.Ordinal)),
                    "Legal document body did not follow " + locale + "/" + section);
                ApplicationUi.Invoke(ApplicationUi.Find(dialog, "CloseButton", visible: true));
                ApplicationUi.WaitUntilGone(root, "Settings.Legal.Dialog");
            });
            samples.Add(locale + "/" + section);
        }
        await Task.Run(() => ApplicationUi.Select(ApplicationUi.Find(root, "Settings.Tab.General")));
    }

    private static async Task VerifyMainNavigationAsync(nint window, UiTestContext context, bool verifyPointer) {
        var root = await Task.Run(() => AutomationElement.FromHandle(window));
        const string library = "App.Navigation.Library";
        const string settings = "App.Navigation.Settings";
        await Task.Run(() => {
            Check(!ApplicationUi.Find(root, "App.Navigation.Back", enabled: false).Current.IsEnabled, "Initial navigation unexpectedly has back history");
            ApplicationUi.Select(ApplicationUi.Find(root, settings));
            ApplicationUi.Invoke(ApplicationUi.Find(root, "App.Navigation.Back", visible: true));
        });
        await WaitForSelectionAsync(root, library);
        await Task.Run(() => {
            Check(!ApplicationUi.Find(root, "App.Navigation.Back", enabled: false).Current.IsEnabled, "Back recorded another forward visit");
            ApplicationUi.Select(ApplicationUi.Find(root, settings));
            ApplicationUi.BackShortcut(window);
        });
        await WaitForSelectionAsync(root, library);
        await Task.Run(() => {
            ApplicationUi.Select(ApplicationUi.Find(root, "App.Navigation.Projects"));
            ApplicationUi.Select(ApplicationUi.Find(root, settings));
            if (verifyPointer) ApplicationUi.BackPointer(window, ApplicationUi.Find(root, settings),
                () => WaitForSelectionAsync(root, "App.Navigation.Projects").GetAwaiter().GetResult());
            else {
                ApplicationUi.BackShortcut(window);
                WaitForSelectionAsync(root, "App.Navigation.Projects").GetAwaiter().GetResult();
            }
            Check(ApplicationUi.Find(root, "App.Navigation.Back", enabled: false).Current.IsEnabled,
                "One Back input consumed more than one history entry");
            ApplicationUi.Invoke(ApplicationUi.Find(root, "App.Navigation.Back", visible: true));
        });
        await WaitForSelectionAsync(root, library);
        await Task.Run(() => {
            Check(!ApplicationUi.Find(root, "App.Navigation.Back", enabled: false).Current.IsEnabled, "One Back input navigated more than once or left stale history");
        });
        // 页内历史优先；返回不重新添加标签历史，也不消耗主导航历史
        await Task.Run(() => {
            ApplicationUi.Select(ApplicationUi.Find(root, "App.Navigation.Projects"));
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Projects.New"));
            ApplicationUi.Find(root, "Projects.Templates");
            ApplicationUi.Invoke(ApplicationUi.Find(root, "App.Navigation.Back", visible: true));
            ApplicationUi.Find(root, "Projects.New");
        });
        await WaitForSelectionAsync(root, "App.Navigation.Projects");
        await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(root, "App.Navigation.Back", visible: true)));
        await WaitForSelectionAsync(root, library);
        await Task.Run(() => {
            ApplicationUi.Select(ApplicationUi.Find(root, "Library.Tab.ScreenSaver"));
            ApplicationUi.Invoke(ApplicationUi.Find(root, "App.Navigation.Back", visible: true));
            ApplicationUi.Find(root, "Library.Search");
            Check(!ApplicationUi.Find(root, "App.Navigation.Back", enabled: false).Current.IsEnabled,
                "Library tab Back created another history entry");
            ApplicationUi.Select(ApplicationUi.Find(root, settings));
            ApplicationUi.Select(ApplicationUi.Find(root, "Settings.Tab.Performance"));
            ApplicationUi.Select(ApplicationUi.Find(root, "Settings.Tab.Privacy"));
            ApplicationUi.Invoke(ApplicationUi.Find(root, "App.Navigation.Back", visible: true));
        });
        await WaitForSelectionAsync(root, "Settings.Tab.Performance");
        await WaitForSelectionAsync(root, settings);
        await Task.Run(() => ApplicationUi.BackShortcut(window));
        await WaitForSelectionAsync(root, "Settings.Tab.General");
        await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(root, "App.Navigation.Back", visible: true)));
        await WaitForSelectionAsync(root, library);
        await Task.Run(() => {
            ApplicationUi.Select(ApplicationUi.Find(root, "App.Navigation.Intelligent"));
            ApplicationUi.Select(ApplicationUi.Find(root, "Intelligent.Tab.SuperResolution"));
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Intelligent.AddTask"));
            ApplicationUi.Find(root, "Intelligent.SuperResolution.Source");
            ApplicationUi.Invoke(ApplicationUi.Find(root, "App.Navigation.Back", visible: true));
        });
        await AppProcessSession.WaitAsync(() => Task.Run(() => root.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "Intelligent.SuperResolution.Source")) == null),
            "Close the task overlay through Back");
        await Task.Run(() => {
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Intelligent.AddTask"));
            ApplicationUi.Find(root, "Intelligent.SuperResolution.Source");
            ApplicationUi.Invoke(ApplicationUi.Find(root, "App.Navigation.Back", visible: true));
        });
        await AppProcessSession.WaitAsync(() => Task.Run(() => root.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "Intelligent.SuperResolution.Source")) == null),
            "Close the reopened task overlay through Back");
        await WaitForSelectionAsync(root, "Intelligent.Tab.SuperResolution");
        await WaitForSelectionAsync(root, "App.Navigation.Intelligent");
        await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(root, "App.Navigation.Back", visible: true)));
        await WaitForSelectionAsync(root, "Intelligent.Tab.StyleTransfer");
        await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(root, "App.Navigation.Back", visible: true)));
        await WaitForSelectionAsync(root, library);
        context.Evidence["ProjectStepsLibrarySettingsIntelligentTabsAndTaskOverlayBackVerified"] = true;
        context.Evidence["MainNavigationButtonAndAltLeftVerified"] = true;
        context.Evidence["MainNavigationMouseBackVerified"] = verifyPointer;
    }

    private static Task WaitForSelectionAsync(AutomationElement root, string id) => AppProcessSession.WaitAsync(() => Task.Run(() =>
        ((SelectionItemPattern)ApplicationUi.Find(root, id).GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected), "Main navigation returned to " + id);

    private static string NormalizeWhitespace(string value) =>
        System.Text.RegularExpressions.Regex.Replace(
            System.Text.RegularExpressions.Regex.Replace(value.Replace("`", string.Empty), @"\[([^\]]+)\]\([^)]+\)", "$1"), @"\s+", " ").Trim();

    private static TogglePattern Toggle(AutomationElement root) {
        var control = ApplicationUi.Find(root, "Settings.General.AutoStart");
        ApplicationUi.BringIntoView(control);
        return (TogglePattern)control.GetCurrentPattern(TogglePattern.Pattern);
    }

    private static AutomationElement OpenGeneral(nint window) {
        var root = AutomationElement.FromHandle(window);
        ApplicationUi.Select(ApplicationUi.Find(root, "App.Navigation.Settings"));
        ApplicationUi.Find(root, "Settings.General.Language");
        return root;
    }
}
