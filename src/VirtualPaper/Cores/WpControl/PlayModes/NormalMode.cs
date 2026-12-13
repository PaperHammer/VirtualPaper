using VirtualPaper.Common;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Cores.WpControl.PlayModes {
    /// <summary>普通模式提供当前选定的壁纸，播放器生命周期由主控统一管理</summary>
    public sealed class NormalMode : IWallpaperPlayMode {
        public PlaybackMode Mode => PlaybackMode.Normal;
        public CancellationToken StoppingToken { get; }

        public NormalMode(IWpPlayerData data, bool isFromPreview = false) {
            ArgumentNullException.ThrowIfNull(data);
            _request = new(data, isFromPreview);
            StoppingToken = _stop.Token;
        }

        public Task<WallpaperPlayRequest> GetWallpaperAsync(CancellationToken token = default) {
            token.ThrowIfCancellationRequested();
            StoppingToken.ThrowIfCancellationRequested();
            return Task.FromResult(_request);
        }

        public void Stop() {
            lock (_lifecycleLock) {
                if (!_disposed) _stop.Cancel();
            }
        }

        public void Dispose() {
            lock (_lifecycleLock) {
                if (_disposed) return;
                _disposed = true;
                _stop.Cancel();
                _stop.Dispose();
            }
        }

        private readonly WallpaperPlayRequest _request;
        private readonly CancellationTokenSource _stop = new();
        private readonly object _lifecycleLock = new();
        private bool _disposed;
    }
}
