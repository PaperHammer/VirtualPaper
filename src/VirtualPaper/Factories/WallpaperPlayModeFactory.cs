using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;

namespace VirtualPaper.Factories {
    public sealed class WallpaperPlayModeFactory(
        IWallpaperPlayModeFactory<WallpaperPlayRequest> normalFactory,
        IWallpaperPlayModeFactory<string> loopFactory) : IWallpaperPlayModeFactory {
        public Task<IWallpaperPlayMode> CreateAsync(WallpaperModeRequest request, CancellationToken token = default) {
            ArgumentNullException.ThrowIfNull(request);
            token.ThrowIfCancellationRequested();
            return request switch {
                WallpaperModeRequest.Normal normal => normalFactory.CreateAsync(new(normal.Data, normal.IsFromPreview), token),
                WallpaperModeRequest.Loop loop => loopFactory.CreateAsync(loop.GroupId, token),
                _ => throw new NotSupportedException($"Unsupported wallpaper mode request: {request.GetType().Name}"),
            };
        }
    }
}
