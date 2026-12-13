using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Cores.ScreenSaver;

internal interface IScreenSaverPlayer {
    Task<bool> ShowAsync(IWpPlayerData data, CancellationToken token);
    void Close();
}

// 屏保提供自己的显示上下文；LoopMode 的选片、计时和分组刷新不依赖桌面主控
internal sealed class ScreenSaverPlaybackSession(IWallpaperPlayMode mode, IScreenSaverPlayer player) : IWallpaperPlayModeContext {
    public async Task RunAsync(CancellationToken token) {
        using var stop = token.Register(mode.Stop);
        try {
            var initial = mode is IWallpaperPlayModeApplier applier
                ? await applier.ApplyFirstWallpaperAsync(this, token).ConfigureAwait(false)
                : await ApplyNextCandidateAsync(new InitialSelection(mode), token).ConfigureAwait(false);
            if (initial is not { IsFinished: true }) throw new InvalidOperationException("Screen saver content could not be started.");
            if (mode is IWallpaperPlayModeRunner runner) {
                runner.Initialize(this, initial.Value);
                await runner.RunAsync().ConfigureAwait(false);
            }
            else await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
        }
        finally { mode.Stop(); mode.Dispose(); player.Close(); }
    }

    public async Task<WallpaperModeApplyResult?> ApplyNextCandidateAsync(IWallpaperSelection selection, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var request = await selection.PrepareAsync(token).ConfigureAwait(false);
        if (request == null) return null;
        bool success = await player.ShowAsync(request.Value.Data, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (success) _currentUid = request.Value.Data.WallpaperUid;
        return new(success, _currentUid);
    }

    public bool IsPlaybackPaused => false;
    public event EventHandler? PlaybackStateChanged { add { } remove { } }
    public event EventHandler? PlayerRestoreCompleted { add { } remove { } }
    public Task<bool> CompleteAsync(CancellationToken token) { token.ThrowIfCancellationRequested(); player.Close(); return Task.FromResult(true); }
    public void NotifyChanged(Exception? error = null) {
        if (error != null || mode is IWallpaperLoopMode { State.HasError: true }) {
            if (error == null) Common.Logging.ArcLog.GetLogger<ScreenSaverPlaybackSession>()
                .Warn("No screen saver wallpaper could be played; ending this screen saver session.");
            player.Close();
        }
    }

    private sealed class InitialSelection(IWallpaperPlayMode mode) : IWallpaperSelection {
        public async Task<WallpaperPlayRequest?> PrepareAsync(CancellationToken token) => await mode.GetWallpaperAsync(token).ConfigureAwait(false);
    }
    private string _currentUid = string.Empty;
}
