using Moq;
using VirtualPaper.Common;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.WpSettingsPanel.ViewModels;

namespace VirtualPaper.UI.Test.T_WpSettings;

public partial class ScreenSaverViewModelTests {
    [TestMethod]
    [DataRow(ScrEffect.Stardust)]
    [DataRow(ScrEffect.Snow)]
    [DataRow(ScrEffect.Rain)]
    [DataRow(ScrEffect.Fireflies)]
    [DataRow(ScrEffect.Bokeh)]
    [DataRow(ScrEffect.Meteors)]
    public void NewEffectChoices_SaveOnceWithoutStartingScreenSaver(ScrEffect kind) {
        _userSettingsClient.Invocations.Clear();
        _vm.SeletedEffectIndx = (int)kind;
        _vm.SeletedEffectIndx = (int)kind;
        Assert.AreEqual(kind, _settings.Object.ScreenSaverEffect);
        _userSettingsClient.Verify(client => client.SaveAsync<ISettings>(), Times.Once);
        _scrCommandsClient.Verify(client => client.Start(), Times.Never);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(8)]
    [DataRow(999)]
    public void InvalidEffectChoice_DoesNotPersistAnUnsupportedValue(int value) {
        _userSettingsClient.Invocations.Clear();
        _vm.SeletedEffectIndx = value;
        Assert.AreEqual(ScrEffect.None, _settings.Object.ScreenSaverEffect);
        _userSettingsClient.Verify(client => client.SaveAsync<ISettings>(), Times.Never);
    }

    [TestMethod]
    public void EffectLanguageRefresh_PreservesSelectionDuringComboBoxRebinding() {
        _settings.Object.ScreenSaverEffect = ScrEffect.Meteors;
        _vm.SeletedEffectIndx = (int)ScrEffect.Meteors;
        _userSettingsClient.Invocations.Clear();
        _vm.PropertyChanged += (_, args) => {
            if (args.PropertyName == nameof(_vm.Effects)) _vm.SeletedEffectIndx = 0;
        };
        typeof(ScreenSaverViewModel).GetMethod("OnLanguageUpdated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(_vm, [null, EventArgs.Empty]);
        Assert.AreEqual(ScrEffect.Meteors, _settings.Object.ScreenSaverEffect);
        Assert.AreEqual(7, _vm.SeletedEffectIndx);
        _userSettingsClient.Verify(client => client.SaveAsync<ISettings>(), Times.Never);
    }
}
