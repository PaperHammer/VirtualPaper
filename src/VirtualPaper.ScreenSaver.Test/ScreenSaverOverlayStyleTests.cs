using System.Globalization;
using System.Text.Json;
using Google.Protobuf;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.DataAssistor;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores;

namespace VirtualPaper.ScreenSaver.Test;

[TestClass]
public class ScreenSaverOverlayStyleTests {
    [TestMethod]
    public void OldClockAndDateSettings_PreserveTheirAppearance() {
        var settings = JsonSerializer.Deserialize("{\"ScreenSaverOverlay\":{\"ShowClock\":true,\"ShowDate\":true}}", SettingsContext.Default.Settings)!;
        var options = settings.ScreenSaverOverlay;
        Assert.IsTrue(options.ShowClock);
        Assert.IsTrue(options.ShowDate);
        Assert.IsFalse(options.ShowTitle);
        Assert.IsFalse(options.Drift);
        Assert.AreEqual(ScreenSaverOverlayPosition.BottomLeft, options.Position);
        Assert.AreEqual(ScreenSaverOverlayPosition.BottomLeft, options.TitlePosition);
        Assert.AreEqual(ScreenSaverTimeStyle.System, options.TimeStyle);
        Assert.AreEqual(ScreenSaverDateStyle.System, options.DateStyle);
        Assert.AreEqual(ScreenSaverOverlaySize.Medium, options.Size);
        Assert.AreEqual(1d, options.Opacity);
        var older = DataAssist.GrpcToScreenSaverOverlay(new() { ShowClock = true, ShowDate = true });
        Assert.AreEqual(options, older);
    }

    [TestMethod]
    public void FullOptions_RoundTripJsonAndSerializedProtobuf() {
        var options = new ScreenSaverOverlayOptions { ShowTitle = true, ShowDate = true, Drift = true,
            Position = ScreenSaverOverlayPosition.TopRight, TitlePosition = ScreenSaverOverlayPosition.BottomLeft,
            TimeStyle = ScreenSaverTimeStyle.Hour12, DateStyle = ScreenSaverDateStyle.Iso,
            Size = ScreenSaverOverlaySize.Large, Opacity = 0.45 };
        var settings = new Settings { ScreenSaverOverlay = options };
        string json = JsonSerializer.Serialize(settings, SettingsContext.Default.Settings);
        Assert.AreEqual(options, JsonSerializer.Deserialize(json, SettingsContext.Default.Settings)!.ScreenSaverOverlay);
        Assert.DoesNotContain("IsEnabled", json);
        var wire = Grpc_SettingsData.Parser.ParseFrom(DataAssist.SettingsToGrpc(settings).ToByteArray());
        Assert.IsTrue(wire.ScreenSaverOverlay.HasShowTitle);
        Assert.IsTrue(wire.ScreenSaverOverlay.HasDrift);
        Assert.IsTrue(wire.ScreenSaverOverlay.HasPosition);
        Assert.IsTrue(wire.ScreenSaverOverlay.HasSize);
        Assert.IsTrue(wire.ScreenSaverOverlay.HasOpacity);
        Assert.IsTrue(wire.ScreenSaverOverlay.HasTitlePosition);
        Assert.IsTrue(wire.ScreenSaverOverlay.HasTimeStyle);
        Assert.IsTrue(wire.ScreenSaverOverlay.HasDateStyle);
        Assert.AreEqual(options, DataAssist.GrpcToSettings(wire).ScreenSaverOverlay);
    }

    [TestMethod]
    public void OldOverlayMessage_PreservesNewFields_ButExplicitNewValuesReplaceThem() {
        var saved = new ScreenSaverOverlayOptions { ShowTitle = true, Drift = true, Position = ScreenSaverOverlayPosition.Center,
            TitlePosition = ScreenSaverOverlayPosition.TopLeft, TimeStyle = ScreenSaverTimeStyle.Hour24,
            DateStyle = ScreenSaverDateStyle.Short, Size = ScreenSaverOverlaySize.Large, Opacity = 0.4 };
        var old = new Grpc_ScreenSaverOverlay { ShowClock = true, ShowDate = true };
        Assert.AreEqual(saved with { ShowClock = true, ShowDate = true }, DataAssist.GrpcToScreenSaverOverlay(old, saved));
        var explicitDefaults = DataAssist.ScreenSaverOverlayToGrpc(new());
        Assert.IsTrue(explicitDefaults.HasShowTitle);
        Assert.IsTrue(explicitDefaults.HasDrift);
        Assert.AreEqual(new ScreenSaverOverlayOptions(), DataAssist.GrpcToScreenSaverOverlay(explicitDefaults, saved));
    }

    [TestMethod]
    public void PartialStyleMessage_UpdatesExplicitDefaultWithoutResettingOmittedFields() {
        var saved = new ScreenSaverOverlayOptions { ShowClock = true, ShowDate = true, ShowTitle = true, Drift = true,
            Position = ScreenSaverOverlayPosition.Center, TitlePosition = ScreenSaverOverlayPosition.TopRight,
            TimeStyle = ScreenSaverTimeStyle.Hour12, DateStyle = ScreenSaverDateStyle.Iso,
            Size = ScreenSaverOverlaySize.Large, Opacity = 0.4 };
        var wire = Grpc_ScreenSaverOverlay.Parser.ParseFrom(new Grpc_ScreenSaverOverlay {
            ShowClock = true, ShowDate = true, TitlePosition = (int)ScreenSaverOverlayPosition.BottomLeft,
        }.ToByteArray());
        Assert.IsTrue(wire.HasTitlePosition);
        Assert.IsFalse(wire.HasTimeStyle);
        Assert.IsFalse(wire.HasDateStyle);
        Assert.AreEqual(saved with { TitlePosition = ScreenSaverOverlayPosition.BottomLeft }, DataAssist.GrpcToScreenSaverOverlay(wire, saved));
    }

    [TestMethod]
    [DataRow(-1d, 0.1)]
    [DataRow(0d, 0.1)]
    [DataRow(0.6, 0.6)]
    [DataRow(10d, 1d)]
    [DataRow(double.NaN, 1d)]
    [DataRow(double.PositiveInfinity, 1d)]
    public void InvalidValues_AreNormalizedAtSettingsAndRpcBoundaries(double opacity, double expected) {
        var invalid = new ScreenSaverOverlayOptions { Position = (ScreenSaverOverlayPosition)999,
            TitlePosition = (ScreenSaverOverlayPosition)(-1), TimeStyle = (ScreenSaverTimeStyle)999, DateStyle = (ScreenSaverDateStyle)999,
            Size = (ScreenSaverOverlaySize)(-1), Opacity = opacity, ShowTitle = true };
        var normalized = new ScreenSaverOverlayOptions { ShowTitle = true, Opacity = expected };
        Assert.AreEqual(normalized, new Settings { ScreenSaverOverlay = invalid }.ScreenSaverOverlay);
        Assert.AreEqual(normalized, DataAssist.GrpcToScreenSaverOverlay(new() {
            ShowTitle = true, Position = 999, TitlePosition = -1, TimeStyle = 999, DateStyle = 999, Size = -1, Opacity = opacity }));
        Assert.AreSame(normalized, normalized.Normalize());
    }
}
