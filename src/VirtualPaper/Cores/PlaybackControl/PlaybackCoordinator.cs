using VirtualPaper.Common.Logging;
using VirtualPaper.Cores.ScreenSaver;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Services.Interfaces;
using System.Threading.Channels;
using VirtualPaper.Common;

namespace VirtualPaper.Cores.PlaybackControl {
    /// <summary>
    /// 连接状态判断与主控，避免播放策略、屏保和壁纸主控互相依赖
    /// </summary>
    public sealed class PlaybackCoordinator(
        IWallpaperPlaybackPolicy policy,
        IWallpaperControl wallpapers,
        IScrControl screenSaver,
        IUserSettingsService settings) {
        /// <summary>
        /// 持续运行的播放状态刷新循环：接收刷新请求，再调用现有策略更新桌面播放器
        /// </summary>
        /// <param name="token"></param>
        /// <returns></returns>
        public async Task RunAsync(CancellationToken token) {
            if (token.IsCancellationRequested) return;
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);

            // 连续状态通知只保留一次待刷新请求，所有策略判断和播放器操作仍串行执行
            var updates = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) {
                // 由一个循环读取，串行操作播放器
                SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite, AllowSynchronousContinuations = false,
            });
            void ScreenSaverChanged(object? sender, EventArgs args) => updates.Writer.TryWrite(true);
            void ManualStatusChanged(object? sender, PlaybackStatus status) => updates.Writer.TryWrite(true);
            var interval = TimeSpan.FromMilliseconds(Math.Max(settings.Settings.ProcessTimerInterval, 500));
            screenSaver.RunningChanged += ScreenSaverChanged;
            policy.PlaybackStatusChanged += ManualStatusChanged;
            // 接入三个刷新来源：屏保状态变化、手动状态变化、定时刷新
            Task polling = PollAsync(updates.Writer, interval, lifetime.Token);
            try {
                // 启动后先刷新一次，同步已有状态
                updates.Writer.TryWrite(true);
                // 等待请求并刷新
                await foreach (var _ in updates.Reader.ReadAllAsync(lifetime.Token)) {
                    lifetime.Token.ThrowIfCancellationRequested();
                    try { UpdatePlayback(); }
                    catch (Exception ex) { ArcLog.GetLogger<PlaybackCoordinator>().Error("Playback update failed: ", ex); }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) {
                ArcLog.GetLogger<PlaybackCoordinator>().Info("Playback stopped");
            }
            finally {
                screenSaver.RunningChanged -= ScreenSaverChanged;
                policy.PlaybackStatusChanged -= ManualStatusChanged;
                lifetime.Cancel();
                updates.Writer.TryComplete();
                await polling;
            }
        }

        private static async Task PollAsync(ChannelWriter<bool> updates, TimeSpan interval, CancellationToken token) {
            using var timer = new PeriodicTimer(interval);
            try { while (await timer.WaitForNextTickAsync(token)) updates.TryWrite(true); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }

        private void UpdatePlayback() {
            if (wallpapers.Wallpapers.Count == 0 && !wallpapers.HasPlayModes) return;
            // 屏保只提供临时上下文；退出时按当前手动状态和环境规则重新评估，不恢复旧快照
            wallpapers.ApplyPlaybackStates(policy.Evaluate(screenSaver.IsRunning));
        }
    }
}
