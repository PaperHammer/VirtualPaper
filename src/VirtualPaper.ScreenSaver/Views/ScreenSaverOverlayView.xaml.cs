using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.ScreenSaver.Runtime;

namespace VirtualPaper.ScreenSaver.Views;

public partial class ScreenSaverOverlayView : UserControl {
    public ScreenSaverOverlayView() => InitializeComponent();

    internal void Apply(ScreenSaverOverlayText text, ScreenSaverOverlayOptions options) {
        options = options.Normalize();
        _text = text;
        _joinTitle = options.Position == options.TitlePosition;
        var titleParent = _joinTitle ? OverlayPanel : TitlePanel;
        if (TitleText.Parent != titleParent) {
            ((Panel)TitleText.Parent).Children.Remove(TitleText);
            titleParent.Children.Add(TitleText);
        }
        UpdateText(ClockText, text.Clock);
        UpdateText(DateText, text.Date);
        UpdateText(TitleText, text.Title);
        System.Windows.Automation.AutomationProperties.SetName(this,
            string.Join(" ", new[] { text.Clock, text.Date, text.Title }.Where(value => !string.IsNullOrEmpty(value))));
        bool hasTime = !string.IsNullOrEmpty(text.Clock) || !string.IsNullOrEmpty(text.Date);
        OverlayPanel.Visibility = !hasTime && (!_joinTitle || string.IsNullOrEmpty(text.Title))
            ? Visibility.Collapsed : Visibility.Visible;
        TitlePanel.Visibility = !_joinTitle && !string.IsNullOrEmpty(text.Title) ? Visibility.Visible : Visibility.Collapsed;
        TitleText.Margin = _joinTitle && hasTime ? new Thickness(0, 8, 0, 0) : new Thickness(0);
        OverlayPanel.Language = System.Windows.Markup.XmlLanguage.GetLanguage(text.Language);
        TitlePanel.Language = OverlayPanel.Language;
        if (_options != options) {
            _options = options;
            SetPosition(OverlayPanel, options.Position);
            SetPosition(TitlePanel, options.TitlePosition);
            OverlayPanel.Opacity = TitlePanel.Opacity = options.Opacity;
        }
        ClockText.TextAlignment = DateText.TextAlignment = TextAlignmentFor(OverlayPanel);
        TitleText.TextAlignment = TextAlignmentFor(titleParent);
        UpdatePanelWidths();
        UpdateFonts();
        UpdateDrift();
    }

    private static void SetPosition(StackPanel panel, ScreenSaverOverlayPosition position) {
        panel.HorizontalAlignment = position switch {
            ScreenSaverOverlayPosition.BottomRight or ScreenSaverOverlayPosition.TopRight => HorizontalAlignment.Right,
            ScreenSaverOverlayPosition.Center => HorizontalAlignment.Center, _ => HorizontalAlignment.Left,
        };
        panel.VerticalAlignment = position switch {
            ScreenSaverOverlayPosition.TopLeft or ScreenSaverOverlayPosition.TopRight => VerticalAlignment.Top,
            ScreenSaverOverlayPosition.Center => VerticalAlignment.Center, _ => VerticalAlignment.Bottom,
        };
    }

    private static TextAlignment TextAlignmentFor(StackPanel panel) => panel.HorizontalAlignment switch {
        HorizontalAlignment.Right => TextAlignment.Right, HorizontalAlignment.Center => TextAlignment.Center, _ => TextAlignment.Left,
    };

    private void UpdatePanelWidths() {
        double width = OverlayBounds.ActualWidth;
        // 同一行的左右两组各占半屏，给阴影及漂移保留间隔，长标题仍使用省略号
        if (OverlayPanel.Visibility == Visibility.Visible && TitlePanel.Visibility == Visibility.Visible
            && OverlayPanel.VerticalAlignment == TitlePanel.VerticalAlignment) width = Math.Max(0, (width - 40) / 2);
        OverlayPanel.MaxWidth = TitlePanel.MaxWidth = width;
    }

