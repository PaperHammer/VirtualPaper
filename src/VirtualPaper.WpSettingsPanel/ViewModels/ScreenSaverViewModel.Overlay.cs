using VirtualPaper.Common.Runtime.ScreenSaver;

namespace VirtualPaper.WpSettingsPanel.ViewModels;

public partial class ScreenSaverViewModel {
    private ScreenSaverOverlayOptions OverlayOptions => _userSettingsClient.Settings.ScreenSaverOverlay ?? new();
    public bool ShowClock {
        get => OverlayOptions.ShowClock;
        set => SetOverlayOptions(OverlayOptions with { ShowClock = value });
    }
    public bool ShowDate {
        get => OverlayOptions.ShowDate;
        set => SetOverlayOptions(OverlayOptions with { ShowDate = value });
    }
    private void SetOverlayOptions(ScreenSaverOverlayOptions options) {
        if (_isRefreshingLanguage || options == OverlayOptions) return;
        _userSettingsClient.Settings.ScreenSaverOverlay = options;
        RefreshOverlayProperties();
        UpdateSettingsConfigFile();
    }
    private void RefreshOverlayProperties() {
        OnPropertyChanged(nameof(ShowClock));
        OnPropertyChanged(nameof(ShowDate));
    }
}
