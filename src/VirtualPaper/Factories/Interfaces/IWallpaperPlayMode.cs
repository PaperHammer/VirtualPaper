using VirtualPaper.Common;
using VirtualPaper.Cores.WpControl.PlayModes;

namespace VirtualPaper.Factories.Interfaces {
    public interface IWallpaperPlayMode : IDisposable {
        PlaybackMode Mode { get; }
        CancellationToken StoppingToken { get; }
        Task<WallpaperPlayRequest> GetWallpaperAsync(CancellationToken token = default);
        void Stop();
    }
}
