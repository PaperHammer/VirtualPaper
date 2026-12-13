using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.ScreenSaver.Runtime;
using VirtualPaper.ScreenSaver.Views;

namespace VirtualPaper.ScreenSaver.Test;

[TestClass]
public class ScreenSaverOverlayViewTests {
    [STATestMethod]
    [DataRow(ScreenSaverOverlayPosition.BottomLeft, HorizontalAlignment.Left, VerticalAlignment.Bottom)]
    [DataRow(ScreenSaverOverlayPosition.BottomRight, HorizontalAlignment.Right, VerticalAlignment.Bottom)]
    [DataRow(ScreenSaverOverlayPosition.TopLeft, HorizontalAlignment.Left, VerticalAlignment.Top)]
    [DataRow(ScreenSaverOverlayPosition.TopRight, HorizontalAlignment.Right, VerticalAlignment.Top)]
    [DataRow(ScreenSaverOverlayPosition.Center, HorizontalAlignment.Center, VerticalAlignment.Center)]
    public void Position_AppliesToAllInformationWithoutCreatingANativeWindow(ScreenSaverOverlayPosition position, HorizontalAlignment horizontal, VerticalAlignment vertical) {
        var view = Create(new() { ShowClock = true, ShowDate = true, ShowTitle = true, Position = position, TitlePosition = position, Opacity = 0.5 });
        Assert.AreEqual(horizontal, view.OverlayPanel.HorizontalAlignment);
        Assert.AreEqual(vertical, view.OverlayPanel.VerticalAlignment);
        Assert.AreEqual(0.5, view.OverlayPanel.Opacity);
        Assert.AreEqual("Title", view.TitleText.Text);
        Assert.AreEqual(Visibility.Visible, view.TitleText.Visibility);
        Assert.AreEqual(view.ClockText.TextAlignment, view.TitleText.TextAlignment);
        Assert.AreSame(view.OverlayPanel, view.TitleText.Parent);
        Assert.AreEqual(Visibility.Collapsed, view.TitlePanel.Visibility);
        Assert.Contains("Title", System.Windows.Automation.AutomationProperties.GetName(view));
    }

    [STATestMethod]
    public void SeparatePositions_KeepIndependentAlignmentAndVisibility() {
        var options = new ScreenSaverOverlayOptions { ShowClock = true, ShowDate = true, ShowTitle = true,
            Position = ScreenSaverOverlayPosition.TopLeft, TitlePosition = ScreenSaverOverlayPosition.BottomRight, Opacity = 0.6 };
        var view = Create(options);
        Assert.AreEqual(HorizontalAlignment.Left, view.OverlayPanel.HorizontalAlignment);
        Assert.AreEqual(VerticalAlignment.Top, view.OverlayPanel.VerticalAlignment);
        Assert.AreEqual(HorizontalAlignment.Right, view.TitlePanel.HorizontalAlignment);
        Assert.AreEqual(VerticalAlignment.Bottom, view.TitlePanel.VerticalAlignment);
        Assert.AreEqual(TextAlignment.Left, view.ClockText.TextAlignment);
        Assert.AreEqual(TextAlignment.Right, view.TitleText.TextAlignment);
        Assert.AreEqual(0.6, view.TitlePanel.Opacity);
        Assert.AreSame(view.TitlePanel, view.TitleText.Parent);
        view.Apply(Text(options with { ShowClock = false, ShowDate = false }), options with { ShowClock = false, ShowDate = false });
        Assert.AreEqual(Visibility.Collapsed, view.OverlayPanel.Visibility);
        Assert.AreEqual(Visibility.Visible, view.TitlePanel.Visibility);
        Assert.AreEqual("Title", System.Windows.Automation.AutomationProperties.GetName(view));
    }

    [STATestMethod]
    public void SwitchingBetweenSharedAndSeparatePosition_ReusesTitleAndStacksWithoutOverlap() {
        var options = new ScreenSaverOverlayOptions { ShowClock = true, ShowDate = true, ShowTitle = true };
        var view = Create(options);
        for (int i = 0; i < 4; i++) {
            var separate = options with { TitlePosition = ScreenSaverOverlayPosition.TopRight };
            view.Apply(Text(separate), separate);
            Assert.AreSame(view.TitlePanel, view.TitleText.Parent);
            Assert.HasCount(2, view.OverlayPanel.Children);
            Assert.HasCount(1, view.TitlePanel.Children);
            view.Apply(Text(options), options);
            Assert.AreSame(view.OverlayPanel, view.TitleText.Parent);
            Assert.HasCount(3, view.OverlayPanel.Children);
            Assert.IsEmpty(view.TitlePanel.Children);
        }
        view.Measure(new Size(800, 600));
        view.Arrange(new Rect(0, 0, 800, 600));
        view.UpdateLayout();
        double dateBottom = view.DateText.TransformToAncestor(view.OverlayPanel).Transform(new Point(0, view.DateText.ActualHeight)).Y;
        double titleTop = view.TitleText.TransformToAncestor(view.OverlayPanel).Transform(new Point()).Y;
        Assert.IsGreaterThanOrEqualTo(dateBottom + 8, titleTop);
        Assert.IsNull(PresentationSource.FromVisual(view));
    }

