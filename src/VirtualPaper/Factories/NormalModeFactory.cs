using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;

namespace VirtualPaper.Factories {
    public sealed class NormalModeFactory : IWallpaperPlayModeFactory<WallpaperPlayRequest> {
        public Task<IWallpaperPlayMode> CreateAsync(WallpaperPlayRequest request, CancellationToken token = default) {
            token.ThrowIfCancellationRequested();
            return Task.FromResult<IWallpaperPlayMode>(new NormalMode(request.Data, request.IsFromPreview));
        }
    }
}
