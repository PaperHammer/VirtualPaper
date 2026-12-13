using System;
using System.Collections.Generic;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.UIComponent.Utils;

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
    public bool ShowTitle {
        get => OverlayOptions.ShowTitle;
        set => SetOverlayOptions(OverlayOptions with { ShowTitle = value });
    }
    public bool HasOverlayInformation => OverlayOptions.IsEnabled;
    public bool HasTimeInformation => OverlayOptions.ShowClock || OverlayOptions.ShowDate;
    public List<string> OverlayPositions { get; private set; } = [];
    public List<string> OverlaySizes { get; private set; } = [];
    public List<string> TimeStyles { get; private set; } = [];
    public List<string> DateStyles { get; private set; } = [];
    public int OverlayPositionIndex {
        get => (int)OverlayOptions.Position;
        set {
            if (value is < 0 or > 4) return;
            SetOverlayOptions(OverlayOptions with { Position = (ScreenSaverOverlayPosition)value });
        }
    }
    public int TitlePositionIndex {
        get => (int)OverlayOptions.TitlePosition;
        set {
            if (value is < 0 or > 4) return;
            SetOverlayOptions(OverlayOptions with { TitlePosition = (ScreenSaverOverlayPosition)value });
        }
    }
    public int TimeStyleIndex {
        get => (int)OverlayOptions.TimeStyle;
        set {
            if (value is < 0 or > 2) return;
            SetOverlayOptions(OverlayOptions with { TimeStyle = (ScreenSaverTimeStyle)value });
        }
    }
    public int DateStyleIndex {
        get => (int)OverlayOptions.DateStyle;
        set {
            if (value is < 0 or > 2) return;
            SetOverlayOptions(OverlayOptions with { DateStyle = (ScreenSaverDateStyle)value });
        }
    }
    public int OverlaySizeIndex {
        get => (int)OverlayOptions.Size;
        set {
            if (value is < 0 or > 2) return;
            SetOverlayOptions(OverlayOptions with { Size = (ScreenSaverOverlaySize)value });
        }
    }
    public double OverlayOpacityPercent {
        get => OverlayOptions.Opacity * 100;
        set {
            if (!double.IsFinite(value)) return;
            SetOverlayOptions(OverlayOptions with { Opacity = value / 100 });
        }
    }
    public bool OverlayDrift {
        get => OverlayOptions.Drift;
        set => SetOverlayOptions(OverlayOptions with { Drift = value });
    }

    private void InitOverlayText() {
        OverlayPositions = [LanguageUtil.GetI18n("ScreenSaver_OverlayBottomLeft"), LanguageUtil.GetI18n("ScreenSaver_OverlayBottomRight"),
            LanguageUtil.GetI18n("ScreenSaver_OverlayTopLeft"), LanguageUtil.GetI18n("ScreenSaver_OverlayTopRight"), LanguageUtil.GetI18n("ScreenSaver_OverlayCenter")];
        OverlaySizes = [LanguageUtil.GetI18n("ScreenSaver_OverlaySmall"), LanguageUtil.GetI18n("ScreenSaver_OverlayMedium"), LanguageUtil.GetI18n("ScreenSaver_OverlayLarge")];
        TimeStyles = [LanguageUtil.GetI18n("ScreenSaver_SystemFormat"), LanguageUtil.GetI18n("ScreenSaver_Time24"), LanguageUtil.GetI18n("ScreenSaver_Time12")];
        DateStyles = [LanguageUtil.GetI18n("ScreenSaver_DateLong"), LanguageUtil.GetI18n("ScreenSaver_DateShort"), LanguageUtil.GetI18n("ScreenSaver_DateIso")];
        OnPropertyChanged(nameof(OverlayPositions));
        OnPropertyChanged(nameof(OverlaySizes));
        OnPropertyChanged(nameof(TimeStyles));
        OnPropertyChanged(nameof(DateStyles));
        RefreshOverlayProperties();
    }
    private void SetOverlayOptions(ScreenSaverOverlayOptions options) {
        options = options.Normalize();
        if (_isRefreshingLanguage || options == OverlayOptions) return;
        _userSettingsClient.Settings.ScreenSaverOverlay = options;
        RefreshOverlayProperties();
        UpdateSettingsConfigFile();
    }
    private void RefreshOverlayProperties() {
        OnPropertyChanged(nameof(ShowClock));
        OnPropertyChanged(nameof(ShowDate));
        OnPropertyChanged(nameof(ShowTitle));
        OnPropertyChanged(nameof(HasOverlayInformation));
        OnPropertyChanged(nameof(HasTimeInformation));
        OnPropertyChanged(nameof(OverlayPositionIndex));
        OnPropertyChanged(nameof(TitlePositionIndex));
        OnPropertyChanged(nameof(TimeStyleIndex));
        OnPropertyChanged(nameof(DateStyleIndex));
        OnPropertyChanged(nameof(OverlaySizeIndex));
        OnPropertyChanged(nameof(OverlayOpacityPercent));
        OnPropertyChanged(nameof(OverlayDrift));
    }
}
