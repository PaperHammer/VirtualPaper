using System.Diagnostics;
using System.Text.Json;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.ScreenSaver;

namespace VirtualPaper.Core.Test.T_ScrSreen;

public partial class ScrControlTests {
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Startup_ForwardsSameOverlayAndLanguageToAutomaticScreenSaverAndPreview(bool preview) {
        var options = new ScreenSaverOverlayOptions { ShowClock = true, ShowDate = true, ShowTitle = true, Drift = true,
            Position = ScreenSaverOverlayPosition.Center, TitlePosition = ScreenSaverOverlayPosition.TopLeft,
            TimeStyle = ScreenSaverTimeStyle.Hour24, DateStyle = ScreenSaverDateStyle.Short, Size = ScreenSaverOverlaySize.Small, Opacity = 0.6 };
        _settings.Object.Settings.ScreenSaverOverlay = options;
        _settings.Object.Settings.Language = "ru-RU";
        _settings.Object.Settings.ScreenSaverEffect = ScrEffect.Meteors;
        ProcessStartInfo? started = null;
        _launcher.Setup(item => item.Launch(It.IsAny<ProcessStartInfo>())).Callback<ProcessStartInfo>(info => started = info);
        Task<bool>? ready = null;
        if (preview) ready = _sut.PreviewAsync();
        else { await _sut.StartAsync(); FireTick(); }
        Assert.IsNotNull(started);
        Assert.AreEqual("Meteors", started.ArgumentList[started.ArgumentList.IndexOf("--effect") + 1]);
        string json = started.ArgumentList[started.ArgumentList.IndexOf("--displays") + 1];
        var layout = JsonSerializer.Deserialize(json, ScreenSaverDisplayContext.Default.ScreenSaverDisplayLayout)!;
        Assert.AreEqual(options, layout.Overlay);
        Assert.AreEqual("ru-RU", layout.Language);
        SimulateWpLoaded();
        if (ready != null) Assert.IsTrue(await ready.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.IsTrue(_sut.IsRunning);
    }
}
