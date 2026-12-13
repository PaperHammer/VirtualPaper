using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.WpSettingsPanel.Utils;

namespace VirtualPaper.WpSettingsPanel.Views;

public sealed partial class WallpaperLoopAddPicker : UserControl, IDisposable {
    internal WallpaperLoopAddPicker(WallpaperLoopQuery query, WallpaperLoopGroup group, bool singleSelection = false) {
        _query = query; _group = group;
        _singleSelection = singleSelection;
        InitializeComponent();
        if (singleSelection) Wallpapers.SelectionMode = ListViewSelectionMode.Single;
        Wallpapers.ItemsSource = _items;
        _searchTimer = DispatcherQueue.CreateTimer();
        _searchTimer.Interval = TimeSpan.FromMilliseconds(150);
        _searchTimer.IsRepeating = false;
        _searchTimer.Tick += Search_Tick;
        _selectedCountFormat = LanguageUtil.GetI18n("WpLib_SelectedCount");
        UpdateActions();
    }

    internal string[] SelectedWallpaperUids { get; private set; } = [];
    internal string? SelectedWallpaperName { get; private set; }
    internal bool CanAdd => !_closed && !_loading && _selected.Count > 0;
    internal event EventHandler? CanAddChanged;
    internal bool Confirmed { get; private set; }
    internal event EventHandler? Completed;

    private async void Picker_Loaded(object sender, RoutedEventArgs args) {
        if (_closed || _opened) return;
        _opened = true;
        LanguageUtil.LanguageUpdated += Language_Updated;
        Search.Focus(FocusState.Programmatic);
        await RefreshAsync();
    }

    private async Task RefreshAsync() {
        if (_closed || _query is not { } query || _group is not { } group) return;
        _refresh?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _refresh = cancellation;
        var token = cancellation.Token;
        int version = ++_version;
        string keyword = Search.Text;
        bool favorites = Favorites.IsChecked == true;
        _loading = true;
        UpdateActions();
        try {
            var matches = await Task.Run(() => query.SearchAvailable(group, keyword, favorites, token), token);
            token.ThrowIfCancellationRequested();
            _matches = matches;
            _restoringSelection = true;
            try {
                _visible.Clear(); _items.Clear();
                _scroll?.ChangeView(null, 0, null, disableAnimation: true);
            }
            finally { _restoringSelection = false; }
            await AppendPageAsync(version, token);
            token.ThrowIfCancellationRequested();
            if (_closed || version != _version) return;
            Notice.IsOpen = false;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) {
            ArcLog.GetLogger<WallpaperLoopAddPicker>().Error(ex);
            if (!_closed) { Notice.Message = LanguageUtil.GetI18n("WallpaperLoop_RefreshError"); Notice.IsOpen = true; }
        }
        finally {
            if (ReferenceEquals(_refresh, cancellation)) {
                _refresh = null; _loading = false;
                if (!_closed && version == _version) { UpdateActions(); QueueMore(); }
            }
        }
    }

