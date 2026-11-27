using System;
using System.Collections.Generic;
using System.Linq;

namespace VirtualPaper.WpSettingsPanel.Utils;

/// <summary>Tracks detached saved baselines and changed identities. Owners supply snapshot copies and content comparisons.</summary>
internal sealed class EditChangeTracker<TKey, TBaseline> where TKey : notnull {
    internal bool HasChanges => _changedKeys.Count > 0;

    // Loading a saved item, or accepting a write while editing is blocked, starts clean.
    internal void Reset(IEnumerable<TBaseline> saved, Func<TBaseline, TKey> keySelector) {
        var baselines = saved.ToDictionary(keySelector);
        _baselines = baselines;
        _changedKeys.Clear();
    }

    // Reconcile an entire collection after loading/saving, including edits made while a write was pending.
    internal void Reset(IEnumerable<TBaseline> saved, IEnumerable<TBaseline> current,
        Func<TBaseline, TKey> keySelector, Func<TBaseline, TBaseline, bool> sameContent) {
        var baselines = saved.ToDictionary(keySelector);
        var changed = baselines.Keys.ToHashSet();
        foreach (var item in current) {
            var key = keySelector(item);
            if (baselines.TryGetValue(key, out var baseline) && sameContent(baseline, item)) changed.Remove(key);
            else changed.Add(key);
        }
        // Publish only after enumeration/comparison succeeds; a failed reset keeps the old state.
        _baselines = baselines;
        _changedKeys = changed;
    }

    // Evaluate immediately without retaining a delegate that may reference editor controls.
    internal void Check(TKey key, Func<TBaseline, bool> matchesBaseline) {
        if (_baselines.TryGetValue(key, out var baseline) && matchesBaseline(baseline)) _changedKeys.Remove(key);
        else _changedKeys.Add(key);
    }

    internal void Remove(TKey key) {
        if (_baselines.ContainsKey(key)) _changedKeys.Add(key);
        else _changedKeys.Remove(key);
    }

    internal void Clear() {
        _baselines.Clear();
        _changedKeys.Clear();
    }

    private Dictionary<TKey, TBaseline> _baselines = [];
    private HashSet<TKey> _changedKeys = [];
}
