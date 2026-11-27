using VirtualPaper.Common;

namespace VirtualPaper.Cores.PlaybackControl {
    public interface IWallpaperPlaybackPolicy : IDisposable {
        event EventHandler<PlaybackStatus>? PlaybackStatusChanged;
        PlaybackStatus WallpaperPlaybackStatus { get; set; }
        IReadOnlyList<WallpaperPlaybackState> Evaluate(bool isScreenSaverRunning);
    }
}