    private async Task AppendPageAsync(int version, CancellationToken token = default) {
        int end = Math.Min(_items.Count + 30, _matches.Count);
        while (_items.Count < end) {
            // Give input/rendering priority between small batches, including the first page.
            var turn = new TaskCompletionSource();
            if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => turn.TrySetResult())) return;
            await turn.Task;
            token.ThrowIfCancellationRequested();
            if (_closed || version != _version) return;
            int batchEnd = Math.Min(_items.Count + 6, end);
            bool previous = _restoringSelection;
            _restoringSelection = true;
            try {
                for (int i = _items.Count; i < batchEnd; i++) {
                    var entry = _matches[i];
                    _visible.Add(entry.Uid); _items.Add(entry);
                    if (_selected.ContainsKey(entry.Uid) && !Wallpapers.SelectedItems.Contains(entry)) Wallpapers.SelectedItems.Add(entry);
                }
            }
            finally { _restoringSelection = previous; }
        }
    }

    private void Wallpapers_SelectionChanged(object sender, SelectionChangedEventArgs args) {
        if (_closed || _loading || _restoringSelection) return;
        if (_singleSelection && args.AddedItems.Count > 0) _selected.Clear();
        var current = Wallpapers.SelectedItems.OfType<WallpaperIndexEntry>().Select(entry => entry.Uid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in args.AddedItems.Concat(args.RemovedItems).OfType<WallpaperIndexEntry>().DistinctBy(entry => entry.Uid, StringComparer.OrdinalIgnoreCase)) {
            if (!_visible.Contains(entry.Uid)) continue;
            if (current.Contains(entry.Uid)) _selected[entry.Uid] = entry;
            else _selected.Remove(entry.Uid);
        }
        UpdateSelection();
    }

    internal void Confirm() {
        if (!CanAdd) return;
        SelectedWallpaperName = _singleSelection ? _selected.Values.FirstOrDefault()?.DisplayName : null;
        SelectedWallpaperUids = _selected.Values.OrderBy(entry => entry.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.Uid, StringComparer.OrdinalIgnoreCase).Select(entry => entry.Uid).ToArray();
        Confirmed = true;
        Completed?.Invoke(this, EventArgs.Empty);
    }

    internal void Cancel() { if (!_closed) Completed?.Invoke(this, EventArgs.Empty); }
    private void Picker_KeyDown(object sender, KeyRoutedEventArgs args) {
        if (args.Key != Windows.System.VirtualKey.Escape) return;
        args.Handled = true;
        Cancel();
    }

    private void UpdateActions() {
        if (_closed) return;
        Wallpapers.IsEnabled = !_loading;
        Progress.IsActive = _loading;
        Empty.Visibility = !_loading && _matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelection();
    }

    private void UpdateSelection() {
        if (_closed) return;
        SelectedCount.Text = string.Format(_selectedCountFormat, _selected.Count);
        bool canAdd = CanAdd;
        if (canAdd == _lastCanAdd) return;
        _lastCanAdd = canAdd;
        CanAddChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Search_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) {
        if (_closed || args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        _searchTimer.Stop(); _searchTimer.Start();
    }
    private async void Search_Tick(DispatcherQueueTimer sender, object args) => await RefreshAsync();
    private async void Favorites_Changed(object sender, RoutedEventArgs args) {
        if (_closed || !_opened) return;
        _searchTimer.Stop(); await RefreshAsync();
    }
    private async void Language_Updated(object? sender, EventArgs args) {
        _selectedCountFormat = LanguageUtil.GetI18n("WpLib_SelectedCount");
        await RefreshAsync();
    }

    private void Wallpapers_Loaded(object sender, RoutedEventArgs args) {
        if (_closed) return;
        if (_scroll != null) _scroll.ViewChanged -= Scroll_Changed;
        Wallpapers.ApplyTemplate();
        _scroll = FindScrollViewer(Wallpapers);
        if (_scroll != null) _scroll.ViewChanged += Scroll_Changed;
        UpdateCardSize();
        QueueMore();
    }
    private void Wallpapers_SizeChanged(object sender, SizeChangedEventArgs args) { UpdateCardSize(); QueueMore(); }
    private void UpdateCardSize() {
        if (_closed || Wallpapers.ItemsPanelRoot is not ItemsWrapGrid panel) return;
        double width = Wallpapers.ActualWidth - Wallpapers.Padding.Left - Wallpapers.Padding.Right;
        if (width <= 0) return;
        int columns = Math.Max(1, (int)(width / 176));
        double itemWidth = Math.Floor(width / columns);
        if (panel.ItemWidth == itemWidth) return;
        panel.ItemWidth = itemWidth;
        panel.ItemHeight = Math.Round((itemWidth - 8) * 9 / 16) + 44;
    }
    private void Scroll_Changed(object? sender, ScrollViewerViewChangedEventArgs args) => QueueMore();
    private void QueueMore() {
        if (_closed || _loading || _paging || _moreQueued || _items.Count >= _matches.Count) return;
        _moreQueued = true;
        Wallpapers.LayoutUpdated += MoreAfterLayout;
    }
    private async void MoreAfterLayout(object? sender, object args) {
        Wallpapers.LayoutUpdated -= MoreAfterLayout;
        _moreQueued = false;
        if (_closed || _loading || _scroll is not { ViewportHeight: > 0 } scroll || scroll.ScrollableHeight - scroll.VerticalOffset > 200) return;
        int version = _version;
        _paging = true;
        try {
            // AppendPageAsync leaves this native layout callback before changing items.
            if (!_closed && !_loading && version == _version) await AppendPageAsync(version);
        }
        finally { _paging = false; QueueMore(); }
    }
    private static ScrollViewer? FindScrollViewer(DependencyObject root) {
        if (root is ScrollViewer scroll) return scroll;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) {
            var child = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (child != null) return child;
        }
        return null;
    }
    private void Thumbnail_Failed(object sender, ExceptionRoutedEventArgs args) {
        if (!_closed && sender is Image image) WallpaperSourceThumbnailConverter.ShowPlaceholder(image);
    }

    private void Picker_Unloaded(object sender, RoutedEventArgs args) => Dispose();
    public void Dispose() {
        if (_closed) return;
        _closed = true; _version++;
        Completed = null; CanAddChanged = null;
        _refresh?.Cancel();
        _searchTimer.Stop(); _searchTimer.Tick -= Search_Tick;
        LanguageUtil.LanguageUpdated -= Language_Updated;
        Wallpapers.LayoutUpdated -= MoreAfterLayout;
        if (_scroll != null) _scroll.ViewChanged -= Scroll_Changed;
        _scroll = null; _query = null; _group = null;
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => {
            Wallpapers.ItemsSource = null;
            _items.Clear(); _selected.Clear(); _visible.Clear(); _matches = [];
        })) Wallpapers.ItemsSource = null;
    }

    private WallpaperLoopQuery? _query;
    private WallpaperLoopGroup? _group;
    private readonly ObservableCollection<WallpaperIndexEntry> _items = [];
    private readonly Dictionary<string, WallpaperIndexEntry> _selected = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _visible = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<WallpaperIndexEntry> _matches = [];
    private readonly DispatcherQueueTimer _searchTimer;
    private CancellationTokenSource? _refresh;
    private ScrollViewer? _scroll;
    private string _selectedCountFormat = "";
    private int _version;
    private bool _closed, _opened, _loading, _restoringSelection, _moreQueued, _paging, _lastCanAdd;
    private readonly bool _singleSelection;
}
