using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.UIComponent.Layout;
using VirtualPaper.UIComponent.Styles;
using VirtualPaper.IntelligentPanel.Views.SuperResolutionComp;
using VirtualPaper.UIOperationTest.Infrastructure;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Cases;

internal static class InterfaceAnimationTests {
    // 与 NavigationSettings 使用同一验收项；实际模板行为不能用无界面策略测试替代。
    public static async Task VerifyControlsAsync(UiTestContext context) {
        var page = await context.OpenAsync<LocalizationTestPage>(new());
        var flyout = new Flyout { Content = new TextBlock { Text = "Popup content" } };
        var expander = new ArcExpander { Header = "Animation test", Content = new TextBlock { Text = "Expanded content" }, ContextFlyout = flyout };
        try {
            UiAnimation.Policy.SetSystemEnabled(true);
            UiAnimation.Policy.SetRequested(true);
            page.TestSurface.Child = expander;
            await context.WaitAsync(() => expander.IsLoaded && VisualTreeHelper.GetChildrenCount(expander) > 0);
            await context.WaitForLayoutAsync();
            var root = (FrameworkElement)VisualTreeHelper.GetChild(expander, 0);
            var icon = Descendants<AnimatedIcon>(expander).First();
            Check(VisualStateManager.GetCustomVisualStateManager(root) == null,
                "Enabled animations unnecessarily installed a template state manager");
            Check(flyout.AreOpenCloseAnimationsEnabled, "Enabled animations changed the default flyout behavior");
            // 接口参数由组件自身执行，不依赖再次读取全局偏好来猜测当前状态。
            ((IUiAnimationController)expander).SetAnimationsEnabled(false);
            Check(VisualStateManager.GetCustomVisualStateManager(root) != null,
                "The component ignored the interface's disabled state");
            expander.IsExpanded = true;
            var content = Descendants<FrameworkElement>(expander).Single(item => item.Name == "ExpanderContent");
            Check(content.Visibility == Visibility.Visible && content.RenderTransform is CompositeTransform { TranslateY: 0 },
                "The explicit component state did not complete expansion");
            expander.IsExpanded = false;
            Check(content.Visibility == Visibility.Collapsed, "The explicit component state did not complete collapse");
            expander.SetAnimationsEnabled(true);
            UiAnimation.Policy.SetRequested(false);
            Check(VisualStateManager.GetCustomVisualStateManager(root) != null, "Expander did not attach the animation policy");
            Check(!flyout.AreOpenCloseAnimationsEnabled, "Disabling animations did not affect the context flyout");

            expander.IsExpanded = true;
            Check(content.Visibility == Visibility.Visible, "Animation-off expansion hid its content");
            Check(content.RenderTransform is CompositeTransform { TranslateY: 0 }, "Expansion did not reach its final position immediately");
            expander.IsExpanded = false;
            Check(content.Visibility == Visibility.Collapsed, "Animation-off collapse still waited for the closing animation");
            await context.WaitForLayoutAsync();
            var staticArrow = Descendants<FontIcon>(expander).Single(item => item.Name == "StaticExpandCollapseChevron");
            Check(icon.Source == null && staticArrow is { Glyph: "\uE70D", IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 },
                "Collapsed expander did not show its static direction");
            expander.IsExpanded = true;
            Check(ReferenceEquals(staticArrow, Descendants<FontIcon>(expander).Single(item => item.Name == "StaticExpandCollapseChevron"))
                && staticArrow.Glyph == "\uE70E",
                "Expanding allocated another static arrow instead of updating its direction");
            expander.IsExpanded = false;

            UiAnimation.Policy.SetRequested(true);
            Check(icon.Source != null && icon.Visibility == Visibility.Visible && staticArrow.Visibility == Visibility.Collapsed,
                "Re-enabling animation did not restore the animated chevron");
            Check(VisualStateManager.GetCustomVisualStateManager(root) == null && flyout.AreOpenCloseAnimationsEnabled,
                "Re-enabling animation retained template interception or changed the flyout default");
            expander.IsExpanded = true;
            UiAnimation.Policy.SetRequested(false);
            Check(content.Visibility == Visibility.Visible && content.RenderTransform is CompositeTransform { TranslateY: 0 },
                "Disabling during expansion did not finish the transition");
            Check(staticArrow.Glyph == "\uE70E" && Descendants<FontIcon>(expander).Contains(staticArrow),
                "Expanded arrow points in the wrong direction");

            page.TestSurface.Child = null;
            await context.WaitAsync(() => !expander.IsLoaded && VisualStateManager.GetCustomVisualStateManager(root) == null,
                "Unload completes animation cleanup");
            Check(VisualStateManager.GetCustomVisualStateManager(root) == null, "Unloading retained the animation registration");
            Check(icon.Source == null, "Unloading unnecessarily restarted the animated chevron");
            page.TestSurface.Child = expander;
            await context.WaitAsync(() => expander.IsLoaded);
            expander.IsExpanded = false;
            Check(content.Visibility == Visibility.Collapsed, "Reloading lost the animation policy");
            UiAnimation.Policy.SetRequested(true);
            page.TestSurface.Child = null;
            await context.WaitAsync(() => !expander.IsLoaded);
            page.TestSurface.Child = expander;
            await context.WaitAsync(() => expander.IsLoaded);
            Check(VisualStateManager.GetCustomVisualStateManager(root) == null,
                "Reloading with animation enabled unnecessarily restored template interception");
            // 两个控件共享菜单时，卸载其中一个仍须保留关闭状态，全部释放后恢复原值。
            page.TestSurface.Child = null;
            await context.WaitAsync(() => !expander.IsLoaded);
            var second = new ArcExpander { Header = "Shared menu", ContextFlyout = flyout };
            var stack = new StackPanel { Children = { expander, second } };
            UiAnimation.Policy.SetRequested(false);
            page.TestSurface.Child = stack;
            await context.WaitAsync(() => expander.IsLoaded && second.IsLoaded);
            await context.WaitForLayoutAsync();
            Check(Descendants<FontIcon>(second).Single(item => item.Name == "StaticExpandCollapseChevron")
                is { Glyph: "\uE70D", IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 },
                "An expander first loaded with animations disabled has no visible arrow");
            stack.Children.Remove(second);
            await context.WaitAsync(() => !second.IsLoaded);
            Check(!flyout.AreOpenCloseAnimationsEnabled, "Unloading one owner restored a shared flyout too early");
            UiAnimation.Policy.SetRequested(true);
            Check(flyout.AreOpenCloseAnimationsEnabled, "Re-enabling animation did not restore the shared flyout default");

            // 模拟 Loaded 时宽度尚未就绪，随后完成布局；动画应补启动，不能永久停在原位置
            var comparison = new ImageCompareSlider { Width = 0, Height = 80, AutoAnimate = true };
            page.TestSurface.Child = comparison;
            await context.WaitAsync(() => comparison.IsLoaded);
            await context.WaitForLayoutAsync();
            var image = Descendants<Image>(comparison).Single(item => item.Name == "AfterImage");
            var clip = (InsetClip)ElementCompositionPreview.GetElementVisual(image).Clip;
            Check(clip.TryGetAnimationController("RightInset") == null, "A zero-width comparison started an animation");
            comparison.Width = 240;
            await context.WaitAsync(() => clip.TryGetAnimationController("RightInset") != null,
                "Start comparison animation after its size becomes available");
            UiAnimation.Policy.SetRequested(false);
            Check(clip.TryGetAnimationController("RightInset") == null, "Disabling animation did not stop the comparison");
            UiAnimation.Policy.SetRequested(true);
            Check(clip.TryGetAnimationController("RightInset") != null, "Re-enabling animation did not restart the comparison");
            page.TestSurface.Child = null;
            await context.WaitAsync(() => !comparison.IsLoaded);
            Check(clip.TryGetAnimationController("RightInset") == null, "Unloading retained a comparison animation");
            page.TestSurface.Child = comparison;
            await context.WaitAsync(() => comparison.IsLoaded && clip.TryGetAnimationController("RightInset") != null,
                "Restart comparison animation after reloading");
            comparison.AutoAnimate = false;
            comparison.SplitRatio = 0.5;
            comparison.Width = 300;
            await context.WaitForLayoutAsync();
            Check(clip.TryGetAnimationController("RightInset") == null
                && Math.Abs(clip.RightInset - comparison.ActualWidth / 2) < 1,
                "Manual comparison started moving after resize");

            // 真实介绍页选择独立播放，全局动画关闭时也应自动演示；不修改全局偏好
            UiAnimation.Policy.SetRequested(false);
            var introduction = new SuperResolutionIntroduction();
            page.TestSurface.Child = introduction;
            await context.WaitAsync(() => introduction.IsLoaded);
            await context.WaitForLayoutAsync();
            var demo = Descendants<ImageCompareSlider>(introduction).Single();
            var demoImage = Descendants<Image>(demo).Single(item => item.Name == "AfterImage");
            var demoClip = (InsetClip)ElementCompositionPreview.GetElementVisual(demoImage).Clip;
            Check(demo.AutoAnimate && !demo.FollowAnimationSettings && !UiAnimation.IsEnabled,
                "Introduction autoplay changed the global animation preference");
            await context.WaitAsync(() => demoClip.TryGetAnimationController("RightInset") != null,
                "Play introduction independently of interface animations");
            page.TestSurface.Child = null;
            await context.WaitAsync(() => !demo.IsLoaded);
            Check(demoClip.TryGetAnimationController("RightInset") == null,
                "Unloading the independent introduction retained its animation");
            context.Evidence["ExpanderImmediateStateChevronToggleAndUnloadVerified"] = true;
            context.Evidence["AnimationEnabledFastPathStaticIconReuseAndFlyoutRestoreVerified"] = true;
            context.Evidence["ComparisonAutoAnimationSizeReloadPolicyAndManualModeVerified"] = true;
            context.Evidence["IntroductionAutoplayIndependentOfInterfaceAnimations"] = true;
        }
        finally {
            page.TestSurface.Child = null;
            UiAnimation.Policy.SetRequested(true);
            UiAnimation.Policy.SetSystemEnabled(new Windows.UI.ViewManagement.UISettings().AnimationsEnabled);
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T result) yield return result;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
}
