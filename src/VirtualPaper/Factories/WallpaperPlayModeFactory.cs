using System.IO;
using System.Text.Json;
using VirtualPaper.Common;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores;

namespace VirtualPaper.Factories {
    public sealed class WallpaperPlayModeFactory(
        IWallpaperPlayModeFactory<WallpaperPlayRequest> normalFactory,
        IWallpaperPlayModeFactory<string> loopFactory) : IWallpaperPlayModeFactory {
        public Task<IWallpaperPlayMode> CreateAsync(WallpaperModeRequest request, CancellationToken token = default) {
            ArgumentNullException.ThrowIfNull(request);
            token.ThrowIfCancellationRequested();
            return request switch {
                WallpaperModeRequest.Normal normal => normalFactory.CreateAsync(new(normal.Data, normal.IsFromPreview), token),
                WallpaperModeRequest.Loop loop => CreateLoopAsync(loop, token),
                WallpaperModeRequest.Restore restore => RestoreAsync(restore, token),
                _ => throw new NotSupportedException($"Unsupported wallpaper mode request: {request.GetType().Name}"),
            };
        }

        private Task<IWallpaperPlayMode> RestoreAsync(WallpaperModeRequest.Restore request, CancellationToken token) {
            ArgumentNullException.ThrowIfNull(request.Layout);
            WallpaperModeSnapshot snapshot;
            if (request.UseSavedMode && request.Layout.PlayMode is { } json) {
                snapshot = json.Deserialize(WallpaperModeSnapshotContext.Default.WallpaperModeSnapshot)
                    ?? throw new InvalidDataException("Wallpaper mode state is empty.");
            }
            else {
                // 旧布局直接适配为普通模式的恢复输入，沿用已有字段，不重复存储快照
                var layout = request.Layout;
                snapshot = new() {
                    Mode = PlaybackMode.Normal,
                    Parameters = JsonSerializer.SerializeToElement(new WallpaperLayout(layout.FolderPath, layout.MonitorDeviceId,
                        layout.MonitorContent, layout.RType), WallpaperLayoutContext.Default.WallpaperLayout)
                };
            }
            if (snapshot.Version != 1) throw new InvalidDataException("Unsupported wallpaper mode state version.");
            return snapshot.Mode switch {
                PlaybackMode.Normal when normalFactory is IWallpaperPlayModeRestorer restorer => restorer.RestoreAsync(snapshot.Parameters, request.Target, token),
                PlaybackMode.Loop when loopFactory is IWallpaperPlayModeRestorer restorer => restorer.RestoreAsync(snapshot.Parameters, request.Target, token),
                _ => throw new InvalidDataException("The saved wallpaper mode cannot be restored."),
            };
        }

        private async Task<IWallpaperPlayMode> CreateLoopAsync(WallpaperModeRequest.Loop request, CancellationToken token) {
            WallpaperLoopState.ValidateInterval(request.IntervalSeconds);
            var mode = await loopFactory.CreateAsync(request.GroupId, token);
            try {
                // 专属工厂只读取分组；本次运行的切换间隔和顺序由创建请求提供
                if (mode is IWallpaperLoopMode loop) {
                    loop.SetInterval(request.IntervalSeconds);
                    await loop.SetRandomAsync(request.Random, token);
                }
                return mode;
            }
            catch {
                try { mode.Stop(); }
                finally { mode.Dispose(); }
                throw;
            }
        }
    }
}
