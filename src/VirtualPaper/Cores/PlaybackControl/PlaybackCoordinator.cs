using VirtualPaper.Common.Logging;
using VirtualPaper.Cores.ScreenSaver;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Services.Interfaces;

namespace VirtualPaper.Cores.PlaybackControl {
    /// <summary>
    /// 连接状态判断与主控，避免播放策略、屏保和壁纸主控互相依赖
    /// </summary>
    public sealed class PlaybackCoordinator(
        IWallpaperPlaybackPolicy policy,
        IWallpaperControl wallpapers,
        IScrControl screenSaver,
        IUserSettingsService settings) {
        public async Task RunAsync(CancellationToken token) {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Max(settings.Settings.ProcessTimerInterval, 500)));
            try {
                while (await timer.WaitForNextTickAsync(token)) UpdatePlayback();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) {
                ArcLog.GetLogger<PlaybackCoordinator>().Info("Playback stopped");
            }
            catch (Exception ex) {
                ArcLog.GetLogger<PlaybackCoordinator>().Error("Playback runtime Error: ", ex);
            }
        }

        private void UpdatePlayback() {
            if (wallpapers.Wallpapers.Count == 0 && !wallpapers.HasPlayModes) return;
            wallpapers.ApplyPlaybackStates(policy.Evaluate(screenSaver.IsRunning));
        }
    }
}
