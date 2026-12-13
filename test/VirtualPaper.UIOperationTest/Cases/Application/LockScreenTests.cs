using System.Windows.Automation;
using VirtualPaper.WpSettingsPanel.Utils;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.UIOperationTest.Infrastructure;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Cases;

internal static class LockScreenTests {
    public static async Task ReadOnlyPreviewAndReopenAsync(UiTestContext context) {
        await using var session = new AppProcessSession();
        await session.StartAsync();
        // 只在隔离配置中准备历史夹具，绝不调用系统设置图片接口
        var recentStore = new LockScreenRecentStore();
        for (int i = 0; i < 6; i++) {
            string image = Path.Combine(context.Root, $"lockscreen-recent-{i}.png");
            WallpaperLibraryTests.WriteImage(image, 256 + i * 8, 144);
            await recentStore.RememberAsync(image);
        }
        string[] expectedRecentNames = Enumerable.Range(1, 5).Reverse().Select(i => $"lockscreen-recent-{i}.png").ToArray();
        var previewStates = new List<bool>();
        for (int round = 0; round < 2; round++) {
            var ui = await session.OpenUiAsync();
            var root = await Task.Run(() => {
                var view = AutomationElement.FromHandle(ui.MainWindowHandle);
                ApplicationUi.Select(ApplicationUi.Find(view, "App.Navigation.Library"));
                ApplicationUi.Select(ApplicationUi.Find(view, "Library.Tab.LockScreen"));
                return view;
            });
            await AppProcessSession.WaitAsync(() => Task.Run(() => IsReady(root)), "Read-only lock screen preview finished");
            await AppProcessSession.WaitAsync(() => Task.Run(() => RecentButtons(root).Length == 5), "Recent image fixtures loaded");
            await Task.Run(() => {
                string[] recentNames = RecentButtons(root).Select(item => item.Current.Name).Order().ToArray();
                Check(recentNames.SequenceEqual(expectedRecentNames.Order()), "Recent images did not retain exactly the latest five entries after reopening");
                // 系统来源卡片可在滚动区域下方，只校验入口，不滚动或打开系统设置
                var settings = ApplicationUi.Find(root, "LockScreen.WindowsSettings");
                Check(settings.Current.Name == LanguageUtil.GetI18n("LockScreen_OpenSettings"), "Windows settings action is not localized");
                Check(ApplicationUi.Find(root, "LockScreen.RefreshHint").Current.Name == LanguageUtil.GetI18n("LockScreen_RefreshHint"), "Manual refresh guidance is not localized");
                Check(ApplicationUi.Find(root, "LockScreen.SupportedTypes").Current.Name == LanguageUtil.GetI18n("LockScreen_SupportedTypes"), "Supported picture types are not localized");
                Check(ApplicationUi.Find(root, "LockScreen.RecentTitle").Current.Name == LanguageUtil.GetI18n("LockScreen_Recent"), "Recent images section is not localized");
                Check(ApplicationUi.Find(root, "LockScreen.Choose").Current.IsEnabled, "Picture actions remained disabled after reading the preview");
                Check(!ApplicationUi.Find(root, "LockScreen.Apply", enabled: false).Current.IsEnabled, "Opening the page retained an unapplied selection");
                Check(!IsVisible(root, "LockScreen.Unsaved"), "A freshly opened page was marked unsaved");
                bool unavailable = root.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "LockScreen.PreviewUnavailable"))
                    .Cast<AutomationElement>().Any(item => !item.Current.IsOffscreen);
                if (!unavailable) ApplicationUi.Find(root, "LockScreen.Preview", visible: true);
                Check(!root.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "LockScreen.Notice"))
                    .Cast<AutomationElement>().Any(item => !item.Current.IsOffscreen), "Preview state duplicated an operation notice");
                previewStates.Add(unavailable);
                // 只读验收：不点击设置图片或系统设置入口，不改变用户的锁屏来源、模式或图片
                ApplicationUi.Invoke(ApplicationUi.Find(root, "LockScreen.Refresh"));
            });
            await AppProcessSession.WaitAsync(() => Task.Run(() => IsReady(root)), "Read-only lock screen refresh completed");
            // 两张不同内容的夹具中至少一张与系统背景不同，只预览，绝不点击应用
            foreach (string name in expectedRecentNames.Take(2)) {
                await Task.Run(() => ApplicationUi.Invoke(RecentButtons(root).Single(item => item.Current.Name == name)));
                await AppProcessSession.WaitAsync(() => Task.Run(() => IsReady(root)), "Selected lock screen picture preview completed");
                if (await Task.Run(() => IsVisible(root, "LockScreen.Unsaved"))) break;
            }
            await Task.Run(() => {
                Check(IsVisible(root, "LockScreen.Unsaved"), "Selecting a different picture did not display the unsaved badge");
                var apply = ApplicationUi.Find(root, "LockScreen.Apply");
                Check(apply.Current.Name == LanguageUtil.GetI18n("Text_ApplyToLockBG"), "Explicit apply action is not localized");
            });
            // 关闭带有未应用选择的页面应直接退出，下一轮打开不保留该选择
            await session.CloseUiAsync();
        }
        await session.StopAsync();
        session.RecordEvidence(context);
        Check(((string[])context.Evidence["RuntimeErrors"]!).Length == 0, "Lock screen page logged a runtime error");
        context.Evidence["PreviewUnavailableBySession"] = previewStates;
        context.Evidence["ReadOnlyPreviewRefreshAndReopenVerified"] = true;
        context.Evidence["RecentImageFixtureCount"] = expectedRecentNames.Length;
        context.Evidence["PreviewSelectionAndDiscardWithoutApplyingVerified"] = true;
        context.Evidence["SystemSettingsChanged"] = false;
        context.Evidence["WindowsSettingsOpened"] = false;
    }

    private static bool IsVisible(AutomationElement root, string id) => root.FindAll(TreeScope.Descendants,
        new PropertyCondition(AutomationElement.AutomationIdProperty, id))
        .Cast<AutomationElement>().Any(item => !item.Current.IsOffscreen);

    private static AutomationElement[] RecentButtons(AutomationElement root) => root.FindAll(TreeScope.Descendants,
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
        .Cast<AutomationElement>().Where(item => item.Current.Name.StartsWith("lockscreen-recent-", StringComparison.Ordinal)).ToArray();

    private static bool IsReady(AutomationElement root) => ApplicationUi.Find(root, "LockScreen.Refresh").Current.IsEnabled
        && !root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "LockScreen.Loading"))
            .Cast<AutomationElement>().Any(item => !item.Current.IsOffscreen);
}
