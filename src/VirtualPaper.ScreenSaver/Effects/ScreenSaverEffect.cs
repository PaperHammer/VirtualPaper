using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using VirtualPaper.Common;

namespace VirtualPaper.ScreenSaver.Effects;

// 只管理屏保前景粒子，不持有窗口或参与内容播放调度
internal sealed class ScreenSaverEffect : IDisposable {
    private ScreenSaverEffect(ScrEffect kind, Canvas canvas) { _kind = kind; _canvas = canvas; }

    internal static ScreenSaverEffect? Create(string? effect, Canvas canvas) =>
        Enum.TryParse<ScrEffect>(effect, true, out var kind) && Enum.IsDefined(kind) && kind != ScrEffect.None
            ? new(kind, canvas) : null;

    public void Start() {
        if (_disposed || _started) return;
        _started = true;
        _loaded = _canvas.IsLoaded;
        _canvas.Loaded += Canvas_Loaded;
        _canvas.Unloaded += Canvas_Unloaded;
        _canvas.SizeChanged += Canvas_SizeChanged;
        Rebuild();
    }

    private void Canvas_Loaded(object sender, RoutedEventArgs args) { _loaded = true; Rebuild(); }
    private void Canvas_Unloaded(object sender, RoutedEventArgs args) { _loaded = false; Clear(); }
    private void Canvas_SizeChanged(object sender, SizeChangedEventArgs args) => Rebuild();

    private void Rebuild() {
        if (_disposed || !_started || !_loaded) return;
        Clear();
        double width = _canvas.ActualWidth, height = _canvas.ActualHeight;
        int count = GetParticleCount(_kind, width, height);
        for (int i = 0; i < count; i++) {
            var particle = CreateParticle(width, height);
            _particles.Add(particle);
            _canvas.Children.Add(particle);
        }
    }

    // 按逻辑面积减少小窗口的粒子数，4K、多屏及长时间播放也不会突破每窗上限
    internal static int GetParticleCount(ScrEffect kind, double width, double height) {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return 0;
        int limit = kind switch {
            ScrEffect.Bubble => 18, ScrEffect.Stardust => 64, ScrEffect.Snow => 56, ScrEffect.Rain => 64,
            ScrEffect.Fireflies => 24, ScrEffect.Bokeh => 12, ScrEffect.Meteors => 6, _ => 0,
        };
        return Math.Min(limit, Math.Max(1, (int)Math.Ceiling(Math.Clamp(width / 1920 * (height / 1080), 0, 1) * limit)));
    }

