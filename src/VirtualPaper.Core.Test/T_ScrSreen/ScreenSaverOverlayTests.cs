using System.Globalization;
using System.Text.Json;
using Google.Protobuf;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.DataAssistor;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores;
using VirtualPaper.ScreenSaver.Runtime;

namespace VirtualPaper.Core.Test.T_ScrSreen;

[TestClass]
public class ScreenSaverOverlayTests {
    [TestMethod]
    [DataRow("{}")]
    [DataRow("{\"ScreenSaverOverlay\":null}")]
    public void LegacyOrNullSettings_KeepOverlayDisabled(string json) {
        var settings = JsonSerializer.Deserialize(json, SettingsContext.Default.Settings)!;
        Assert.AreEqual(new ScreenSaverOverlayOptions(), settings.ScreenSaverOverlay);
        Assert.IsFalse(settings.ScreenSaverOverlay.IsEnabled);
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("{\"Overlay\":null}")]
    public void LegacyOrNullDisplayMessage_UsesDisabledOverlay(string json) {
        var layout = JsonSerializer.Deserialize(json, ScreenSaverDisplayContext.Default.ScreenSaverDisplayLayout);
        Assert.IsNotNull(layout);
        Assert.IsNotNull(layout.Overlay);
        var text = ScreenSaverOverlayText.Create(layout.Overlay, DateTimeOffset.Now, CultureInfo.InvariantCulture);
        Assert.AreEqual(string.Empty, text.Clock);
        Assert.AreEqual(string.Empty, text.Date);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void OverlaySettings_RoundTripJsonRpcAndIpc_WithoutPersistingComputedState(bool clock, bool date) {
        var options = new ScreenSaverOverlayOptions { ShowClock = clock, ShowDate = date };
        var settings = new Settings { ScreenSaverOverlay = options };
        string json = JsonSerializer.Serialize(settings, SettingsContext.Default.Settings);
        Assert.DoesNotContain("IsEnabled", json);
        Assert.AreEqual(options, JsonSerializer.Deserialize(json, SettingsContext.Default.Settings)!.ScreenSaverOverlay);
        var wire = Grpc_SettingsData.Parser.ParseFrom(DataAssist.SettingsToGrpc(settings).ToByteArray());
        Assert.AreEqual(options, DataAssist.GrpcToSettings(wire).ScreenSaverOverlay);
        wire.ScreenSaverOverlay = null;
        Assert.AreEqual(new ScreenSaverOverlayOptions(), DataAssist.GrpcToSettings(wire).ScreenSaverOverlay);
        var command = new VirtualPaperScreenSaverDisplaysCmd { Layout = new() { Overlay = options, Language = "ru-RU" } };
        var restored = (VirtualPaperScreenSaverDisplaysCmd)JsonSerializer.Deserialize(
            JsonSerializer.Serialize(command, IpcMessageContext.Default.IpcMessage), IpcMessageContext.Default.IpcMessage)!;
        Assert.IsNotNull(restored);
        Assert.IsNotNull(restored.Layout);
        Assert.AreEqual(options, restored.Layout.Overlay);
        Assert.AreEqual("ru-RU", restored.Layout.Language);
        var layoutMetadata = ScreenSaverDisplayContext.Default.ScreenSaverDisplayLayout;
        Assert.IsNotNull(layoutMetadata);
        var oldLayout = JsonSerializer.Deserialize("{}", layoutMetadata);
        Assert.IsNotNull(oldLayout);
        Assert.IsNotNull(oldLayout.Overlay);
        Assert.IsFalse(oldLayout.Overlay.IsEnabled);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void Text_RespectsIndependentSwitchesAndRegionalFormats(bool clock, bool date) {
        var options = new ScreenSaverOverlayOptions { ShowClock = clock, ShowDate = date };
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
        culture.DateTimeFormat.ShortTimePattern = "'time' HH:mm";
        culture.DateTimeFormat.LongDatePattern = "'date' yyyy-MM-dd";
        var text = ScreenSaverOverlayText.Create(options, new DateTimeOffset(2026, 12, 3, 15, 9, 0, TimeSpan.Zero), culture);
        Assert.AreEqual(clock ? "time 15:09" : "", text.Clock);
        Assert.AreEqual(date ? "date 2026-12-03" : "", text.Date);
        Assert.AreEqual("en-US", text.Language);
        Assert.AreEqual(clock || date, options.IsEnabled);
    }

    [TestMethod]
    [DataRow("zh-CN")]
    [DataRow("zh-TW")]
    [DataRow("ja-JP")]
    [DataRow("ko-KR")]
    [DataRow("en-US")]
    [DataRow("de-DE")]
    [DataRow("fr-FR")]
    [DataRow("es-ES")]
    [DataRow("pt-BR")]
    [DataRow("ru-RU")]
    public void Text_UsesRequestedCultureInsteadOfProcessCulture(string locale) {
        var previous = CultureInfo.CurrentCulture;
        try {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var culture = CultureInfo.GetCultureInfo(locale);
            var now = new DateTimeOffset(2026, 12, 3, 15, 9, 0, TimeSpan.Zero);
            var text = ScreenSaverOverlayText.Create(new() { ShowClock = true, ShowDate = true }, now, culture);
            Assert.AreEqual(now.ToString("t", culture), text.Clock);
            Assert.AreEqual(now.ToString("D", culture), text.Date);
            Assert.AreEqual(locale, text.Language);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [TestMethod]
    [DataRow(0L, 600000000L)]
    [DataRow(52500000L, 547500000L)]
    [DataRow(599999999L, 1L)]
    public void Schedule_AlignsToNextMinute_WithoutZeroOrNegativeIntervals(long elapsedTicks, long expectedTicks) {
        var now = new DateTimeOffset(2026, 12, 31, 23, 59, 0, TimeSpan.FromHours(-3)).AddTicks(elapsedTicks);
        var delay = ScreenSaverOverlayText.UntilNextMinute(now);
        Assert.AreEqual(TimeSpan.FromTicks(expectedTicks), delay);
        Assert.IsTrue(delay > TimeSpan.Zero);
        Assert.AreEqual(0L, (now + delay).Ticks % TimeSpan.TicksPerMinute);
    }
}
