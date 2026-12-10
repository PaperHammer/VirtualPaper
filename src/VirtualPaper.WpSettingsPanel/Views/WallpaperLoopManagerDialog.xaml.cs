using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.UIComponent.Dialogs;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.WpSettingsPanel.Utils;
using VirtualPaper.WpSettingsPanel.Utils.Interfaces;

namespace VirtualPaper.WpSettingsPanel.Views;

public sealed partial class WallpaperLoopManagerDialog : ArcContentDialog {
    public WallpaperLoopManagerDialog(IWallpaperIndexService index, Func<CancellationToken, Task>? groupsChanged = null)
        : this(index, new WallpaperLoopStore(), groupsChanged) { }

    internal WallpaperLoopManagerDialog(IWallpaperIndexService index, WallpaperLoopStore store, Func<CancellationToken, Task>? groupsChanged = null) {
        _index = index;
        _editor = new(store, groupsChanged);
        InitializeComponent();
        _searchTimer = DispatcherQueue.CreateTimer();
        _searchTimer.Interval = TimeSpan.FromMilliseconds(150);
        _searchTimer.IsRepeating = false;
        _searchTimer.Tick += Search_Tick;
        GroupList.ItemsSource = _groups;
        WallpaperList.ItemsSource = _rows;
        _updating = false;
        UpdateActions();
    }

    protected override void OnApplyTemplate() {
        base.OnApplyTemplate();
        // This dialog owns two scrollable lists. A vertically scrolling outer host would
        // measure them at their full content height and defeat viewport-based loading.
        if (GetTemplateChild("ContentScrollViewer") is ScrollViewer bodyScroll) {
            bodyScroll.VerticalScrollMode = ScrollMode.Disabled;
            bodyScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            bodyScroll.VerticalContentAlignment = VerticalAlignment.Stretch;
        }
        foreach (string name in new[] { "PrimaryButton", "CloseButton" })
            if (GetTemplateChild(name) is Button button) button.MinWidth = 120;
        UpdateActions();
    }

    private static string T(string key) => LanguageUtil.GetI18n(key);
    private static string Format(string key, params object[] values) => string.Format(T(key), values);

    internal WallpaperLoopAddPicker? ActivePicker { get; private set; }
    private bool IsPicking => _openingPicker || ActivePicker != null;