    private static void UpdateText(TextBlock target, string text) {
        if (target.Text != text) target.Text = text;
        target.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateFonts() {
        if (_options == null || _text == null) return;
        double contentHeight = (string.IsNullOrEmpty(_text.Clock) ? 0 : 72) + (string.IsNullOrEmpty(_text.Date) ? 0 : 24)
            + (!_joinTitle || string.IsNullOrEmpty(_text.Title) ? 0 : 22);
        double scale = FontScale(contentHeight);
        if (_fontScale != scale) {
            _fontScale = scale;
            ClockText.FontSize = 72 * scale;
            DateText.FontSize = 24 * scale;
        }
        double titleScale = _joinTitle ? scale : FontScale(22);
        if (_titleFontScale == titleScale) return;
        _titleFontScale = titleScale;
        TitleText.FontSize = 22 * titleScale;
    }

    private double FontScale(double contentHeight) {
        double scale = _options!.Size switch { ScreenSaverOverlaySize.Small => 0.75, ScreenSaverOverlaySize.Large => 4d / 3, _ => 1 };
        // 小屏或高 DPI 下只缩小文字，给字体回退及上下边距保留空间
        if (ActualHeight > 0 && contentHeight > 0)
            scale = Math.Min(scale, Math.Max(1, ActualHeight - 80) / (contentHeight * 1.5));
        return scale;
    }

    private void View_Loaded(object sender, RoutedEventArgs args) { _active = true; UpdateDrift(); }
    private void View_Unloaded(object sender, RoutedEventArgs args) { _active = false; UpdateDrift(); }
    private void View_SizeChanged(object sender, SizeChangedEventArgs args) { UpdateFonts(); UpdateDrift(); }
    private void OverlayBounds_SizeChanged(object sender, SizeChangedEventArgs args) => UpdatePanelWidths();
    private void Panel_SizeChanged(object sender, SizeChangedEventArgs args) => UpdateDrift();

    private void UpdateDrift() {
        UpdateDrift(OverlayPanel, DriftTransform, ref _driftTarget);
        UpdateDrift(TitlePanel, TitleDriftTransform, ref _titleDriftTarget);
    }

    private void UpdateDrift(StackPanel panel, TranslateTransform transform, ref (double X, double Y)? driftTarget) {
        if (!_active || _options?.Drift != true || panel.Visibility != Visibility.Visible || ActualWidth <= 0 || ActualHeight <= 0) {
            StopDrift(transform, ref driftTarget);
            return;
        }
        double x = Math.Min(12, Math.Max(0, (ActualWidth - panel.ActualWidth) / 2 - 8));
        double y = Math.Min(12, Math.Max(0, (ActualHeight - panel.ActualHeight) / 2 - 8));
        if (panel.HorizontalAlignment == HorizontalAlignment.Right) x = -x;
        if (panel.VerticalAlignment is VerticalAlignment.Bottom or VerticalAlignment.Center) y = -y;
        if (x == 0 && y == 0) { StopDrift(transform, ref driftTarget); return; }
        if (driftTarget == (x, y)) return;
        driftTarget = (x, y);
        // 合成动画自行运行；文本分钟刷新不会重建同一组动画，也不增加托管计时器
        transform.BeginAnimation(TranslateTransform.XProperty, Animation(x, 50));
        transform.BeginAnimation(TranslateTransform.YProperty, Animation(y, 67));
    }

    private static DoubleAnimation Animation(double target, int seconds) => new(0, target, TimeSpan.FromSeconds(seconds)) {
        AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
    };

    private static void StopDrift(TranslateTransform transform, ref (double X, double Y)? driftTarget) {
        if (driftTarget == null) return;
        driftTarget = null;
        transform.BeginAnimation(TranslateTransform.XProperty, null);
        transform.BeginAnimation(TranslateTransform.YProperty, null);
        transform.X = transform.Y = 0;
    }

    private ScreenSaverOverlayOptions? _options;
    private ScreenSaverOverlayText? _text;
    private double _fontScale = double.NaN;
    private double _titleFontScale = double.NaN;
    private bool _active;
    private bool _joinTitle;
    private (double X, double Y)? _driftTarget;
    private (double X, double Y)? _titleDriftTarget;
}
