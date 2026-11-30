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
            var groups = await store.LoadAsync(token);
            var group = groups.FirstOrDefault(item => item.Id.Equals(groupId, StringComparison.OrdinalIgnoreCase))
                ?? throw new KeyNotFoundException("The wallpaper group was not found.");
            var disabled = group.DisabledWallpaperUids.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var members = group.WallpaperUids.Where(uid => !disabled.Contains(uid)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            token.ThrowIfCancellationRequested();
            IReadOnlyDictionary<string, WallpaperLocation>? locations = null;
            // LoopMode 串行取片；首次查找也放在模式生命周期内，关闭目标时可以取消扫描
            return new LoopMode(group, async (uid, ct) => {
                locations ??= await library.FindLocationsAsync(members, ct);
                return await ResolveWallpaperAsync(locations, uid, ct);
            });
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
