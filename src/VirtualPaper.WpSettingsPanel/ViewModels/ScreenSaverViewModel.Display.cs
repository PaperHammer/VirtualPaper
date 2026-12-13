using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.UIComponent.Utils;

namespace VirtualPaper.WpSettingsPanel.ViewModels;

public sealed record ScreenSaverDisplayChoice(string DeviceId, string Name);

public partial class ScreenSaverViewModel {
    private ScreenSaverDisplayOptions DisplayOptions => _userSettingsClient.Settings.ScreenSaverDisplay ?? new();
    public List<string> DisplayModes { get; private set; } = [];
    public ObservableCollection<ScreenSaverDisplayChoice> DisplayChoices { get; } = [];
    public bool IsSelectedDisplay => DisplayOptions.Mode == ScreenSaverDisplayMode.Selected;
    public int DisplayModeIndex {
        get => (int)DisplayOptions.Mode;
        set {
            if (_isRefreshingLanguage || value is < 0 or > 1) return;
            SetDisplayOptions(DisplayOptions with { Mode = (ScreenSaverDisplayMode)value });
        }
    }
    public ScreenSaverDisplayChoice? SelectedDisplay {
        get => DisplayChoices.FirstOrDefault(choice => choice.DeviceId.Equals(DisplayOptions.MonitorDeviceId, StringComparison.OrdinalIgnoreCase));
        set {
            if (_isRefreshingLanguage || _refreshingDisplays || value == null) return;
            SetDisplayOptions(DisplayOptions with { MonitorDeviceId = value.DeviceId });
        }
    }
    internal void UpdateDisplayMonitors(IEnumerable<IMonitor> monitors) {
        _displayMonitors = monitors.Select(monitor => (monitor.DeviceId, monitor.Content)).ToArray();
        RefreshDisplayChoices();
    }
    private void InitDisplayText() {
        DisplayModes = [LanguageUtil.GetI18n("ScreenSaver_DisplayAll"), LanguageUtil.GetI18n("ScreenSaver_DisplaySelected")];
        OnPropertyChanged(nameof(DisplayModes));
        RefreshDisplayChoices();
        RefreshDisplayProperties();
    }
    private void RefreshDisplayChoices() {
        _refreshingDisplays = true;
        try {
            DisplayChoices.Clear();
            DisplayChoices.Add(new("", LanguageUtil.GetI18n("ScreenSaver_DisplayPrimary")));
            foreach (var (id, name) in _displayMonitors)
                if (!string.IsNullOrWhiteSpace(id)) DisplayChoices.Add(new(id, string.Format(LanguageUtil.GetI18n("ScreenSaver_DisplayMonitorFormat"), name)));
            if (!string.IsNullOrEmpty(DisplayOptions.MonitorDeviceId) && SelectedDisplay == null)
                DisplayChoices.Add(new(DisplayOptions.MonitorDeviceId, LanguageUtil.GetI18n("ScreenSaver_DisplayUnavailable")));
        }
        finally { _refreshingDisplays = false; }
        OnPropertyChanged(nameof(SelectedDisplay));
    }
    private void SetDisplayOptions(ScreenSaverDisplayOptions options) {
        options = options.Normalize();
        if (options == DisplayOptions) return;
        _userSettingsClient.Settings.ScreenSaverDisplay = options;
        RefreshDisplayProperties();
        UpdateSettingsConfigFile();
    }
    private void RefreshDisplayProperties() {
        OnPropertyChanged(nameof(DisplayModeIndex));
        OnPropertyChanged(nameof(IsSelectedDisplay));
        OnPropertyChanged(nameof(SelectedDisplay));
    }
    private (string Id, string Name)[] _displayMonitors = [];
    private bool _refreshingDisplays;
}
