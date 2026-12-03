using Moq;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.WpSettingsPanel.ViewModels;

namespace VirtualPaper.UI.Test.T_WpSettings;

public partial class ScreenSaverViewModelTests {
    [TestMethod]
    public void Overlay_ChangesOnlyRequestedSwitch_AndSavesWithoutEnablingScreenSaver() {
        _settings.SetupProperty(item => item.ScreenSaverOverlay, new ScreenSaverOverlayOptions());
        Assert.IsFalse(_vm.ShowClock);
        Assert.IsFalse(_vm.ShowDate);
        _vm.ShowClock = true;
        _vm.ShowDate = true;
        _vm.ShowClock = false;
        Assert.AreEqual(new ScreenSaverOverlayOptions { ShowDate = true }, _settings.Object.ScreenSaverOverlay);
        Assert.IsFalse(_settings.Object.IsScreenSaverOn);
        _userSettingsClient.Verify(item => item.SaveAsync<ISettings>(), Times.Exactly(3));
        _scrCommandsClient.Verify(item => item.Start(), Times.Never);
        _scrCommandsClient.Verify(item => item.Stop(), Times.Never);
    }

    [TestMethod]
    public void Overlay_UnchangedValues_DoNotSave() {
        _settings.SetupProperty(item => item.ScreenSaverOverlay, new ScreenSaverOverlayOptions { ShowClock = true });
        _vm.ShowClock = true;
        _vm.ShowDate = false;
        _userSettingsClient.Verify(item => item.SaveAsync<ISettings>(), Times.Never);
    }