    private async void Dialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args) {
        LanguageUtil.LanguageUpdated += Language_Updated;
        _busy = true;
        LoadProgress.IsActive = true;
        UpdateActions();
        try {
            var index = _index;
            var token = _lifetime.Token;
            await index.Initialized.Task.WaitAsync(token);
            var snapshot = await System.Threading.Tasks.Task.Run(() => {
                token.ThrowIfCancellationRequested();
                var entries = index.Query(0, int.MaxValue).Where(entry => { token.ThrowIfCancellationRequested(); return !string.IsNullOrWhiteSpace(entry.Uid); })
                    .DistinctBy(entry => entry.Uid, StringComparer.OrdinalIgnoreCase).ToArray();
                return (Lookup: entries.ToDictionary(entry => entry.Uid, StringComparer.OrdinalIgnoreCase),
                    Query: new WallpaperLoopQuery(entries, uid => { token.ThrowIfCancellationRequested(); return index.GetOrganization(uid).Favorite; }));
            }, token);
            if (_closed) return;
            _entries = snapshot.Lookup;
            _query = snapshot.Query;
            await _editor.LoadAsync(_lifetime.Token);
            if (_closed) return;
            _loaded = true;
            RefreshGroups(); await RefreshSelectedAsync();
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) { ShowError(ex, "WallpaperLoop_LoadError"); }
        finally {
            if (!_closed) { _busy = false; LoadProgress.IsActive = false; UpdateActions(); QueueMoreRows(); }
        }
    }

    private void RefreshGroups() {
        bool previous = _updating;
        _updating = true;
        try {
            var wanted = _editor.Groups.Select(group => group.Id).ToHashSet();
            for (int index = _groups.Count - 1; index >= 0; index--)
                if (!wanted.Contains(_groups[index].Id)) _groups.RemoveAt(index);
            for (int index = 0; index < _editor.Groups.Count; index++) {
                var group = _editor.Groups[index];
                if (index >= _groups.Count || _groups[index].Id != group.Id)
                    _groups.Insert(index, new WallpaperLoopGroupListItem(group.Id));
                _groups[index].Update(group, _entries, Format("WallpaperLoop_GroupCount", group.WallpaperUids.Length));
            }
            var selected = _groups.FirstOrDefault(row => row.Id == _editor.Selected?.Id);
            if (!ReferenceEquals(GroupList.SelectedItem, selected)) GroupList.SelectedItem = selected;
        }
        finally { _updating = previous; }
    }

    private Task RefreshSelectedAsync(bool resetRows = true) {
        bool previous = _updating;
        _updating = true;
        try {
            var group = _editor.Selected;
            if (group != null) {
                GroupName.Text = group.Name;
            }
        }
        finally { _updating = previous; }
        return RefreshRowsAsync(reset: resetRows);
    }

    private async void Group_Changed(object sender, SelectionChangedEventArgs args) {
        if (_closed || IsPicking || _updating || _busy || !_loaded) return;
        _editor.Select((GroupList.SelectedItem as WallpaperLoopGroupListItem)?.Id);
        DeleteGroupFlyout.Hide();
        await RefreshSelectedAsync();
    }

    private async void NewGroup_Click(object sender, RoutedEventArgs args) {
        if (_closed || IsPicking || _busy || !_loaded) return;
        var created = _editor.NewGroup(T("WallpaperLoop_NewGroup"));
        RefreshGroups(); await RefreshSelectedAsync();
        if (_closed || _editor.Selected?.Id != created.Id) return;
        GroupList.ScrollIntoView(GroupList.SelectedItem);
        GroupName.Focus(FocusState.Programmatic); GroupName.SelectAll();
    }

    private void Settings_Changed(object sender, RoutedEventArgs args) {
        if (_closed || IsPicking || _updating || _busy || !_loaded || _editor.Selected == null) return;
        if (_editor.Update(GroupName.Text)) RefreshGroups();
        UpdateActions();
    }

    private void DeleteGroupFlyout_Opening(object sender, object args) => _deleteGroupId = _editor.Selected?.Id;

    private async void ConfirmDelete_Click(object sender, RoutedEventArgs args) {
        DeleteGroupFlyout.Hide();
        if (_closed || IsPicking || _busy || _editor.Selected?.Id != _deleteGroupId) return;
        _editor.DeleteSelected();
        RefreshGroups(); await RefreshSelectedAsync();
    }

    private async Task RefreshRowsAsync(bool reset = false, string? movedUid = null) {
        if (_closed || IsPicking || _query is not { } query) return;
        _pendingSearch = false;
        _searchTimer.Stop();
        CloseMemberMenu();
        _rowRefresh?.Cancel();
        _listVersion++;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _rowRefresh = cancellation;
        var token = cancellation.Token;
        var group = _editor.Selected;
        string keyword = SourceSearch.Text;
        bool favoritesOnly = FavoritesOnly.IsChecked == true;
        _refreshing = true;
        _resettingRows = reset;
        try {
            // Let input events and x:Bind finish before changing the list or its controls.
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            UpdateActions();
            var result = await Task.Run(() => group == null ? Array.Empty<string>()
                : query.Search(group, keyword, favoritesOnly, token), token);
            token.ThrowIfCancellationRequested();
            _filteredUids = result;
            await ApplyRowsAsync(group, reset, movedUid, token);
            token.ThrowIfCancellationRequested();
            RefreshGroups();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { ShowError(ex, "WallpaperLoop_RefreshError"); }
        finally {
            if (ReferenceEquals(_rowRefresh, cancellation)) {
                _rowRefresh = null;
                _refreshing = false;
                _resettingRows = false;
                if (!_closed) { UpdateActions(); QueueMoreRows(); }
            }
        }
    }

    private async Task ApplyRowsAsync(WallpaperLoopGroup? group, bool reset, string? movedUid, CancellationToken token) {
        int count = Math.Min(reset ? PageSize : Math.Max(PageSize, _rows.Count), _filteredUids.Count);
        var wanted = _filteredUids.Take(count).ToArray();
        var wantedSet = wanted.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existing = reset ? new Dictionary<string, WallpaperLoopWallpaperItem>(StringComparer.OrdinalIgnoreCase)
            : _rows.ToDictionary(row => row.Uid, StringComparer.OrdinalIgnoreCase);
        var members = group?.WallpaperUids.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var disabled = group?.DisabledWallpaperUids.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        bool previous = _updating;
        _updating = true;
        try {
            if (reset) {
                _rows.Clear();
                _wallpaperScrollViewer?.ChangeView(null, 0, null, disableAnimation: true);
            }
            for (int index = _rows.Count - 1; index >= 0; index--)
                if (!wantedSet.Contains(_rows[index].Uid)) _rows.RemoveAt(index);
            // Move the changed row once; other retained rows normally remain in their existing order.
            if (movedUid != null && existing.TryGetValue(movedUid, out var moved)) {
                int from = _rows.IndexOf(moved);
                int to = Array.FindIndex(wanted, uid => uid.Equals(movedUid, StringComparison.OrdinalIgnoreCase));
                if (from >= 0 && to >= 0 && to < _rows.Count && from != to) _rows.Move(from, to);
            }
        }
        finally { _updating = previous; }
        // Materialize a few rows per UI turn; long visited lists must not monopolize the dispatcher.
        for (int start = 0; start < wanted.Length; start += 16) {
            token.ThrowIfCancellationRequested();
            // A switch may change while a non-reset refresh yields to input.
            if (!ReferenceEquals(group, _editor.Selected)) {
                group = _editor.Selected;
                disabled = group?.DisabledWallpaperUids.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
            }
            previous = _updating;
            _updating = true;
            try {
                for (int index = start; index < Math.Min(start + 16, wanted.Length); index++) {
                    string uid = wanted[index];
                    var row = existing.GetValueOrDefault(uid) ?? new WallpaperLoopWallpaperItem(uid, _entries.GetValueOrDefault(uid));
                    row.SetMembership(members.Contains(uid), !disabled.Contains(uid));
                    if (index < _rows.Count && ReferenceEquals(_rows[index], row)) continue;
                    int current = _rows.IndexOf(row);
                    if (current >= 0) _rows.Move(current, index);
                    else _rows.Insert(index, row);
                }
            }
            finally { _updating = previous; }
            if (start + 16 < wanted.Length) await Task.Yield();
        }
    }

    private async Task AppendRowsAsync() {
        var group = _editor.Selected;
        if (_closed || IsPicking || _busy || _refreshing || _paging || group == null || _rows.Count >= _filteredUids.Count) return;
        int version = _listVersion;
        var source = _filteredUids;
        int end = Math.Min(_rows.Count + PageSize, source.Count);
        _paging = true;
        UpdateActions();
        try {
            var members = group.WallpaperUids.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var disabled = group.DisabledWallpaperUids.ToHashSet(StringComparer.OrdinalIgnoreCase);
            while (_rows.Count < end) {
                // Leave layout/scroll callbacks before mutating their observable collection.
                await Task.Yield();
                if (_closed || IsPicking || _refreshing || version != _listVersion) return;
                int batchEnd = Math.Min(_rows.Count + 16, end);
                bool previous = _updating;
                _updating = true;
                try {
                    for (int index = _rows.Count; index < batchEnd; index++) {
                        string uid = source[index];
                        var row = new WallpaperLoopWallpaperItem(uid, _entries.GetValueOrDefault(uid));
                        row.SetMembership(members.Contains(uid), !disabled.Contains(uid));
                        _rows.Add(row);
                    }
                }
                finally { _updating = previous; }
            }
        }
        catch (Exception ex) { ShowError(ex, "WallpaperLoop_RefreshError"); }
        finally {
            _paging = false;
            if (!_closed) { UpdateActions(); QueueMoreRows(); }
        }
    }

    private void WallpaperList_Loaded(object sender, RoutedEventArgs args) {
        if (_wallpaperScrollViewer != null) _wallpaperScrollViewer.ViewChanged -= WallpaperScroll_ViewChanged;
        WallpaperList.ApplyTemplate();
        _wallpaperScrollViewer = FindScrollViewer(WallpaperList);
        if (_wallpaperScrollViewer != null) _wallpaperScrollViewer.ViewChanged += WallpaperScroll_ViewChanged;
        QueueMoreRows();
    }

    private void WallpaperList_SizeChanged(object sender, SizeChangedEventArgs args) => QueueMoreRows();
    private void WallpaperScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs args) => QueueMoreRows();

    private void QueueMoreRows() {
        if (_closed || IsPicking || !_loaded || _busy || _refreshing || _paging || _moreQueued || _rows.Count >= _filteredUids.Count) return;
        _moreQueued = true;
        // Match the library: inspect scroll distance only after the appended page is measured.
        WallpaperList.LayoutUpdated += LoadMoreAfterLayout;
    }

    private async void LoadMoreAfterLayout(object? sender, object args) {
        WallpaperList.LayoutUpdated -= LoadMoreAfterLayout;
        _moreQueued = false;
        if (_closed || _wallpaperScrollViewer is not { ViewportHeight: > 0 } scrollViewer) return;
        if (scrollViewer.ScrollableHeight - scrollViewer.VerticalOffset <= 200) await AppendRowsAsync();
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root) {
        if (root is ScrollViewer scrollViewer) return scrollViewer;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++) {
            var child = FindScrollViewer(VisualTreeHelper.GetChild(root, index));
            if (child != null) return child;
        }
        return null;
    }

    private void SourceSearch_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) {
        if (_closed || args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        _pendingSearch = true;
        _searchTimer.Stop(); _searchTimer.Start();
    }
    private async void Search_Tick(DispatcherQueueTimer sender, object args) => await RefreshRowsAsync(reset: true);
    private async void Favorites_Changed(object sender, RoutedEventArgs args) {
        if (_closed || _updating) return;
        _searchTimer.Stop(); await RefreshRowsAsync(reset: true);
    }

    private void AddWallpapers_Click(object sender, RoutedEventArgs args) {
        if (_closed || IsPicking || _busy || _refreshing || _paging || !_loaded
            || _editor.Selected is not { } group || _query == null) return;
        // TextChanged 可能仍在队列中，切入选择页前先保留输入框里的最新名称
        _editor.Update(GroupName.Text);
        group = _editor.Selected!;
        _searchTimer.Stop();
        CloseMemberMenu();
        DeleteGroupFlyout.Hide(); DiscardFlyout.Hide();
        var query = _query;
        int request = ++_pickerRequestVersion;
        _openingPicker = true;
        ManagerContent.IsEnabled = false;
        ManagerContent.Opacity = 0;
        PickerOverlay.Visibility = Visibility.Visible;
        PickerLoadProgress.IsActive = true;
        UpdateDialogCommands();
        // Let input/rendering show the loading surface before cold XAML/template creation.
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => OpenPicker(query, group, request))) {
            ClosePicker(); UpdateActions();
        }
    }

    private void OpenPicker(WallpaperLoopQuery query, WallpaperLoopGroup group, int request) {
        if (_closed || !_openingPicker || request != _pickerRequestVersion) return;
        try {
            var picker = new WallpaperLoopAddPicker(query, group);
            ActivePicker = picker;
            _openingPicker = false;
            picker.Completed += Picker_Completed;
            picker.CanAddChanged += Picker_CanAddChanged;
            PickerHost.Content = picker;
            PickerLoadProgress.IsActive = false;
            UpdateDialogCommands();
        }
        catch (Exception ex) {
            ClosePicker(); UpdateActions();
            ShowError(ex, "WallpaperLoop_LoadError");
        }
    }

    private async void Picker_Completed(object? sender, EventArgs args) {
        if (sender is not WallpaperLoopAddPicker picker || !ReferenceEquals(ActivePicker, picker)) return;
        bool confirmed = picker.Confirmed;
        var uids = picker.SelectedWallpaperUids;
        ClosePicker();
        if (_closed) return;
        if (confirmed && _editor.AddWallpapers(uids) > 0) await RefreshRowsAsync();
        else UpdateActions();
        AddWallpapersButton.Focus(FocusState.Programmatic);
        QueueMoreRows();
    }

    private void Picker_CanAddChanged(object? sender, EventArgs args) {
        // Selection changes only affect the native Add command, not the hidden manager.
        if (!_closed && ActivePicker is { } picker && ReferenceEquals(sender, picker)) IsPrimaryButtonEnabled = picker.CanAdd;
    }

    private void ClosePicker() {
        _pickerRequestVersion++;
        _openingPicker = false;
        var picker = ActivePicker;
        ActivePicker = null;
        if (picker != null) {
            picker.Completed -= Picker_Completed;
            picker.CanAddChanged -= Picker_CanAddChanged;
            picker.Dispose();
        }
        PickerHost.Content = null;
        PickerLoadProgress.IsActive = false;
        PickerOverlay.Visibility = Visibility.Collapsed;
        ManagerContent.IsEnabled = true;
        ManagerContent.Opacity = 1;
        if (_pendingSearch && !_closed) _searchTimer.Start();
    }

    private void Enabled_Changed(object sender, RoutedEventArgs args) {
        if (_closed || IsPicking || _updating || _busy || _resettingRows
            || sender is not ToggleButton { Tag: WallpaperLoopWallpaperItem row } toggle || !row.IsInGroup) return;
        // x:Bind can update IsChecked before Tag when a container is recycled. Ignore
        // that old row and model-to-control notifications; only accept its own changed value.
        if (!IsCurrentRow(toggle, row) || toggle.IsChecked == row.IsEnabled) return;
        if (!_editor.SetWallpaperEnabled(row.Uid, toggle.IsChecked == true)) return;
        row.SetMembership(true, toggle.IsChecked == true);
        // Enabled state does not affect search or ordering; keep the same row in place.
        UpdateActions();
    }

    private static bool IsCurrentRow(FrameworkElement control, WallpaperLoopWallpaperItem row) {
        DependencyObject? parent = control;
        while (parent != null && parent is not ListViewItem) parent = VisualTreeHelper.GetParent(parent);
        return parent is ListViewItem container && ReferenceEquals(container.Content, row);
    }

    private void MemberMenu_Click(object sender, RoutedEventArgs args) {
        if (_closed || IsPicking || _busy || _resettingRows || _editor.Selected is not { } group || sender is not Button { Tag: WallpaperLoopWallpaperItem row } button) return;
        string groupId = group.Id, uid = row.Uid;
        int index = Array.FindIndex(group.WallpaperUids, member => member.Equals(uid, StringComparison.OrdinalIgnoreCase));
        int count = group.WallpaperUids.Length;
        if (index < 0) return;
        CloseMemberMenu();
        var menu = new MenuFlyout();
        var up = new MenuFlyoutItem { Text = T("WallpaperLoop_MoveUp"), IsEnabled = index > 0 };
        var down = new MenuFlyoutItem { Text = T("WallpaperLoop_MoveDown"), IsEnabled = index < count - 1 };
        var remove = new MenuFlyoutItem { Text = T("WallpaperLoop_Remove") };
        up.Click += async (_, _) => { if (CanAct(groupId)) await MoveMemberAsync(uid, -1); };
        down.Click += async (_, _) => { if (CanAct(groupId)) await MoveMemberAsync(uid, 1); };
        remove.Click += async (_, _) => {
            if (!CanAct(groupId) || !_editor.RemoveWallpaper(uid)) return;
            await RefreshRowsAsync(movedUid: uid);
        };
        menu.Items.Add(up); menu.Items.Add(down); menu.Items.Add(new MenuFlyoutSeparator()); menu.Items.Add(remove);
        _memberMenu = menu;
        menu.ShowAt(button);
    }

    private void CloseMemberMenu() {
        var menu = _memberMenu;
        _memberMenu = null;
        if (menu == null) return;
        menu.Hide();
    }

    private bool CanAct(string groupId) => !_closed && !IsPicking && !_busy && !_resettingRows && _editor.Selected?.Id == groupId;
    private async Task MoveMemberAsync(string uid, int direction) {
        if (!_editor.MoveWallpaper(uid, direction)) return;
        await RefreshRowsAsync(movedUid: uid);
    }

    private async void Save_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args) {
        args.Cancel = true;
        if (IsPicking) { ActivePicker?.Confirm(); return; }
        if (_busy || _refreshing || !_loaded) return;
        _editor.Update(GroupName.Text);
        if (!_editor.CanSave) return;
        DiscardFlyout.Hide();
        var deferral = args.GetDeferral();
        _writing = _busy = true;
        LoadProgress.IsActive = true;
        UpdateActions();
        try {
            await _editor.SaveAsync(_lifetime.Token);
            if (_closed) return;
            Notice.IsOpen = false;
            RefreshGroups(); UpdateActions();
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) { ShowError(ex, "WallpaperLoop_SaveError"); }
        finally {
            _writing = _busy = false;
            if (!_closed) { LoadProgress.IsActive = false; UpdateActions(); }
            deferral.Complete();
        }
    }

    private void UpdateActions() {
        if (_closed || GroupName == null) return;
        bool selected = _editor.Selected != null;
        NewGroupButton.IsEnabled = GroupList.IsEnabled = _loaded && !_busy;
        DeleteGroupButton.IsEnabled = selected && _loaded && !_busy;
        GroupName.IsEnabled
            = SourceSearch.IsEnabled = FavoritesOnly.IsEnabled = CreateFirstButton.IsEnabled = _loaded && !_busy;
        WallpaperList.IsEnabled = _loaded && !_busy && !_resettingRows;
        RowProgress.IsActive = (_refreshing || _paging) && !_busy;
        NoGroupsPanel.Visibility = !selected && _loaded ? Visibility.Visible : Visibility.Collapsed;
        Workspace.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        SourceEmpty.Visibility = selected && _filteredUids.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SourceEmpty.Text = T(_editor.Selected?.WallpaperUids.Length == 0 ? "WallpaperLoop_EmptyGroup" : "WallpaperLoop_NoMatches");
        AddWallpapersButton.IsEnabled = selected && _loaded && !_busy && !_refreshing && !_paging;
        UnsavedStatus.Visibility = _editor.IsDirty ? Visibility.Visible : Visibility.Collapsed;
        int total = _editor.Selected?.WallpaperUids.Length ?? 0;
        int disabled = _editor.Selected?.DisabledWallpaperUids.Length ?? 0;
        MemberCount.Text = Format("WallpaperLoop_GroupStatus", total - disabled, total);
        FooterHint.Text = _editor.IsDirty && !_editor.CanSave ? T("WallpaperLoop_InvalidNames") : T("WallpaperLoop_Hint");
        UpdateDialogCommands();
    }

    private void UpdateDialogCommands() {
        bool picking = IsPicking;
        Title = T(picking ? "WallpaperLoop_AddWallpapers" : "WallpaperLoop_Title");
        PrimaryButtonText = T(picking ? "WallpaperLoop_AddOne" : "Text_Save");
        CloseButtonText = T(picking ? "Text_Cancel" : "Text_Close");
        IsPrimaryButtonEnabled = picking ? ActivePicker?.CanAdd == true : _loaded && !_busy && !_refreshing && _editor.CanSave;
        if (GetTemplateChild("CloseButton") is Button close) close.IsEnabled = !_writing;
    }

    private void Dialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args) {
        if (_writing) { args.Cancel = true; return; }
        if (IsPicking) {
            args.Cancel = true;
            if (ActivePicker != null) ActivePicker.Cancel();
            else { ClosePicker(); UpdateActions(); }
            return;
        }
        if (_discard) return;
        if (_editor.IsDirty) {
            args.Cancel = true;
            DiscardFlyout.ShowAt(GetTemplateChild("CloseButton") as FrameworkElement ?? DialogRoot);
        }
    }
    private void Discard_Click(object sender, RoutedEventArgs args) {
        if (_writing) return;
        _discard = true; DiscardFlyout.Hide(); Hide();
    }

    private void Dialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args) => CloseResources();

    private void CloseResources() {
        if (_closed) return;
        _closed = true;
        ClosePicker();
        _updating = true;
        _loaded = false;
        _rowRefresh?.Cancel();
        _lifetime.Cancel(); _lifetime.Dispose();
        _searchTimer.Stop(); _searchTimer.Tick -= Search_Tick;
        if (_wallpaperScrollViewer != null) _wallpaperScrollViewer.ViewChanged -= WallpaperScroll_ViewChanged;
        _wallpaperScrollViewer = null;
        WallpaperList.LayoutUpdated -= LoadMoreAfterLayout;
        _moreQueued = false;
        LanguageUtil.LanguageUpdated -= Language_Updated;
        CloseMemberMenu();
        DeleteGroupFlyout.Hide(); DiscardFlyout.Hide();
        // Return focus/rendering to the library before releasing the popup's item containers.
        // All callbacks are stopped above, so teardown cannot start more list refreshes.
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, ReleaseView)) ReleaseView();
    }

    private void ReleaseView() {
        WallpaperList.ItemsSource = GroupList.ItemsSource = null;
        _rows.Clear(); _groups.Clear(); _entries.Clear(); _filteredUids = []; _query = null;
    }

    private async void Language_Updated(object? sender, EventArgs args) {
        if (!_loaded || _closed) return;
        if (IsPicking) { UpdateDialogCommands(); return; }
        RefreshGroups(); await RefreshSelectedAsync();
    }
    private void ShowError(Exception ex, string key) {
        ArcLog.GetLogger<WallpaperLoopManagerDialog>().Error(ex);
        if (_closed) return;
        Notice.Message = T(key); Notice.IsOpen = true;
    }
    private void DialogRoot_SizeChanged(object sender, SizeChangedEventArgs args) {
        bool narrow = args.NewSize.Width < 740;
        GroupsColumn.Width = narrow ? new GridLength(0) : new GridLength(280);
        Grid.SetRowSpan(GroupPane, narrow ? 1 : 2);
        Grid.SetColumnSpan(GroupPane, narrow ? 2 : 1);
        Grid.SetRow(DetailsPane, narrow ? 1 : 0);
        Grid.SetRowSpan(DetailsPane, narrow ? 1 : 2);
        Grid.SetColumn(DetailsPane, narrow ? 0 : 1);
        Grid.SetColumnSpan(DetailsPane, narrow ? 2 : 1);
        GroupList.MaxHeight = narrow ? 150 : double.PositiveInfinity;
        GroupPane.RowDefinitions[1].Height = narrow ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        BodyGrid.RowDefinitions[0].Height = narrow ? GridLength.Auto : new GridLength(0);
    }
    private void Thumbnail_Failed(object sender, ExceptionRoutedEventArgs args) {
        if (!_closed && sender is Image image) WallpaperSourceThumbnailConverter.ShowPlaceholder(image);
    }

    private const int PageSize = 30;
    private readonly IWallpaperIndexService _index;
    private readonly WallpaperLoopEditor _editor;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ObservableCollection<WallpaperLoopGroupListItem> _groups = [];
    private readonly ObservableCollection<WallpaperLoopWallpaperItem> _rows = [];
    private readonly DispatcherQueueTimer _searchTimer;
    private CancellationTokenSource? _rowRefresh;
    private ScrollViewer? _wallpaperScrollViewer;
    private MenuFlyout? _memberMenu;
    private int _listVersion, _pickerRequestVersion;
    private Dictionary<string, WallpaperIndexEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<string> _filteredUids = [];
    private WallpaperLoopQuery? _query;
    private string? _deleteGroupId;
    private bool _updating = true, _loaded, _closed, _busy, _writing, _discard, _moreQueued, _refreshing, _resettingRows, _paging, _openingPicker, _pendingSearch;
}
