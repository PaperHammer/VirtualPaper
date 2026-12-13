using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VirtualPaper.Common.Runtime.WallpaperLoop;

namespace VirtualPaper.WpSettingsPanel.Utils;

/// <summary>Dialog-local drafts. Selecting/filtering is read-only; only Save writes the catalog.</summary>
internal sealed class WallpaperLoopEditor {
    internal WallpaperLoopEditor(WallpaperLoopStore store, Func<CancellationToken, Task>? groupsChanged = null) {
        _store = store; _groupsChanged = groupsChanged;
    }
    internal IReadOnlyList<WallpaperLoopGroup> Groups => _groups;
    internal WallpaperLoopGroup? Selected => _groups.FirstOrDefault(group => group.Id == _selectedId);
    internal bool IsDirty => _changes.HasChanges || _notificationPending;
    internal bool CanSave => IsDirty && _groups.All(group => !string.IsNullOrWhiteSpace(group.Name) && group.Name.Trim().Length <= 80)
        && _groups.Select(group => group.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == _groups.Count;

    internal async Task LoadAsync(CancellationToken token = default) {
        var loaded = await _store.LoadAsync(token);
        _groups = loaded.Select(Copy).ToList();
        _selectedId = _groups.FirstOrDefault()?.Id;
        SetSavedGroups(loaded);
    }

    internal void Select(string? id) { _selectedId = _groups.FirstOrDefault(group => group.Id == id)?.Id; }

    internal WallpaperLoopGroup NewGroup(string baseName) {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseName);
        string name = baseName;
        int suffix = 2;
        var names = _groups.Select(group => group.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        while (names.Contains(name)) name = baseName + " (" + suffix++ + ")";
        var created = new WallpaperLoopGroup { Name = name };
        _groups.Add(created);
        _selectedId = created.Id;
        _revision++;
        UpdateDirty(created);
        return created;
    }

    internal bool Update(string name) {
        var selected = Selected;
        if (selected == null) return false;
        var updated = selected with { Name = name };
        if (updated == selected) return false;
        Replace(updated);
        return true;
    }

    internal void DeleteSelected() {
        int index = _groups.FindIndex(group => group.Id == _selectedId);
        if (index < 0) return;
        string id = _groups[index].Id;
        _groups.RemoveAt(index);
        _selectedId = _groups.Count == 0 ? null : _groups[Math.Min(index, _groups.Count - 1)].Id;
        _revision++;
        _changes.Remove(id);
    }

    internal int AddWallpapers(IEnumerable<string> uids) {
        var selected = Selected;
        if (selected == null) return 0;
        var known = selected.WallpaperUids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = uids.Where(uid => !string.IsNullOrWhiteSpace(uid) && known.Add(uid)).ToArray();
        if (added.Length > 0) Replace(selected with { WallpaperUids = [.. selected.WallpaperUids, .. added] });
        return added.Length;
    }

    internal bool RemoveWallpaper(string uid) {
        var selected = Selected;
        if (selected == null) return false;
        var remaining = selected.WallpaperUids.Where(item => !item.Equals(uid, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (remaining.Length == selected.WallpaperUids.Length) return false;
        Replace(selected with { WallpaperUids = remaining,
            DisabledWallpaperUids = selected.DisabledWallpaperUids.Where(item => !item.Equals(uid, StringComparison.OrdinalIgnoreCase)).ToArray() });
        return true;
    }

    internal bool SetWallpaperEnabled(string uid, bool enabled) {
        var selected = Selected;
        if (selected == null || !selected.WallpaperUids.Contains(uid, StringComparer.OrdinalIgnoreCase)) return false;
        bool disabled = selected.DisabledWallpaperUids.Contains(uid, StringComparer.OrdinalIgnoreCase);
        if (enabled == !disabled) return false;
        Replace(selected with { DisabledWallpaperUids = enabled
            ? selected.DisabledWallpaperUids.Where(item => !item.Equals(uid, StringComparison.OrdinalIgnoreCase)).ToArray()
            : [.. selected.DisabledWallpaperUids, uid] });
        return true;
    }

    // Move in stored order, preserving hidden members during filtering.
    internal bool MoveWallpaper(string uid, int direction) {
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        var selected = Selected;
        if (selected == null) return false;
        int index = Array.FindIndex(selected.WallpaperUids, item => item.Equals(uid, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;
        int target = index + direction;
        if (target < 0 || target >= selected.WallpaperUids.Length) return false;
        var order = selected.WallpaperUids.ToArray();
        (order[index], order[target]) = (order[target], order[index]);
        return Reorder(order);
    }

    internal bool Reorder(IReadOnlyList<string> uids) {
        var selected = Selected;
        if (selected == null) return false;
        if (uids.Count != selected.WallpaperUids.Length || uids.Distinct(StringComparer.OrdinalIgnoreCase).Count() != uids.Count
            || !selected.WallpaperUids.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(uids))
            throw new ArgumentException("Reordering must preserve every group member.", nameof(uids));
        if (selected.WallpaperUids.SequenceEqual(uids, StringComparer.OrdinalIgnoreCase)) return false;
        Replace(selected with { WallpaperUids = [.. uids] });
        return true;
    }

    internal async Task SaveAsync(CancellationToken token = default) {
        if (!CanSave) throw new InvalidOperationException("The wallpaper loop draft cannot be saved.");
        var saved = _groups.Select(Copy).ToArray();
        int revision = _revision;
        await _store.SaveAsync(saved, token);
        var normalized = saved.Select(group => group with { Name = group.Name.Trim() }).ToArray();
        if (revision == _revision) {
            _groups = normalized.ToList();
        }
        // The completed write becomes the baseline even if edits arrived while it was pending.
        SetSavedGroups(normalized);
        // 基线跟随已写入的文件；通知失败时仍保留未保存标记，允许用户重试
        _notificationPending = _groupsChanged != null;
        if (_groupsChanged != null) {
            // 文件已经发布，通知不随弹窗关闭而取消
            await _groupsChanged(CancellationToken.None);
            _notificationPending = false;
        }
    }

    private void Replace(WallpaperLoopGroup group) {
        _groups[_groups.FindIndex(item => item.Id == group.Id)] = group;
        _revision++;
        UpdateDirty(group);
    }

    private void SetSavedGroups(IEnumerable<WallpaperLoopGroup> groups) =>
        _changes.Reset(groups.Select(Copy), _groups, static group => group.Id,
            static (saved, current) => SameContent(current, saved));

    private void UpdateDirty(WallpaperLoopGroup group) => _changes.Check(group.Id, saved => SameContent(group, saved));

    private static bool SameContent(WallpaperLoopGroup group, WallpaperLoopGroup saved) =>
        group.Name.Trim() == saved.Name
        && group.WallpaperUids.SequenceEqual(saved.WallpaperUids, StringComparer.OrdinalIgnoreCase)
        // Disabled identities are a set; toggling back must ignore their incidental order/casing.
        && group.DisabledWallpaperUids.Length == saved.DisabledWallpaperUids.Length
        && (group.DisabledWallpaperUids.Length == 0
            || group.DisabledWallpaperUids.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(saved.DisabledWallpaperUids));

    private static WallpaperLoopGroup Copy(WallpaperLoopGroup group) => group with {
        WallpaperUids = [.. group.WallpaperUids], DisabledWallpaperUids = [.. group.DisabledWallpaperUids] };
    private readonly WallpaperLoopStore _store;
    private readonly Func<CancellationToken, Task>? _groupsChanged;
    private List<WallpaperLoopGroup> _groups = [];
    private readonly EditChangeTracker<string, WallpaperLoopGroup> _changes = new();
    private string? _selectedId;
    private int _revision;
    private bool _notificationPending;
}
