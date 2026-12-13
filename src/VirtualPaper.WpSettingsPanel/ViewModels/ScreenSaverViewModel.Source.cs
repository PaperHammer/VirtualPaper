using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.UIComponent.Utils;

namespace VirtualPaper.WpSettingsPanel.ViewModels;

public partial class ScreenSaverViewModel {
    private ScreenSaverSourceOptions SourceOptions => _userSettingsClient.Settings.ScreenSaverSource ?? new();
    public List<string> SourceNames { get; private set; } = [];
    public List<string> SourceIntervalUnits { get; private set; } = [];
    public ObservableCollection<WallpaperLoopGroup> SourceGroups { get; } = [];
    public int SourceIndex {
        get => (int)SourceOptions.Source;
        set {
            if (_isRefreshingLanguage || value is < 0 or > 2 || value == SourceIndex) return;
            SetSourceOptions(SourceOptions with { Source = (ScreenSaverSource)value });
        }
    }
    public bool IsWallpaperSource => SourceOptions.Source == ScreenSaverSource.Wallpaper;
    public bool IsGroupSource => SourceOptions.Source == ScreenSaverSource.Group;
    public WallpaperLoopGroup? SelectedSourceGroup {
        get => SourceGroups.FirstOrDefault(group => group.Id.Equals(SourceOptions.GroupId, StringComparison.OrdinalIgnoreCase));
        set {
            if (value == null || value.Id.Equals(SourceOptions.GroupId, StringComparison.OrdinalIgnoreCase)) return;
            SetSourceOptions(SourceOptions with { GroupId = value.Id });
        }
    }
    public string SourceWallpaperName => string.IsNullOrEmpty(SourceOptions.WallpaperUid)
        ? LanguageUtil.GetI18n("ScreenSaver_ChooseWallpaper") : _sourceWallpaperName ?? SourceOptions.WallpaperUid;
    internal string SourceWallpaperUid => SourceOptions.WallpaperUid;
    public double SourceIntervalValue {
        get => SourceOptions.IntervalSeconds / SourceUnitSeconds;
        set { if (double.IsFinite(value)) SetSourceOptions(SourceOptions with { IntervalSeconds = (int)Math.Clamp(Math.Round(value), 1, 86400 / SourceUnitSeconds) * SourceUnitSeconds }); }
    }
    public int SourceIntervalMaximum => 86400 / SourceUnitSeconds;
    public int SourceIntervalUnitIndex {
        get => _sourceIntervalUnit;
        set {
            if (_isRefreshingLanguage || value is < 0 or > 2 || value == _sourceIntervalUnit) return;
            int number = (int)SourceIntervalValue;
            _sourceIntervalUnit = value;
            SourceIntervalValue = number;
            RefreshSourceProperties();
        }
    }
    public bool SourceRandom {
        get => SourceOptions.Random;
        set { if (value != SourceRandom) SetSourceOptions(SourceOptions with { Random = value }); }
    }
    internal void UpdateSourceGroups(IEnumerable<WallpaperLoopGroup> groups) {
        SourceGroups.Clear();
        foreach (var group in groups) SourceGroups.Add(group);
        OnPropertyChanged(nameof(SelectedSourceGroup));
    }
    internal void SetSourceWallpaper(string uid, string name) {
        _sourceWallpaperName = name;
        SetSourceOptions(SourceOptions with { WallpaperUid = uid });
    }
    internal void UpdateSourceWallpaperName(string? name) {
        _sourceWallpaperName = name;
        OnPropertyChanged(nameof(SourceWallpaperName));
    }
    private void InitSourceText() {
        SourceNames = [LanguageUtil.GetI18n("ScreenSaver_SourceDesktop"), LanguageUtil.GetI18n("ScreenSaver_SourceWallpaper"), LanguageUtil.GetI18n("ScreenSaver_SourceGroup")];
        SourceIntervalUnits = [LanguageUtil.GetI18n("WallpaperLoop_Seconds"), LanguageUtil.GetI18n("WallpaperLoop_Minutes"), LanguageUtil.GetI18n("WallpaperLoop_Hours")];
        OnPropertyChanged(nameof(SourceNames)); OnPropertyChanged(nameof(SourceIntervalUnits));
        RefreshSourceProperties();
        InitDisplayText();
    }
    private void SetSourceOptions(ScreenSaverSourceOptions options) {
        options = options.Normalize();
        if (options == SourceOptions) return;
        _userSettingsClient.Settings.ScreenSaverSource = options;
        RefreshSourceProperties();
        UpdateSettingsConfigFile();
    }
    private void RefreshSourceProperties() {
        foreach (string name in new[] { nameof(SourceIndex), nameof(IsWallpaperSource), nameof(IsGroupSource), nameof(SelectedSourceGroup),
            nameof(SourceWallpaperName), nameof(SourceIntervalValue), nameof(SourceIntervalUnitIndex), nameof(SourceIntervalMaximum), nameof(SourceRandom) }) OnPropertyChanged(name);
    }
    private int SourceUnitSeconds => _sourceIntervalUnit == 2 ? 3600 : _sourceIntervalUnit == 1 ? 60 : 1;
    private int _sourceIntervalUnit = 1;
    private string? _sourceWallpaperName;
}
