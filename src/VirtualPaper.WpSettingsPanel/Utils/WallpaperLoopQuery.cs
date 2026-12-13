using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;

namespace VirtualPaper.WpSettingsPanel.Utils;

// Share the library snapshot between member management and the separate add picker.
internal sealed class WallpaperLoopQuery {
    internal WallpaperLoopQuery(IEnumerable<WallpaperIndexEntry> entries, Func<string, bool> isFavorite) {
        var snapshot = entries.ToArray();
        _source = new WallpaperSourceQuery(snapshot, isFavorite);
        _known = snapshot.Select(entry => entry.Uid).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    internal IReadOnlyList<string> Search(WallpaperLoopGroup group, string keyword, bool favoritesOnly, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        keyword = keyword.Trim();
        var matches = _source.Search(keyword, favoritesOnly);
        token.ThrowIfCancellationRequested();
        // The usual unfiltered view already includes every identity; avoid another full-library set per edit.
        var matched = keyword.Length == 0 && !favoritesOnly ? null
            : matches.Select(entry => entry.Uid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Visible(string uid) => matched == null || matched.Contains(uid) || (!_known.Contains(uid) && !favoritesOnly
            && (keyword.Length == 0 || uid.Contains(keyword, StringComparison.OrdinalIgnoreCase)));
        var result = new List<string>(group.WallpaperUids.Length);
        foreach (string uid in group.WallpaperUids) {
            token.ThrowIfCancellationRequested();
            if (Visible(uid)) result.Add(uid);
        }
        return result;
    }

    internal IReadOnlyList<WallpaperIndexEntry> SearchAvailable(WallpaperLoopGroup group, string keyword,
        bool favoritesOnly, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        var members = group.WallpaperUids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var matches = _source.Search(keyword, favoritesOnly);
        token.ThrowIfCancellationRequested();
        return matches.Where(entry => {
            token.ThrowIfCancellationRequested();
            return !members.Contains(entry.Uid);
        }).ToArray();
    }

    private readonly WallpaperSourceQuery _source;
    private readonly HashSet<string> _known;
}
