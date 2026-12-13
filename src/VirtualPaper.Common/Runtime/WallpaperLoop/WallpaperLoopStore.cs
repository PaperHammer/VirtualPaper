using System.Text;
using System.Text.Json;
using VirtualPaper.Common.Utils.Files;

namespace VirtualPaper.Common.Runtime.WallpaperLoop;

/// <summary>The manager edits a detached catalog and publishes it with one atomic write.</summary>
public sealed class WallpaperLoopStore {
    public WallpaperLoopStore() : this(Constants.CommonPaths.WallpaperLoopsPath) { }
    public WallpaperLoopStore(string path) { _path = Path.GetFullPath(path); }

    public async Task<IReadOnlyList<WallpaperLoopGroup>> LoadAsync(CancellationToken token = default) {
        await Gate.WaitAsync(token);
        try { return (await ReadCatalogAsync(token)).Groups; }
        finally { Gate.Release(); }
    }

    // 运行中的模式只读缓存；已发布的分组引用作为版本标记，调用方不得修改快照
    public async Task<WallpaperLoopGroup?> GetGroupAsync(string id, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        var groups = Volatile.Read(ref _cachedGroups);
        if (groups == null) {
            await Gate.WaitAsync(token);
            try {
                groups = _cachedGroups;
                if (groups == null) {
                    var catalog = await ReadCatalogAsync(token);
                    token.ThrowIfCancellationRequested();
                    groups = Publish(catalog.Groups);
                }
            }
            finally { Gate.Release(); }
        }
        return groups.GetValueOrDefault(id);
    }

    // UI 保存通知及重新连接时调用，读完整后再一次性发布，不修改正在使用的旧快照
    public async Task RefreshAsync(CancellationToken token = default) {
        await Gate.WaitAsync(token);
        try {
            var catalog = await ReadCatalogAsync(token);
            token.ThrowIfCancellationRequested();
            Publish(catalog.Groups);
        }
        catch { Volatile.Write(ref _cachedGroups, null); throw; }
        finally { Gate.Release(); }
    }

    private IReadOnlyDictionary<string, WallpaperLoopGroup> Publish(IEnumerable<WallpaperLoopGroup> groups) {
        var snapshot = groups.ToDictionary(group => group.Id, StringComparer.OrdinalIgnoreCase);
        Volatile.Write(ref _cachedGroups, snapshot);
        return snapshot;
    }

    public async Task SaveAsync(IEnumerable<WallpaperLoopGroup> groups, CancellationToken token = default) {
        // Capture arrays before the first await; editing while a save is pending cannot change this write.
        var snapshot = Snapshot(groups);
        await Gate.WaitAsync(token);
        try {
            // A failed/corrupted read must not silently replace the user's existing catalog.
            var catalog = await ReadCatalogAsync(token);
            catalog.Groups = snapshot;
            token.ThrowIfCancellationRequested();
            string json = JsonSerializer.Serialize(catalog, WallpaperLoopContext.Default.WallpaperLoopCatalog);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            // Once publication begins, finish it before returning; cancellation cannot report an undone save.
            await FileUtil.WriteAllTextAsync(_path, json, new UTF8Encoding(false), useFileReplace: true);
            Publish(snapshot);
        }
        finally { Gate.Release(); }
    }

