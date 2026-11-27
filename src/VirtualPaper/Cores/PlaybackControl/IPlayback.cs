using VirtualPaper.Common;

namespace VirtualPaper.Cores.PlaybackControl {
    public interface IPlayback : IDisposable {
        event EventHandler<PlaybackStatus>? PlaybackStatusChanged;
        PlaybackStatus WallpaperPlaybackStatus { get; set; }
        void Start(CancellationTokenSource cancellationTokenSource);
        void Stop();
    }
}
