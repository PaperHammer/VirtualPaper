using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Google.Protobuf;
using VirtualPaper.Common;
using VirtualPaper.DataAssistor;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores;
using VirtualPaper.ScreenSaver.Effects;

namespace VirtualPaper.ScreenSaver.Test;

[TestClass]
public class ScreenSaverEffectTests {
    [STATestMethod]
    [DataRow(ScrEffect.Bubble, 18, true, false, false)]
    [DataRow(ScrEffect.Stardust, 64, false, true, false)]
    [DataRow(ScrEffect.Snow, 56, true, false, false)]
    [DataRow(ScrEffect.Rain, 64, true, false, true)]
    [DataRow(ScrEffect.Fireflies, 24, true, true, false)]
    [DataRow(ScrEffect.Bokeh, 12, true, false, false)]
    [DataRow(ScrEffect.Meteors, 6, true, true, true)]
    public void Effects_AreBoundedAndHaveDistinctAnimationsWithoutNativeWindows(ScrEffect kind, int limit, bool moves, bool fades, bool line) {
        var canvas = CanvasAt(1920, 1080);
        using var effect = ScreenSaverEffect.Create(kind.ToString(), canvas)!;
        effect.Start();
        Assert.IsEmpty(canvas.Children, "Particles wait for the content canvas to be loaded.");
        canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        var particles = canvas.Children.OfType<Shape>().ToArray();
        Assert.HasCount(limit, particles);
        foreach (var particle in particles) {
            Assert.AreEqual(line, particle is Line);
            Assert.AreEqual(moves, ((TranslateTransform)particle.RenderTransform).HasAnimatedProperties);
            Assert.AreEqual(fades, particle.HasAnimatedProperties);
            var brush = particle.Fill ?? particle.Stroke;
            Assert.IsNotNull(brush);
            Assert.IsTrue(brush.IsFrozen);
        }
        Assert.IsNull(PresentationSource.FromVisual(canvas));
        effect.Start();
        CollectionAssert.AreEqual(particles, canvas.Children.OfType<Shape>().ToArray(), "Repeated Start must retain existing particles.");
        canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        Assert.IsEmpty(canvas.Children);
        AssertStopped(particles);
        canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Assert.HasCount(limit, canvas.Children);
        var reloaded = canvas.Children.OfType<Shape>().ToArray();
        effect.Dispose();
        AssertStopped(reloaded);
        Assert.IsEmpty(canvas.Children);
        canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        effect.Start();
        Assert.IsEmpty(canvas.Children, "Disposed effects cannot restart through events or Start.");
    }

    [TestMethod]
    [DataRow(ScrEffect.Bubble, 18)]
    [DataRow(ScrEffect.Stardust, 64)]
    [DataRow(ScrEffect.Snow, 56)]
    [DataRow(ScrEffect.Rain, 64)]
    [DataRow(ScrEffect.Fireflies, 24)]
    [DataRow(ScrEffect.Bokeh, 12)]
    [DataRow(ScrEffect.Meteors, 6)]
    public void Counts_ScaleDownForSmallDisplays_AndNeverGrowPastTheirLimit(ScrEffect kind, int limit) {
        Assert.AreEqual(limit, ScreenSaverEffect.GetParticleCount(kind, 1920, 1080));
        Assert.AreEqual(limit, ScreenSaverEffect.GetParticleCount(kind, 7680, 4320));
        Assert.AreEqual(limit, ScreenSaverEffect.GetParticleCount(kind, double.MaxValue, double.MaxValue));
        int small = ScreenSaverEffect.GetParticleCount(kind, 640, 360);
        Assert.IsGreaterThan(0, small);
        Assert.IsLessThan(limit, small);
        Assert.AreEqual(0, ScreenSaverEffect.GetParticleCount(kind, 0, 1080));
        Assert.AreEqual(0, ScreenSaverEffect.GetParticleCount(kind, 1920, -1));
        Assert.AreEqual(0, ScreenSaverEffect.GetParticleCount(kind, double.NaN, 1080));
        Assert.AreEqual(0, ScreenSaverEffect.GetParticleCount(kind, 1920, double.PositiveInfinity));
    }

    [STATestMethod]
    public void DefaultParticles_KeepReadableSizesAndOutlines_WithoutIncreasingCounts() {
        foreach (var kind in new[] { ScrEffect.Snow, ScrEffect.Rain, ScrEffect.Fireflies, ScrEffect.Meteors }) {
            var canvas = CanvasAt(1920, 1080);
            using var effect = ScreenSaverEffect.Create(kind.ToString(), canvas)!;
            effect.Start();
            canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.HasCount(ScreenSaverEffect.GetParticleCount(kind, 1920, 1080), canvas.Children);
            foreach (var particle in canvas.Children.OfType<Shape>()) {
                if (kind == ScrEffect.Snow) {
                    Assert.IsTrue(particle.Width >= 3 && particle.Width <= 8);
                    Assert.IsGreaterThanOrEqualTo(0.75, particle.Opacity);
                }
                else if (kind == ScrEffect.Fireflies) Assert.IsGreaterThanOrEqualTo(12d, particle.Width);
                else {
                    var line = (Line)particle;
                    Assert.IsGreaterThanOrEqualTo(kind == ScrEffect.Rain ? 1.4 : 2.5, line.StrokeThickness);
                    Assert.IsGreaterThanOrEqualTo(kind == ScrEffect.Rain ? 24d : 130d, Math.Max(line.Width, line.Height));
                    if (kind == ScrEffect.Rain) Assert.IsGreaterThanOrEqualTo(0.5, line.Opacity);
                }
            }
        }
    }