    // Core calls this before launching UI. Synchronous startup work avoids blocking on a UI continuation.
    public bool MergeDefaults(string sourcePath) {
        Gate.Wait();
        try {
            if (!File.Exists(_path)) return false;
            var defaults = ReadCatalog(sourcePath);
            var catalog = ReadCatalog(_path);
            var known = catalog.KnownDefaultGroupIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var ids = catalog.Groups.Select(group => group.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var names = catalog.Groups.Select(group => group.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool keepEmpty = catalog.Groups.Count == 0;
            bool changed = false;
            foreach (var group in defaults.Groups) {
                if (!known.Add(group.Id)) continue;
                changed = true;
                if (keepEmpty || !ids.Add(group.Id)) continue;
                string name = group.Name.Trim();
                int suffix = 2;
                while (names.Contains(name)) {
                    string ending = " (" + suffix++ + ")";
                    name = group.Name.Trim()[..Math.Min(group.Name.Trim().Length, 80 - ending.Length)] + ending;
                }
                names.Add(name);
                catalog.Groups.Add(group with { Name = name });
            }
            if (!changed) return false;
            catalog.KnownDefaultGroupIds = known.ToArray();
            _ = ValidateCatalog(catalog);
            string temporary = Path.Combine(Path.GetDirectoryName(_path)!, $".{Path.GetRandomFileName()}.tmp");
            try {
                File.WriteAllText(temporary, JsonSerializer.Serialize(catalog, WallpaperLoopContext.Default.WallpaperLoopCatalog), new UTF8Encoding(false));
                FileUtil.ReplaceFileWithBackup(temporary, _path);
                Publish(catalog.Groups);
            }
            finally { File.Delete(temporary); }
            return true;
        }
        finally { Gate.Release(); }
    }

    private static WallpaperLoopCatalog ReadCatalog(string path) {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return ValidateCatalog(JsonSerializer.Deserialize(stream, WallpaperLoopContext.Default.WallpaperLoopCatalog));
    }

    private async Task<WallpaperLoopCatalog> ReadCatalogAsync(CancellationToken token) {
        if (!File.Exists(_path)) return new WallpaperLoopCatalog();
        await using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
        return ValidateCatalog(await JsonSerializer.DeserializeAsync(stream, WallpaperLoopContext.Default.WallpaperLoopCatalog, token));
    }

    private static WallpaperLoopCatalog ValidateCatalog(WallpaperLoopCatalog? catalog) {
        if (catalog == null || catalog.Version != 1 || catalog.Groups == null || catalog.KnownDefaultGroupIds == null)
            throw new InvalidDataException("Unsupported wallpaper loop catalog.");
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in catalog.KnownDefaultGroupIds)
            if (!Guid.TryParseExact(id, "N", out _) || !known.Add(id)) throw new InvalidDataException("Invalid known default group identity.");
        catalog.Groups = Snapshot(catalog.Groups);
        catalog.KnownDefaultGroupIds = [.. catalog.KnownDefaultGroupIds];
        return catalog;
    }

    private static List<WallpaperLoopGroup> Snapshot(IEnumerable<WallpaperLoopGroup> groups) {
        ArgumentNullException.ThrowIfNull(groups);
        var result = new List<WallpaperLoopGroup>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups) {
            if (group == null || !Guid.TryParseExact(group.Id, "N", out _) || !ids.Add(group.Id)
                || string.IsNullOrWhiteSpace(group.Name) || group.Name.Trim().Length > 80 || !names.Add(group.Name.Trim())
                || group.WallpaperUids == null || group.DisabledWallpaperUids == null)
                throw new InvalidDataException("Invalid wallpaper loop group.");
            var uids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string uid in group.WallpaperUids) {
                if (string.IsNullOrWhiteSpace(uid) || !uids.Add(uid)) throw new InvalidDataException("Invalid wallpaper loop membership.");
            }
            var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string uid in group.DisabledWallpaperUids) {
                if (string.IsNullOrWhiteSpace(uid) || !uids.Contains(uid) || !disabled.Add(uid))
                    throw new InvalidDataException("Disabled wallpapers must be unique group members.");
            }
            result.Add(group with { Name = group.Name.Trim(), WallpaperUids = [.. group.WallpaperUids],
                DisabledWallpaperUids = [.. group.DisabledWallpaperUids],
                AdditionalData = group.AdditionalData?.ToDictionary(pair => pair.Key, pair => pair.Value.Clone()) });
        }
        return result;
    }

    private readonly string _path;
    private IReadOnlyDictionary<string, WallpaperLoopGroup>? _cachedGroups;
    private static readonly SemaphoreSlim Gate = new(1, 1);
}
