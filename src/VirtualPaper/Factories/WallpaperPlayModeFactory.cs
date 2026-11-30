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
                _ => throw new NotSupportedException($"Unsupported wallpaper mode request: {request.GetType().Name}"),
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
