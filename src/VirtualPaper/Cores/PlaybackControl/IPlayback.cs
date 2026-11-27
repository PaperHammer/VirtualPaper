using VirtualPaper.Common;

namespace VirtualPaper.Cores.PlaybackControl {
    public interface IPlayback : IDisposable {
        event EventHandler<PlaybackStatus>? PlaybackModeChanged;
        PlaybackStatus WallpaperPlaybackMode { get; set; }
        void Start(CancellationTokenSource cancellationTokenSource);
        void Stop();
    }
}