    [STATestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("None")]
    [DataRow("NotAnEffect")]
    [DataRow("999")]
    public void NoneOrUnknownNames_DoNotCreateAnEffect(string? name) {
        var canvas = CanvasAt(800, 600);
        Assert.IsNull(ScreenSaverEffect.Create(name, canvas));
        Assert.AreEqual(0, ScreenSaverEffect.GetParticleCount((ScrEffect)999, 800, 600));
        Assert.IsEmpty(canvas.Children);
    }

    [STATestMethod]
    public void Resize_ReplacesOnlyOwnedParticles_AndStopsTheOldAnimations() {
        var canvas = CanvasAt(1920, 1080);
        var other = new TextBlock { Text = "Not owned by the effect" };
        canvas.Children.Add(other);
        using var effect = ScreenSaverEffect.Create("snow", canvas)!;
        effect.Start();
        canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        var previous = canvas.Children.OfType<Shape>().ToArray();
        Arrange(canvas, 640, 360);
        AssertStopped(previous);
        Assert.IsTrue(canvas.Children.Contains(other));
        Assert.HasCount(ScreenSaverEffect.GetParticleCount(ScrEffect.Snow, 640, 360), canvas.Children.OfType<Shape>().ToArray());
        Assert.IsFalse(previous.Any(particle => canvas.Children.Contains(particle)));
        effect.Dispose();
        Assert.HasCount(1, canvas.Children);
        Assert.AreSame(other, canvas.Children[0]);
    }

    [STATestMethod]
    public void ZeroSize_WaitsUntilTheLoadedCanvasHasUsableBounds() {
        var canvas = CanvasAt(0, 0);
        using var effect = ScreenSaverEffect.Create("Bubble", canvas)!;
        effect.Start();
        canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Assert.IsEmpty(canvas.Children);
        Arrange(canvas, 800, 600);
        Assert.IsNotEmpty(canvas.Children);
    }

    [STATestMethod]
    [DataRow("Snow")]
    [DataRow("Stardust")]
    [DataRow("Meteors")]
    public void RunningEffect_StopsOldAnimationsAtZeroSize_AndRecreatesParticlesWhenBoundsRecover(string name) {
        var canvas = CanvasAt(800, 600);
        using var effect = ScreenSaverEffect.Create(name, canvas)!;
        effect.Start();
        canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        var previous = canvas.Children.OfType<Shape>().ToArray();
        Assert.IsNotEmpty(previous);
        Arrange(canvas, 0, 0);
        Assert.IsEmpty(canvas.Children);
        AssertStopped(previous);
        Arrange(canvas, 800, 600);
        Assert.IsNotEmpty(canvas.Children);
        Assert.IsFalse(previous.Any(particle => canvas.Children.Contains(particle)));
    }

    [STATestMethod]
    public void DisposedEffect_IsCollectibleWhileItsCanvasRemainsAlive() {
        var canvas = CanvasAt(800, 600);
        var weak = CreateDisposedEffect(canvas);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.IsFalse(weak.IsAlive, "Canvas events must not retain the disposed effect.");
        GC.KeepAlive(canvas);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateDisposedEffect(Canvas canvas) {
        var effect = ScreenSaverEffect.Create("Fireflies", canvas)!;
        effect.Start();
        canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        effect.Dispose();
        return new(effect);
    }

    [TestMethod]
    [DataRow(ScrEffect.None, 0)]
    [DataRow(ScrEffect.Bubble, 1)]
    [DataRow(ScrEffect.Stardust, 2)]
    [DataRow(ScrEffect.Snow, 3)]
    [DataRow(ScrEffect.Rain, 4)]
    [DataRow(ScrEffect.Fireflies, 5)]
    [DataRow(ScrEffect.Bokeh, 6)]
    [DataRow(ScrEffect.Meteors, 7)]
    public void EffectIdentifiers_KeepLegacyValuesAndRoundTripJsonAndRpc(ScrEffect kind, int expectedId) {
        Assert.AreEqual(expectedId, (int)kind);
        var settings = new Settings { ScreenSaverEffect = kind };
        string json = JsonSerializer.Serialize(settings, SettingsContext.Default.Settings);
        Assert.AreEqual(kind, JsonSerializer.Deserialize(json, SettingsContext.Default.Settings)!.ScreenSaverEffect);
        var wire = Grpc_SettingsData.Parser.ParseFrom(DataAssist.SettingsToGrpc(settings).ToByteArray());
        Assert.AreEqual(expectedId, (int)wire.ScreenSaverEffect);
        Assert.AreEqual(kind, DataAssist.GrpcToSettings(wire).ScreenSaverEffect);
    }

    private static Canvas CanvasAt(double width, double height) {
        var canvas = new Canvas();
        Arrange(canvas, width, height);
        return canvas;
    }

    private static void Arrange(Canvas canvas, double width, double height) {
        canvas.Measure(new Size(width, height));
        canvas.Arrange(new Rect(0, 0, width, height));
        canvas.UpdateLayout();
        Assert.IsNull(PresentationSource.FromVisual(canvas));
    }

    private static void AssertStopped(IEnumerable<Shape> particles) {
        foreach (var particle in particles) {
            Assert.IsFalse(((TranslateTransform)particle.RenderTransform).HasAnimatedProperties);
            Assert.IsFalse(particle.HasAnimatedProperties);
        }
    }
}
