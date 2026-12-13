using VirtualPaper.Common.Logging;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Cores.WpControl;

public partial class WallpaperControl {
    public TMode? GetPlayMode<TMode>(IMonitor? monitor) where TMode : class, IWallpaperPlayMode {
        if (monitor == null || string.IsNullOrWhiteSpace(monitor.DeviceId)) return null;
        lock (_playModesLock) {
            if (_isDisposed || !_monitorManager.Monitors.Any(item => item.DeviceId == monitor.DeviceId)) return null;
            return _playModes.FirstOrDefault(item => item.Target.IsShared || item.Target.MonitorDeviceId == monitor.DeviceId)?.Mode as TMode;
        }
    }

    private static async Task RunPlayModeAsync(IWallpaperPlayMode mode, IWallpaperPlayModeRunner runner) {
        try { await runner.RunAsync(); }
        catch (OperationCanceledException) when (mode.StoppingToken.IsCancellationRequested) { }
        catch (Exception ex) { ArcLog.GetLogger<WallpaperControl>().Error(ex); }
    }

    // 应用壁纸前既要确认会话仍归主控管理，也要确认目标布局与当前配置一致
    // 布局切换期间旧会话可能尚未被替换，仍可接收状态通知，但不能继续按旧布局应用壁纸
    // 异步读取素材期间配置可能改变，因此读取前和应用前都需检查
    private bool CanUpdatePlayMode(PlayModeSession session) => IsCurrentPlayMode(session)
        && session.Target.Arrangement == _userSettings.Settings.WallpaperArrangement;

    private async Task<WallpaperModeApplyResult?> UpdatePlayModeAsync(PlayModeSession session,
        IWallpaperSelection selection, CancellationToken token) {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, session.Mode.StoppingToken);
        await _semaphoreSlimWallpaperLoadingLock.WaitAsync(cancellation.Token);

        try {
            if (!CanUpdatePlayMode(session)) return null;

            session.IsStarting = true;
            var request = await selection.PrepareAsync(cancellation.Token).WaitAsync(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (request == null) return null;

            var monitor = session.Target.IsShared ? _monitorManager.PrimaryMonitor
                : _monitorManager.Monitors.FirstOrDefault(item => item.DeviceId == session.Target.MonitorDeviceId);
            if (monitor == null || !CanUpdatePlayMode(session)) return null;

            var response = await ApplyWallpaperCoreAsync(request.Value.Data, monitor, session.Target.Arrangement,
                request.Value.IsFromPreview, cancellation.Token);
            // 复制布局可能保留加载失败屏幕的旧内容，优先返回本次已生效的候选，避免重试覆盖已经成功显示的屏幕
            var applied = _wallpapers.FirstOrDefault(item => !item.IsExited && session.Target.Contains(item) && ReferenceEquals(item.Data, request.Value.Data))
                ?? _wallpapers.FirstOrDefault(item => !item.IsExited && session.Target.Contains(item));
            string uid = applied?.Data.WallpaperUid ?? string.Empty;

            return new(response.IsFinished, uid);
        }
        finally {
            session.IsStarting = false;
            _semaphoreSlimWallpaperLoadingLock.Release();
        }
    }

    private async Task<bool> CompletePlayModeAsync(PlayModeSession session, CancellationToken token) {
        await _semaphoreSlimWallpaperLoadingLock.WaitAsync(token);
        IWallpaperPlayMode? replacement = null;

        try {
            List<PendingPlayRequest> pending;
            lock (_playModesLock) {
                if (!_playModes.Contains(session)) return false;
                pending = RemovePendingPlayRequests(item => item.Target.Overlaps(session.Target));
            }
            foreach (var item in pending) item.Cancel();
            var player = _wallpapers.FirstOrDefault(item => !item.IsExited && session.Target.Contains(item));
            if (player != null)
                replacement = await _playModeFactory.CreateAsync(new WallpaperModeRequest.Normal(player.Data), token);
            token.ThrowIfCancellationRequested();

            lock (_playModesLock) {
                if (!_playModes.Remove(session)) return false;
                // 只转换模式归属，保留当前播放器和全部特效，不重复启动复制布局的播放器
                if (replacement != null) {
                    _playModes.Add(new(session.Target, replacement) { IsStarting = false });
                    replacement = null;
                }
            }
            StopAndDisposeMode(session.Mode);
            ClearSavedMode(session.Target.IsShared ? null : session.Target.MonitorDeviceId);
            NotifyPlayModeChanged();

            return true;
        }
        finally {
            if (replacement != null) StopAndDisposeMode(replacement);
            _semaphoreSlimWallpaperLoadingLock.Release();
        }
    }

    private void NotifyPlayModeChanged() {
        SaveWallpaperLayout();
        try { PlayModeChanged?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { ArcLog.GetLogger<WallpaperControl>().Error(ex); }
    }

    private sealed class PlayModeContext(WallpaperControl owner, PlayModeSession session) : IWallpaperPlayModeContext {
        public bool IsPlaybackPaused => Volatile.Read(ref _playbackPaused) != 0;
        public event EventHandler? PlaybackStateChanged;
        public event EventHandler? PlayerRestoreCompleted;

        // 调用方持有模式锁，只在最终暂停状态改变时发布通知
        internal bool SetPlaybackPaused(bool paused) => Interlocked.Exchange(ref _playbackPaused, paused ? 1 : 0) != (paused ? 1 : 0);
        internal void NotifyPlaybackStateChanged() => NotifyObservers(PlaybackStateChanged);
        internal void NotifyPlayerRestoreCompleted() => NotifyObservers(PlayerRestoreCompleted);

        private void NotifyObservers(EventHandler? handlers) {
            if (handlers == null || !owner.IsCurrentPlayMode(session)) return;
            foreach (EventHandler handler in handlers.GetInvocationList()) {
                try { handler(this, EventArgs.Empty); }
                catch (Exception ex) { ArcLog.GetLogger<WallpaperControl>().Error(ex); }
            }
        }

        public Task<WallpaperModeApplyResult?> ApplyNextCandidateAsync(IWallpaperSelection selection, CancellationToken token) =>
            owner.UpdatePlayModeAsync(session, selection, token);
        public Task<bool> CompleteAsync(CancellationToken token) => owner.CompletePlayModeAsync(session, token);
        public void NotifyChanged(Exception? error = null) {
            if (!owner.IsCurrentPlayMode(session)) return;
            try { if (error != null) owner.WallpaperError?.Invoke(owner, error); }
            catch (Exception ex) { ArcLog.GetLogger<WallpaperControl>().Error(ex); }
            finally { owner.NotifyPlayModeChanged(); }
        }

        private int _playbackPaused = owner.IsTargetPlaybackPaused(session.Target) ? 1 : 0;
    }
}
