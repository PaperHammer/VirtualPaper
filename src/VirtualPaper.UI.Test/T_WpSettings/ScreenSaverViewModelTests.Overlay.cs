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
        var options = new ScreenSaverOverlayOptions { ShowClock = true, ShowDate = true };
        _settings.SetupProperty(item => item.ScreenSaverOverlay, options);
        _vm.PropertyChanged += (_, args) => {
            if (args.PropertyName == nameof(_vm.ShowClock)) _vm.ShowClock = false;
            if (args.PropertyName == nameof(_vm.ShowDate)) _vm.ShowDate = false;
        };
        typeof(ScreenSaverViewModel).GetMethod("OnLanguageUpdated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(_vm, [null, EventArgs.Empty]);
        Assert.AreEqual(options, _settings.Object.ScreenSaverOverlay);
        _userSettingsClient.Verify(item => item.SaveAsync<ISettings>(), Times.Never);
    }
}