    private Shape CreateParticle(double width, double height) {
        double size = Math.Min(Math.Min(width, height), _kind switch {
            ScrEffect.Bubble => Range(50, 110), ScrEffect.Stardust => Range(1.5, 3.5),
            ScrEffect.Snow => Range(2, 6), ScrEffect.Rain => Range(18, 42),
            ScrEffect.Fireflies => Range(8, 16), ScrEffect.Bokeh => Range(70, 170), _ => Range(80, 160),
        });
        Shape particle = _kind switch {
            ScrEffect.Rain => new Line { X2 = -size / 4, Y2 = size, Width = size / 4, Height = size,
                Stroke = Brushes.LightSteelBlue, StrokeThickness = 1, Opacity = 0.3 },
            ScrEffect.Meteors => new Line { X2 = size, Y2 = size / 2, Width = size, Height = size / 2,
                Stroke = MeteorBrush(), StrokeThickness = 1.6 },
            _ => new Ellipse { Width = size, Height = size, Fill = _kind switch {
                ScrEffect.Bubble or ScrEffect.Bokeh => Glow(Pastel()),
                ScrEffect.Fireflies => Glow(Color.FromRgb(240, 248, 155)), _ => Brushes.White,
            }, Opacity = _kind == ScrEffect.Bokeh ? 0.18 : 0.55 },
        };
        if (_kind == ScrEffect.Bubble) {
            var stroke = new SolidColorBrush(Color.FromArgb(100, 210, 230, 250));
            stroke.Freeze();
            particle.Stroke = stroke;
            particle.StrokeThickness = 1;
        }
        double x = Range(0, Math.Max(0, width - size)), y = Range(0, Math.Max(0, height - size));
        var transform = new TranslateTransform(x, y);
        particle.RenderTransform = transform;
        switch (_kind) {
            case ScrEffect.Stardust:
                Animate(particle, UIElement.OpacityProperty, 0.1, Range(0.5, 0.9), Range(2, 6), reverse: true);
                break;
            case ScrEffect.Snow:
            case ScrEffect.Rain: {
                double duration = _kind == ScrEffect.Snow ? Range(12, 24) : Range(1.5, 3);
                double phase = Range(0, duration);
                double drift = _kind == ScrEffect.Snow ? Range(-35, 35) : -height / 4;
                Animate(transform, TranslateTransform.XProperty, x, x + drift, duration, phase: phase);
                Animate(transform, TranslateTransform.YProperty, -size, height + size, duration, phase: phase);
                break;
            }
            case ScrEffect.Meteors: {
                double period = Range(7, 14), phase = Range(0, period);
                MeteorMotion(transform, TranslateTransform.XProperty, x - height / 2, x + height * 1.5, period, phase);
                MeteorMotion(transform, TranslateTransform.YProperty, -size, height + size, period, phase);
                var fade = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(period),
                    RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(-phase) };
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.75, KeyTime.FromPercent(0.02)));
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.75, KeyTime.FromPercent(0.12)));
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0.2)));
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
                particle.BeginAnimation(UIElement.OpacityProperty, fade);
                break;
            }
            default: {
                double range = _kind == ScrEffect.Fireflies ? 50 : width;
                Animate(transform, TranslateTransform.XProperty, x, Math.Clamp(x + Range(-range, range), 0, Math.Max(0, width - size)),
                    Range(15, 35), reverse: true);
                Animate(transform, TranslateTransform.YProperty, y, Math.Clamp(y + Range(-range, range), 0, Math.Max(0, height - size)),
                    Range(18, 40), reverse: true);
                if (_kind == ScrEffect.Fireflies) Animate(particle, UIElement.OpacityProperty, 0.15, 0.85, Range(2, 5), reverse: true);
                break;
            }
        }
        return particle;
    }

    private void Animate(Animatable target, DependencyProperty property, double from, double to, double seconds, bool reverse = false, double? phase = null) {
        target.BeginAnimation(property, new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) {
            RepeatBehavior = RepeatBehavior.Forever, AutoReverse = reverse,
            BeginTime = TimeSpan.FromSeconds(-(phase ?? Range(0, seconds))),
        });
    }

    private void Animate(UIElement target, DependencyProperty property, double from, double to, double seconds, bool reverse) =>
        target.BeginAnimation(property, new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) {
            RepeatBehavior = RepeatBehavior.Forever, AutoReverse = reverse, BeginTime = TimeSpan.FromSeconds(-Range(0, seconds)),
        });

    // 流星只在每个周期的前一小段划过，其余时间隐藏，不增加生成计时器
    private static void MeteorMotion(TranslateTransform target, DependencyProperty property, double from, double to, double seconds, double phase) {
        var animation = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(seconds),
            RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(-phase) };
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(from, KeyTime.FromPercent(0)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(to, KeyTime.FromPercent(0.2)));
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(to, KeyTime.FromPercent(1)));
        target.BeginAnimation(property, animation);
    }

    private Color Pastel() => _random.Next(3) switch {
        0 => Color.FromRgb(139, 210, 239), 1 => Color.FromRgb(190, 168, 235), _ => Color.FromRgb(149, 224, 190),
    };

    private static Brush Glow(Color color) {
        var brush = new RadialGradientBrush {
            GradientOrigin = new Point(0.35, 0.3),
            GradientStops = new GradientStopCollection {
                new(Color.FromArgb(200, color.R, color.G, color.B), 0),
                new(Color.FromArgb(70, color.R, color.G, color.B), 0.55), new(Colors.Transparent, 1),
            },
        };
        brush.Freeze();
        return brush;
    }

    private static Brush MeteorBrush() {
        var brush = new LinearGradientBrush(Colors.Transparent, Colors.White, new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        return brush;
    }

    private double Range(double min, double max) => min + _random.NextDouble() * (max - min);

    private void Clear() {
        foreach (var particle in _particles) {
            var transform = (TranslateTransform)particle.RenderTransform;
            transform.BeginAnimation(TranslateTransform.XProperty, null);
            transform.BeginAnimation(TranslateTransform.YProperty, null);
            particle.BeginAnimation(UIElement.OpacityProperty, null);
            _canvas.Children.Remove(particle);
        }
        _particles.Clear();
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        _canvas.Loaded -= Canvas_Loaded;
        _canvas.Unloaded -= Canvas_Unloaded;
        _canvas.SizeChanged -= Canvas_SizeChanged;
        Clear();
    }

    private readonly ScrEffect _kind;
    private readonly Canvas _canvas;
    private readonly Random _random = new();
    private readonly List<Shape> _particles = [];
    private bool _started;
    private bool _loaded;
    private bool _disposed;
}
