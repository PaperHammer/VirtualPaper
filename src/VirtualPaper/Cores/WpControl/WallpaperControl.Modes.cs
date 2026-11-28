using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Cores.WpControl {
    public partial class WallpaperControl {
        public PlaybackMode? GetPlayMode(IMonitor? monitor) {
            if (monitor == null || string.IsNullOrWhiteSpace(monitor.DeviceId)) return null;
            if (!_monitorManager.Monitors.Any(display => display.DeviceId == monitor.DeviceId)) return null;
            lock (_playModesLock) {
                foreach (var session in _playModes) {
                    if (session.Target.IsShared || session.Target.MonitorDeviceId == monitor.DeviceId)
                        return session.Mode.Mode;
                }
            }
            return null;
        }

        public Task<Grpc_SetWallpaperResponse> SetWallpaperAsync(
            IWpPlayerData data, IMonitor? monitor, bool isFromPreview = false, CancellationToken token = default) =>
            SetPlayModeAsync(new NormalMode(data, isFromPreview), monitor, token);

        public async Task<Grpc_SetWallpaperResponse> SetPlayModeAsync(IWallpaperPlayMode mode, IMonitor? monitor, CancellationToken token = default) {
            ArgumentNullException.ThrowIfNull(mode);
            // 让模式切换和播放器操作处于同一个保护范围
            try { await _semaphoreSlimWallpaperLoadingLock.WaitAsync(token); }
            catch { mode.Dispose(); throw; }

            PlayModeSession? session = null;
            List<PlayModeSession> previous = [];
            bool keep = false;
            try {
                if (_isDisposed || monitor == null) return new() { IsFinished = false };
                var target = WallpaperPlayTarget.Create(_userSettings.Settings.WallpaperArrangement, monitor);
                session = new(target, mode);
                lock (_playModesLock) {
                    previous = RemovePlayModeSessions(item => item.Target.Overlaps(target));
                    _playModes.Add(session);
                }

                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, mode.StoppingToken);
                var request = await mode.GetWallpaperAsync(cancellation.Token).WaitAsync(cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                var response = await ApplyWallpaperCoreAsync(request.Data, monitor, target.Arrangement, request.IsFromPreview, cancellation.Token);
                // 复制布局可能部分成功，仍需保留实际已生效内容的模式归属
                keep = _wallpapers.Any(player => !player.IsExited && target.Contains(player)
                    && (response.IsFinished || ReferenceEquals(player.Data, request.Data)));
                return response;
            }
            catch (Exception ex) {
                ArcLog.GetLogger<WallpaperControl>().Error(ex);
                WallpaperError?.Invoke(this, ex);
                return new() { IsFinished = false };
            }
            finally {
                if (session == null) StopAndDisposeMode(mode);
                else FinishPlayMode(session, previous, keep);
                _semaphoreSlimWallpaperLoadingLock.Release();
            }
        }

        private void FinishPlayMode(PlayModeSession session, IReadOnlyList<PlayModeSession> previous, bool keep) {
            var players = _wallpapers.ToArray();
            List<IWallpaperPlayMode> release;
            lock (_playModesLock) {
                release = CompletePlayModeBindings(session, previous, keep, players);
            }
            // 停止模式可能触发取消回调，统一放到锁外执行
            foreach (var mode in release) StopAndDisposeMode(mode);
        }

        private List<IWallpaperPlayMode> CompletePlayModeBindings(
            PlayModeSession session, IReadOnlyList<PlayModeSession> previous, bool hasActivePlayers, IWpPlayer[] players) {
            session.IsStarting = false;

            // 目标已关闭或被接管：回收本次及旧模式，不再恢复旧绑定
            if (!_playModes.Contains(session))
                return [session.Mode, .. previous.Select(item => item.Mode)];

            // 新模式已有内容生效且未取消：保留新绑定，只回收旧模式对象
            if (hasActivePlayers && !session.Mode.StoppingToken.IsCancellationRequested)
                return [.. previous.Select(item => item.Mode)];

            // 新模式未保留：移除本次绑定，尝试恢复仍有存活播放器的旧模式
            _playModes.Remove(session);
            List<IWallpaperPlayMode> release = [session.Mode];
            foreach (var item in previous) {
                bool canRestore = !item.Mode.StoppingToken.IsCancellationRequested
                    && players.Any(player => !player.IsExited && item.Target.Contains(player));
                if (canRestore) _playModes.Add(item);
                else release.Add(item.Mode);
            }
            return release;
        }

        // 统一停止入口：显式选择全部、指定目标或仅失效会话，锁外取消和释放模式
        private bool StopPlayModes(PlayModeStopScope scope, IMonitor? monitor = null) {
            string? monitorId = monitor?.DeviceId;
            IWpPlayer[] players = scope == PlayModeStopScope.InvalidOnly ? _wallpapers.ToArray() : [];
            Predicate<PlayModeSession> matches = scope switch {
                PlayModeStopScope.All => static _ => true,
                PlayModeStopScope.Target when string.IsNullOrWhiteSpace(monitorId) =>
                    throw new ArgumentException("A valid monitor is required for the target scope.", nameof(monitor)),
                PlayModeStopScope.Target => item => item.Target.IsShared || item.Target.MonitorDeviceId == monitorId,
                PlayModeStopScope.InvalidOnly => item => IsPlayModeInvalid(item, players),
                _ => throw new ArgumentOutOfRangeException(nameof(scope)),
            };
            List<PlayModeSession> stopped;
            lock (_playModesLock) {
                stopped = RemovePlayModeSessions(matches);
            }
            foreach (var item in stopped) StopAndDisposeMode(item.Mode);
            return stopped.Any(item => item.Target.IsShared);
        }

        // 调用方持有模式锁，一次遍历移除匹配会话并保留快照供恢复或释放
        private List<PlayModeSession> RemovePlayModeSessions(Predicate<PlayModeSession> matches) {
            List<PlayModeSession> removed = [];
            _playModes.RemoveAll(session => {
                if (!matches(session)) return false;
                removed.Add(session);
                return true;
            });
            return removed;
        }

        private bool IsPlayModeInvalid(PlayModeSession session, IWpPlayer[] players) {
            if (_monitorManager.Monitors.Count == 0) return true;

            bool targetAvailable = session.Target.IsShared
                || _monitorManager.Monitors.Any(display => display.DeviceId == session.Target.MonitorDeviceId);
            if (!targetAvailable) return true;

            // 目前“没有播放器就自动回收”只适用于普通模式。其他模式可能有合法的等待阶段
            if (session.IsStarting || session.Mode.Mode != PlaybackMode.Normal) return false;

            return !players.Any(player => !player.IsExited && session.Target.Contains(player));
        }

        private bool IsCurrentPlayMode(PlayModeSession session) {
            lock (_playModesLock) return _playModes.Contains(session);
        }

        private PlayModeSession? FindPlayMode(IWpPlayer player) {
            lock (_playModesLock) return _playModes.FirstOrDefault(item => item.Target.Contains(player));
        }

        private static void StopAndDisposeMode(IWallpaperPlayMode mode) {
            try { mode.Stop(); }
            catch (Exception ex) { ArcLog.GetLogger<WallpaperControl>().Error(ex); }
            try { mode.Dispose(); }
            catch (Exception ex) { ArcLog.GetLogger<WallpaperControl>().Error(ex); }
        }

        private enum PlayModeStopScope {
            All,
            Target,
            InvalidOnly,
        }

        private sealed class PlayModeSession(WallpaperPlayTarget target, IWallpaperPlayMode mode) {
            internal WallpaperPlayTarget Target { get; } = target;
            internal IWallpaperPlayMode Mode { get; } = mode;
            internal bool IsStarting { get; set; } = true;
        }

        private readonly object _playModesLock = new();
        private readonly List<PlayModeSession> _playModes = [];
    }
}
