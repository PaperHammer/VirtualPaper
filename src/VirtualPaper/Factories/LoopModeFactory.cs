using System.IO;
using System.Text.Json;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services;

namespace VirtualPaper.Factories {
    /// <summary>从用户分组配置创建轮播模式，解析数据不依赖 UI 索引或播放器</summary>
    public sealed class LoopModeFactory(WallpaperLibraryResolver library, WallpaperLoopStore store) : IWallpaperPlayModeFactory<string>, IWallpaperPlayModeRestorer {
        public async Task<IWallpaperPlayMode> RestoreAsync(JsonElement parameters, WallpaperModeRestoreContext target, CancellationToken token = default) {
            token.ThrowIfCancellationRequested();
            var state = parameters.Deserialize(WallpaperModeSnapshotContext.Default.WallpaperLoopResumeState)
                ?? throw new InvalidDataException("Wallpaper loop state is empty.");
            ArgumentException.ThrowIfNullOrWhiteSpace(state.GroupId);
            WallpaperLoopState.ValidateInterval(state.IntervalSeconds);
            var mode = (LoopMode)await CreateAsync(state.GroupId, token);
            mode.RestoreState(state);
            return mode;
        }

        public async Task<IWallpaperPlayMode> CreateAsync(string groupId, CancellationToken token = default) {
            ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
            var group = await store.GetGroupAsync(groupId, token)
                ?? throw new KeyNotFoundException("The wallpaper group was not found.");
            token.ThrowIfCancellationRequested();
            // LoopMode 串行取片；首次查找也放在模式生命周期内，关闭目标时可以取消扫描
            return new LoopMode(group, new LoopWallpaperSource(library, store, group));
        }

        // 每个模式持有自己的分组版本和位置缓存，不注册常驻事件或建立全局缓存
        private sealed class LoopWallpaperSource : IWallpaperLoopSource {
            internal LoopWallpaperSource(WallpaperLibraryResolver library, WallpaperLoopStore store, WallpaperLoopGroup group) {
                _library = library;
                _store = store;
                _groupId = group.Id;
                _loadedGroup = group;
                _locations = new GroupLocations(GetEnabledMembers(group));
            }

            public async Task<IWpPlayerData?> ResolveAsync(string uid, CancellationToken token) {
                // 取消后的旧扫描只能补全自己的缓存，不能覆盖新分组的位置缓存
                var current = _locations;
                if (current.Items == null) {
                    var found = await _library.FindLocationsAsync(current.Members, token);
                    token.ThrowIfCancellationRequested();
                    current.Items = found;
                }
                return await ResolveWallpaperAsync(current.Items, uid, token);
            }

            public async Task<WallpaperLoopGroup?> GetGroupAsync(CancellationToken token) {
                var latest = await _store.GetGroupAsync(_groupId, token);
                token.ThrowIfCancellationRequested();
                if (ReferenceEquals(latest, _loadedGroup)) return latest;
                var latestMembers = GetEnabledMembers(latest);
                // 顺序或名称变化不重新扫描库，只有实际启用成员变化才重建当前模式的位置缓存
                lock (_locationsLock) {
                    // 取消后的旧读取不能在新一轮刷新之后发布旧缓存
                    token.ThrowIfCancellationRequested();
                    if (!_locations.Members.SetEquals(latestMembers)) _locations = new GroupLocations(latestMembers);
                    _loadedGroup = latest;
                }
                return latest;
            }

            private static HashSet<string> GetEnabledMembers(WallpaperLoopGroup? group) {
                if (group == null) return new(StringComparer.OrdinalIgnoreCase);
                var disabled = group.DisabledWallpaperUids.ToHashSet(StringComparer.OrdinalIgnoreCase);
                return group.WallpaperUids.Where(uid => !disabled.Contains(uid)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }

            private sealed class GroupLocations(HashSet<string> members) {
                internal HashSet<string> Members { get; } = members;
                internal IReadOnlyDictionary<string, WallpaperLocation>? Items { get; set; }
            }

            private async Task<IWpPlayerData?> ResolveWallpaperAsync(
                IReadOnlyDictionary<string, WallpaperLocation> locations, string uid, CancellationToken token) {
                token.ThrowIfCancellationRequested();
                if (!locations.TryGetValue(uid, out var location)) return null;
                var basic = await _library.LoadAsync(location, uid, token);
                if (basic == null) return null;
                var type = basic.FType switch {
                    FileType.FImage or FileType.FGif => RuntimeType.RImage,
                    FileType.FVideo => RuntimeType.RVideo,
                    FileType.FWebZip => RuntimeType.RWeb,
                    _ => RuntimeType.RUnknown,
                };
                if (type == RuntimeType.RUnknown || !File.Exists(basic.FilePath)) return null;
                // 运行配置由主控根据实际播放目标加载或创建，分组不绑定显示器或布局
                return new WpPlayerData {
                    WallpaperUid = basic.WallpaperUid, RType = type, FilePath = basic.FilePath,
                    FolderPath = basic.FolderPath, ThumbnailPath = basic.ThumbnailPath
                };
            }

            private readonly WallpaperLibraryResolver _library;
            private readonly WallpaperLoopStore _store;
            private readonly string _groupId;
            private readonly Lock _locationsLock = new();
            private GroupLocations _locations;
            private WallpaperLoopGroup? _loadedGroup;
        }
    }
}
