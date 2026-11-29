using System.IO;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Models.Cores;
using VirtualPaper.Services.Interfaces;
using static VirtualPaper.Common.Errors;

namespace VirtualPaper.Services {
    /// <summary>定位库内壁纸并读取基本元数据，不选择运行类型，也不创建运行配置</summary>
    public sealed class WallpaperLibraryResolver(IUserSettingsService settings) {
        public Task<IReadOnlyDictionary<string, WallpaperLocation>> FindLocationsAsync(
            IEnumerable<string> uids, CancellationToken token = default) {
            ArgumentNullException.ThrowIfNull(uids);
            token.ThrowIfCancellationRequested();
            var members = uids.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return Task.Run(() => FindLocationsCoreAsync(members, token), token);
        }

        public async Task<WpBasicData?> LoadAsync(WallpaperLocation location, string uid, CancellationToken token = default) {
            token.ThrowIfCancellationRequested();
            // 使用当前库根目录，用户整体迁移存储目录后仍可复用已定位的成员
            string folder = Path.Combine(location.Directory.GetPath(settings.Settings), location.FolderName);
            var basic = await ReadBasicDataAsync(folder, token);
            if (basic == null || !uid.Equals(basic.WallpaperUid, StringComparison.OrdinalIgnoreCase)) return null;
            // 运行配置始终写入实际库目录，不使用旧元数据中可能失效的 FolderPath
            basic.FolderPath = folder;
            return basic;
        }

        private async Task<IReadOnlyDictionary<string, WallpaperLocation>> FindLocationsCoreAsync(
            HashSet<string> members, CancellationToken token) {
            var locations = new Dictionary<string, WallpaperLocation>(StringComparer.OrdinalIgnoreCase);
            if (members.Count == 0) return locations;
            // 普通用户库优先；每次调用只保留本次需要的成员，不建立全局缓存
            foreach (var directory in WallpaperLibraryDirectories.All) {
                token.ThrowIfCancellationRequested();
                string root = directory.GetPath(settings.Settings);
                if (!Directory.Exists(root)) continue;
                try {
                    foreach (string folder in Directory.EnumerateDirectories(root)) {
                        token.ThrowIfCancellationRequested();
                        var basic = await ReadBasicDataAsync(folder, token);
                        if (basic != null && members.Contains(basic.WallpaperUid))
                            locations.TryAdd(basic.WallpaperUid, new(directory, Path.GetFileName(folder)));
                        if (locations.Count == members.Count) return locations;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    ArcLog.GetLogger<WallpaperLibraryResolver>().Warn($"Skipping unavailable wallpaper library: {root} | {ex.Message}");
                }
            }
            return locations;
        }

        private static async Task<WpBasicData?> ReadBasicDataAsync(string folder, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            string path = Path.Combine(folder, Constants.Field.WpBasicDataFileName);
            if (!File.Exists(path)) return null;
            try {
                var basic = await WpBasicData.LoadAsync(path).WaitAsync(token);
                token.ThrowIfCancellationRequested();
                return basic?.IsAvailable() == true ? basic : null;
            }
            catch (Exception ex) when (ex is FileAccessException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) {
                token.ThrowIfCancellationRequested();
                ArcLog.GetLogger<WallpaperLibraryResolver>().Warn($"Skipping unreadable wallpaper metadata: {path} | {ex.Message}");
                return null;
            }
        }
    }

    public sealed record WallpaperLocation(WallpaperDirectoryDefinition Directory, string FolderName);
}