    [TestMethod]
    public void Overlay_LanguageRefresh_DoesNotReplaceSavedChoiceOrSaveIt() {
        var options = new ScreenSaverOverlayOptions { ShowClock = true, ShowDate = true, ShowTitle = true, Drift = true,
            Position = ScreenSaverOverlayPosition.TopRight, TitlePosition = ScreenSaverOverlayPosition.TopLeft,
            TimeStyle = ScreenSaverTimeStyle.Hour12, DateStyle = ScreenSaverDateStyle.Iso, Size = ScreenSaverOverlaySize.Large, Opacity = 0.6 };
        _settings.SetupProperty(item => item.ScreenSaverOverlay, options);
        _vm.PropertyChanged += (_, args) => {
            if (args.PropertyName == nameof(_vm.ShowClock)) _vm.ShowClock = false;
            if (args.PropertyName == nameof(_vm.ShowDate)) _vm.ShowDate = false;
            if (args.PropertyName == nameof(_vm.ShowTitle)) _vm.ShowTitle = false;
            if (args.PropertyName == nameof(_vm.OverlayPositionIndex)) _vm.OverlayPositionIndex = 0;
            if (args.PropertyName == nameof(_vm.TitlePositionIndex)) _vm.TitlePositionIndex = 0;
            if (args.PropertyName == nameof(_vm.TimeStyleIndex)) _vm.TimeStyleIndex = 0;
            if (args.PropertyName == nameof(_vm.DateStyleIndex)) _vm.DateStyleIndex = 0;
            if (args.PropertyName == nameof(_vm.OverlaySizeIndex)) _vm.OverlaySizeIndex = 0;
            if (args.PropertyName == nameof(_vm.OverlayOpacityPercent)) _vm.OverlayOpacityPercent = 100;
            if (args.PropertyName == nameof(_vm.OverlayDrift)) _vm.OverlayDrift = false;
        };
        typeof(ScreenSaverViewModel).GetMethod("OnLanguageUpdated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(_vm, [null, EventArgs.Empty]);
        Assert.AreEqual(options, _settings.Object.ScreenSaverOverlay);
        _userSettingsClient.Verify(item => item.SaveAsync<ISettings>(), Times.Never);
    }

    [TestMethod]
    public void Overlay_StyleAndTitleChanges_PreserveOtherFieldsAndDoNotStartScreenSaver() {
        _settings.SetupProperty(item => item.ScreenSaverOverlay, new ScreenSaverOverlayOptions { ShowClock = true });
        _vm.ShowTitle = true;
        _vm.OverlayPositionIndex = (int)ScreenSaverOverlayPosition.TopRight;
        _vm.TitlePositionIndex = (int)ScreenSaverOverlayPosition.BottomRight;
        _vm.TimeStyleIndex = (int)ScreenSaverTimeStyle.Hour12;
        _vm.DateStyleIndex = (int)ScreenSaverDateStyle.Iso;
        _vm.OverlaySizeIndex = (int)ScreenSaverOverlaySize.Large;
        _vm.OverlayOpacityPercent = 60;
        _vm.OverlayDrift = true;
        var expected = new ScreenSaverOverlayOptions { ShowClock = true, ShowTitle = true, Position = ScreenSaverOverlayPosition.TopRight,
            TitlePosition = ScreenSaverOverlayPosition.BottomRight, TimeStyle = ScreenSaverTimeStyle.Hour12, DateStyle = ScreenSaverDateStyle.Iso,
            Size = ScreenSaverOverlaySize.Large, Opacity = 0.6, Drift = true };
        Assert.AreEqual(expected, _settings.Object.ScreenSaverOverlay);
        Assert.IsTrue(_vm.HasOverlayInformation);
        Assert.IsTrue(_vm.HasTimeInformation);
        _vm.OverlayPositionIndex = (int)expected.Position;
        _vm.TitlePositionIndex = (int)expected.TitlePosition;
        _vm.TimeStyleIndex = (int)expected.TimeStyle;
        _vm.DateStyleIndex = (int)expected.DateStyle;
        _vm.OverlaySizeIndex = (int)expected.Size;
        _vm.OverlayOpacityPercent = 60;
        _vm.OverlayDrift = true;
        _vm.ShowTitle = true;
        _userSettingsClient.Verify(item => item.SaveAsync<ISettings>(), Times.Exactly(8));
        _scrCommandsClient.Verify(item => item.Start(), Times.Never);
        _scrCommandsClient.Verify(item => item.Stop(), Times.Never);
    }

    [TestMethod]
    public void Overlay_InvalidInputDoesNotSave_AndBoundsAreNormalized() {
        _settings.SetupProperty(item => item.ScreenSaverOverlay, new ScreenSaverOverlayOptions());
        _vm.OverlayPositionIndex = -1;
        _vm.OverlayPositionIndex = 100;
        _vm.TitlePositionIndex = -1;
        _vm.TitlePositionIndex = 100;
        _vm.TimeStyleIndex = -1;
        _vm.TimeStyleIndex = 100;
        _vm.DateStyleIndex = -1;
        _vm.DateStyleIndex = 100;
        _vm.OverlaySizeIndex = -1;
        _vm.OverlaySizeIndex = 100;
        _vm.OverlayOpacityPercent = double.NaN;
        _vm.OverlayOpacityPercent = double.PositiveInfinity;
        _userSettingsClient.Verify(item => item.SaveAsync<ISettings>(), Times.Never);
        Assert.IsFalse(_vm.HasOverlayInformation);
        Assert.IsFalse(_vm.HasTimeInformation);
        Assert.HasCount(5, _vm.OverlayPositions);
        Assert.HasCount(3, _vm.OverlaySizes);
        Assert.HasCount(3, _vm.TimeStyles);
        Assert.HasCount(3, _vm.DateStyles);
        _vm.OverlayOpacityPercent = -10;
        Assert.AreEqual(10d, _vm.OverlayOpacityPercent);
        _vm.OverlayOpacityPercent = 200;
        Assert.AreEqual(100d, _vm.OverlayOpacityPercent);
        _userSettingsClient.Verify(item => item.SaveAsync<ISettings>(), Times.Exactly(2));
    }
}
