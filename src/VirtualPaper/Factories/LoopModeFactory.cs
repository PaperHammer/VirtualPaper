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
            var disabled = group.DisabledWallpaperUids.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var members = group.WallpaperUids.Where(uid => !disabled.Contains(uid)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            token.ThrowIfCancellationRequested();
            var locations = new GroupLocations(members);
            var locationsLock = new Lock();
            WallpaperLoopGroup? loadedGroup = group;
            // LoopMode 串行取片；首次查找也放在模式生命周期内，关闭目标时可以取消扫描
            return new LoopMode(group, async (uid, ct) => {
                // 取消后的旧扫描只能补全自己的缓存，不能覆盖新分组的位置缓存
                var current = locations;
                if (current.Items == null) {
                    var found = await library.FindLocationsAsync(current.Members, ct);
                    ct.ThrowIfCancellationRequested();
                    current.Items = found;
                }
                return await ResolveWallpaperAsync(current.Items, uid, ct);
            }, readGroup: async ct => {
                var latest = await store.GetGroupAsync(groupId, ct);
                ct.ThrowIfCancellationRequested();
                if (ReferenceEquals(latest, loadedGroup)) return latest;
                var latestMembers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (latest != null) {
                    var latestDisabled = latest.DisabledWallpaperUids.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    latestMembers.UnionWith(latest.WallpaperUids.Where(uid => !latestDisabled.Contains(uid)));
                }
                // 顺序或名称变化不重新扫描库，只有实际启用成员变化才重建当前模式的位置缓存
                lock (locationsLock) {
                    // 取消后的旧读取不能在新一轮刷新之后发布旧缓存
                    ct.ThrowIfCancellationRequested();
                    if (!locations.Members.SetEquals(latestMembers)) locations = new GroupLocations(latestMembers);
                    loadedGroup = latest;
                }
                return latest;
            });
        }

        private sealed class GroupLocations(HashSet<string> members) {
            internal HashSet<string> Members { get; } = members;
            internal IReadOnlyDictionary<string, WallpaperLocation>? Items { get; set; }
        }

        private async Task<IWpPlayerData?> ResolveWallpaperAsync(
            IReadOnlyDictionary<string, WallpaperLocation> locations, string uid, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if (!locations.TryGetValue(uid, out var location)) return null;
            var basic = await library.LoadAsync(location, uid, token);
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
    }
}