    [STATestMethod]
    public void OppositeCorners_ReserveSeparateWidthsForLongText() {
        var view = Create(new() { ShowClock = true, ShowDate = true, ShowTitle = true,
            TitlePosition = ScreenSaverOverlayPosition.BottomRight }, 320, 200, new string('字', 1000));
        double timeRight = view.OverlayPanel.TransformToAncestor(view.OverlayBounds).Transform(new Point(view.OverlayPanel.ActualWidth, 0)).X;
        double titleLeft = view.TitlePanel.TransformToAncestor(view.OverlayBounds).Transform(new Point()).X;
        Assert.IsGreaterThanOrEqualTo(timeRight + 40, titleLeft);
        Assert.IsLessThanOrEqualTo(108d, view.TitlePanel.ActualWidth);
        Assert.AreEqual(TextTrimming.CharacterEllipsis, view.TitleText.TextTrimming);
    }

    [STATestMethod]
    public void OppositeCorners_ReleaseWidthLimitWhenTitleIsHiddenOrMovesToAnotherRow() {
        var options = new ScreenSaverOverlayOptions { ShowClock = true, ShowTitle = true,
            TitlePosition = ScreenSaverOverlayPosition.BottomRight };
        var view = Create(options, 320, 200);
        Assert.AreEqual(108d, view.OverlayPanel.MaxWidth);
        var hidden = options with { ShowTitle = false };
        view.Apply(Text(hidden), hidden);
        Assert.AreEqual(256d, view.OverlayPanel.MaxWidth);
        Assert.AreEqual(Visibility.Collapsed, view.TitlePanel.Visibility);
        var separateRow = options with { TitlePosition = ScreenSaverOverlayPosition.TopRight };
        view.Apply(Text(separateRow), separateRow);
        Assert.AreEqual(256d, view.OverlayPanel.MaxWidth);
        Assert.AreEqual(256d, view.TitlePanel.MaxWidth);
        Assert.AreEqual(Visibility.Visible, view.TitlePanel.Visibility);
        view.Apply(Text(options), options);
        Assert.AreEqual(108d, view.OverlayPanel.MaxWidth);
        Assert.AreEqual(108d, view.TitlePanel.MaxWidth);
    }

    [STATestMethod]
    [DataRow(ScreenSaverOverlaySize.Small, 54d)]
    [DataRow(ScreenSaverOverlaySize.Medium, 72d)]
    [DataRow(ScreenSaverOverlaySize.Large, 96d)]
    public void Size_UsesSharedScaleWithLegacyMediumDefault(ScreenSaverOverlaySize size, double clockSize) {
        var view = Create(new() { ShowClock = true, ShowDate = true, Size = size });
        Assert.AreEqual(clockSize, view.ClockText.FontSize, 0.001);
        Assert.AreEqual(clockSize / 3, view.DateText.FontSize, 0.001);
        Assert.AreEqual(Visibility.Collapsed, view.TitleText.Visibility);
        Assert.IsFalse(view.DriftTransform.HasAnimatedProperties);
    }

    [STATestMethod]
    public void SmallViewportAndLongTitle_AreBoundedAndUseEllipsis() {
        var view = Create(new() { ShowClock = true, ShowDate = true, ShowTitle = true, Size = ScreenSaverOverlaySize.Large },
            320, 200, new string('字', 1000));
        Assert.IsLessThan(96d, view.ClockText.FontSize);
        Assert.IsLessThanOrEqualTo(256.01, view.OverlayPanel.ActualWidth);
        Assert.IsLessThanOrEqualTo(136.01, view.OverlayPanel.ActualHeight);
        Assert.AreEqual(TextTrimming.CharacterEllipsis, view.TitleText.TextTrimming);
        Assert.AreEqual(TextWrapping.NoWrap, view.TitleText.TextWrapping);
    }

