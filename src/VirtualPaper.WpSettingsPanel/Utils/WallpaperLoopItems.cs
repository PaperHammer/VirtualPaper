using System;
using System.Collections.Generic;
using System.Linq;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Models.Mvvm;
using VirtualPaper.UIComponent.Utils;

namespace VirtualPaper.WpSettingsPanel.Utils;

public sealed class WallpaperLoopGroupListItem : ObservableObject {
    public WallpaperLoopGroupListItem(string id) { Id = id; }
    public string Id { get; }
    public string Name { get; private set; } = "";
    public string Summary { get; private set; } = "";
    public string FirstCover { get; private set; } = "";
    public string SecondCover { get; private set; } = "";
    public string ThirdCover { get; private set; } = "";
    public bool HasSecondCover => SecondCover.Length > 0;
    public bool HasThirdCover => ThirdCover.Length > 0;

    internal void Update(WallpaperLoopGroup group, IReadOnlyDictionary<string, WallpaperIndexEntry> entries, string summary) {
        if (Name != group.Name) { Name = group.Name; OnPropertyChanged(nameof(Name)); }
        if (Summary != summary) { Summary = summary; OnPropertyChanged(nameof(Summary)); }
        // Retain only three paths; recycled tiles must not pin the whole inventory or membership array.
        var covers = group.WallpaperUids.Select(uid => entries.TryGetValue(uid, out var entry) ? entry.ThumbnailPath : "")
            .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToArray();
        string first = covers.ElementAtOrDefault(0) ?? "", second = covers.ElementAtOrDefault(1) ?? "", third = covers.ElementAtOrDefault(2) ?? "";
        if (FirstCover != first) { FirstCover = first; OnPropertyChanged(nameof(FirstCover)); }
        if (SecondCover != second) { SecondCover = second; OnPropertyChanged(nameof(SecondCover)); OnPropertyChanged(nameof(HasSecondCover)); }
        if (ThirdCover != third) { ThirdCover = third; OnPropertyChanged(nameof(ThirdCover)); OnPropertyChanged(nameof(HasThirdCover)); }
    }
}

public sealed class WallpaperLoopWallpaperItem : ObservableObject {
    public WallpaperLoopWallpaperItem(string uid, WallpaperIndexEntry? entry) { Uid = uid; Entry = entry; }
    public string Uid { get; }
    public WallpaperIndexEntry? Entry { get; }
    public string DisplayName => Entry?.DisplayName ?? Uid;
    public string ThumbnailPath => Entry?.ThumbnailPath ?? "";
    public string Detail {
        get {
            if (Entry == null) return LanguageUtil.GetI18n("WallpaperLoop_Unavailable");
            string type = Entry.FType switch {
                FileType.FImage => LanguageUtil.GetI18n("WpLib_CardType_Image"),
                FileType.FGif => LanguageUtil.GetI18n("WpLib_CardType_Gif"),
                FileType.FVideo => LanguageUtil.GetI18n("WpLib_TypeFilter_Video"),
                FileType.FWebZip => LanguageUtil.GetI18n("WpLib_CardType_Web"),
                _ => ""
            };
            return string.IsNullOrWhiteSpace(Entry.Author) ? type : Entry.Author + (type.Length == 0 ? "" : " · " + type);
        }
    }
    public bool IsInGroup { get; private set; }
    public bool CanAdd => !IsInGroup;
    public bool IsEnabled => _enabled;
    public string StatusText => LanguageUtil.GetI18n(IsEnabled ? "WallpaperLoop_Enabled" : "WallpaperLoop_Disabled");
    public void SetMembership(bool inGroup, bool enabled) {
        bool membershipChanged = IsInGroup != inGroup;
        bool enabledChanged = _enabled != (inGroup && enabled);
        IsInGroup = inGroup;
        _enabled = inGroup && enabled;
        if (membershipChanged) {
            OnPropertyChanged(nameof(IsInGroup)); OnPropertyChanged(nameof(CanAdd));
        }
        if (enabledChanged) { OnPropertyChanged(nameof(IsEnabled)); OnPropertyChanged(nameof(StatusText)); }
    }
    private bool _enabled;
}