    [STATestMethod]
    [DataRow("unload")]
    [DataRow("disable")]
    [DataRow("empty")]
    [DataRow("reload")]
    public void Drift_OnlyRunsWhileLoadedAndVisible_AndReleasesAnimations(string stop) {
        var options = new ScreenSaverOverlayOptions { ShowClock = true, ShowTitle = true,
            TitlePosition = ScreenSaverOverlayPosition.TopRight, Drift = true };
        var view = Create(options);
        Assert.IsFalse(view.DriftTransform.HasAnimatedProperties);
        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Assert.IsTrue(view.DriftTransform.HasAnimatedProperties);
        Assert.IsTrue(view.TitleDriftTransform.HasAnimatedProperties);
        try {
            if (stop is "unload" or "reload") view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            else if (stop == "disable") view.Apply(Text(options), options with { Drift = false });
            else view.Apply(Text(new()), new() { Drift = true });
            Assert.IsFalse(view.DriftTransform.HasAnimatedProperties);
            Assert.IsFalse(view.TitleDriftTransform.HasAnimatedProperties);
            Assert.AreEqual(0d, view.DriftTransform.X);
            Assert.AreEqual(0d, view.DriftTransform.Y);
            Assert.IsNull(PresentationSource.FromVisual(view));
            if (stop == "reload") {
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Assert.IsTrue(view.DriftTransform.HasAnimatedProperties);
                Assert.IsTrue(view.TitleDriftTransform.HasAnimatedProperties);
            }
        }
        finally { view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent)); }
    }

    [STATestMethod]
    public void AccessibleText_FollowsVisibleInformation_AndDropsHiddenOrReplacedContent() {
        var options = new ScreenSaverOverlayOptions { ShowClock = true, ShowDate = true, ShowTitle = true };
        var view = Create(options, title: "Previous wallpaper");
        string visible = string.Join(" ", view.ClockText.Text, view.DateText.Text, view.TitleText.Text);
        Assert.AreEqual(visible, System.Windows.Automation.AutomationProperties.GetName(view));

        view.Apply(Text(new()), new());
        Assert.AreEqual(string.Empty, System.Windows.Automation.AutomationProperties.GetName(view));
        Assert.AreEqual(Visibility.Collapsed, view.OverlayPanel.Visibility);
        Assert.AreEqual(Visibility.Collapsed, view.TitlePanel.Visibility);

        var titleOnly = new ScreenSaverOverlayOptions { ShowTitle = true };
        view.Apply(Text(titleOnly, "Next wallpaper"), titleOnly);
        Assert.AreEqual("Next wallpaper", System.Windows.Automation.AutomationProperties.GetName(view));
        Assert.AreEqual(Visibility.Collapsed, view.ClockText.Visibility);
        Assert.AreEqual(Visibility.Collapsed, view.DateText.Visibility);
    }

    [STATestMethod]
    public void TitleOnly_DoesNotKeepTheClockTimerRunning_AndDisposeReleasesIt() {
        using var host = new ScreenSaverHost();
        var layout = typeof(ScreenSaverHost).GetField("_layout", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var timerField = typeof(ScreenSaverHost).GetField("_overlayTimer", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var refresh = typeof(ScreenSaverHost).GetMethod("RefreshOverlay", BindingFlags.Instance | BindingFlags.NonPublic)!;
        layout.SetValue(host, new ScreenSaverDisplayLayout { Overlay = new() { ShowClock = true } });
        refresh.Invoke(host, null);
        var timer = (DispatcherTimer)timerField.GetValue(host)!;
        Assert.IsTrue(timer.IsEnabled);
        layout.SetValue(host, new ScreenSaverDisplayLayout { Overlay = new() { ShowTitle = true, Drift = true } });
        refresh.Invoke(host, null);
        Assert.IsFalse(timer.IsEnabled);
        host.Dispose();
        Assert.IsNull(timerField.GetValue(host));
    }

    private static ScreenSaverOverlayView Create(ScreenSaverOverlayOptions options, double width = 800, double height = 600, string title = "Title") {
        var view = new ScreenSaverOverlayView();
        view.Apply(Text(options, title), options);
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        view.UpdateLayout();
        Assert.IsNull(PresentationSource.FromVisual(view), "These tests must not attach to a real presentation source.");
        return view;
    }
    private static ScreenSaverOverlayText Text(ScreenSaverOverlayOptions options, string title = "Title") =>
        ScreenSaverOverlayText.Create(options, new DateTimeOffset(2026, 12, 3, 15, 9, 0, TimeSpan.Zero), CultureInfo.GetCultureInfo("ru-RU"), title);
}
