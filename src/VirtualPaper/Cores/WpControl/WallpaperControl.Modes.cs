using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Cores.WpControl {
    public partial class WallpaperControl {
        public event EventHandler? PlayModeChanged;

        public bool HasPlayModes { get { lock (_playModesLock) return !_isDisposed && _playModes.Count > 0; } }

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

        public async Task<Grpc_SetWallpaperResponse> SetWallpaperAsync(WallpaperModeRequest request, IMonitor? monitor, CancellationToken token = default) {
            token.ThrowIfCancellationRequested();
            if (_isDisposed || monitor == null) return new() { IsFinished = false };
            WallpaperModeTargetScope target;
            try { target = WallpaperModeTargetScope.Create(_userSettings.Settings.WallpaperArrangement, monitor); }
            catch (ArgumentException ex) {
                ArcLog.GetLogger<WallpaperControl>().Error(ex);
                WallpaperError?.Invoke(this, ex);
                return new() { IsFinished = false };
            }
            // 恢复请求的布局与当前目标不一致时，拒绝按旧布局恢复，避免覆盖用户的新选择
            if (request is WallpaperModeRequest.Restore restore && restore.Target.Arrangement != target.Arrangement)
                return new() { IsFinished = false };

            using var pending = new PendingPlayRequest(target, token);
            List<PendingPlayRequest> superseded;
            lock (_playModesLock) {
                if (_isDisposed) return new() { IsFinished = false };
                superseded = RemovePendingPlayRequests(item => item.Target.Overlaps(target));
                _pendingPlayRequests.Add(pending);
            }
            foreach (var item in superseded) item.Cancel();
            try {
                var creation = _playModeFactory.CreateAsync(request, pending.Token);
                IWallpaperPlayMode mode;
                try { mode = await creation.WaitAsync(pending.Token); }
                catch (OperationCanceledException) when (pending.Token.IsCancellationRequested) {
                    // 工厂可能忽略取消并稍后返回，仍需接收并释放无人接管的模式
                    _ = ReleaseUnclaimedModeAsync(creation);
                    throw;
                }
                return await ApplyPlayModeAsync(mode, monitor, pending);
            }
            catch (OperationCanceledException) when (pending.Token.IsCancellationRequested && !token.IsCancellationRequested) {
                return new() { IsFinished = false };
            }
            finally {
                lock (_playModesLock) _pendingPlayRequests.Remove(pending);
            }
        }

        private static async Task ReleaseUnclaimedModeAsync(Task<IWallpaperPlayMode> creation) {
            try { StopAndDisposeMode(await creation.ConfigureAwait(false)); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ArcLog.GetLogger<WallpaperControl>().Error(ex); }
        }

        private async Task<Grpc_SetWallpaperResponse> ApplyPlayModeAsync(IWallpaperPlayMode mode, IMonitor monitor, PendingPlayRequest pending) {
            ArgumentNullException.ThrowIfNull(mode);
            var token = pending.Token;
            // 让模式切换和播放器操作处于同一个保护范围
            try { await _semaphoreSlimWallpaperLoadingLock.WaitAsync(token); }
            catch { StopAndDisposeMode(mode); throw; }

            PlayModeSession? session = null;
            List<PlayModeSession> previous = [];
            WallpaperApplyContext? applyContext = null;

            try {
                if (_isDisposed || pending.Target.Arrangement != _userSettings.Settings.WallpaperArrangement)
                    return new() { IsFinished = false };
                var target = pending.Target;
                lock (_playModesLock) {
                    if (!_pendingPlayRequests.Remove(pending) || token.IsCancellationRequested)
                        return new() { IsFinished = false };
                    // 从待处理请求交接为播放会话，关闭操作始终能找到其中一个
                    session = new PlayModeSession(target, mode);
                    previous = RemovePlayModeSessions(item => item.Target.Overlaps(target));
                    _playModes.Add(session);
                }

                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, mode.StoppingToken);
                applyContext = new WallpaperApplyContext(this, target, monitor);
                if (mode is IWallpaperPlayModeApplier modeApplier)
                    await modeApplier.ApplyFirstWallpaperAsync(applyContext, cancellation.Token).WaitAsync(cancellation.Token);
                else await applyContext.ApplyNextCandidateAsync(new ModeWallpaperSelection(mode), cancellation.Token);
                return applyContext.Response;
            }
            catch (Exception ex) {
                ArcLog.GetLogger<WallpaperControl>().Error(ex);
                WallpaperError?.Invoke(this, ex);
                return new() { IsFinished = false };
            }
            finally {
                try {
                    if (session == null) StopAndDisposeMode(mode);
                    else {
                        bool hasAppliedPlayers = applyContext?.HasAppliedPlayers == true;
                        FinishPlayMode(session, previous, hasAppliedPlayers);
                        // 模式至少有一个播放器生效且会话仍有效时，才启动模式提供的后台任务
                        if (hasAppliedPlayers && IsCurrentPlayMode(session) && mode is IWallpaperPlayModeRunner runner) {
                            // 同一把锁内读取暂停快照并登记上下文，避免漏掉并发的策略更新
                            lock (_playModesLock) session.Context = new PlayModeContext(this, session);
                            runner.Initialize(session.Context, applyContext!.ModeResult);
                            session.BackgroundTask = Task.Run(() => RunPlayModeAsync(mode, runner));
                        }
                        NotifyPlayModeChanged();
                    }
                }
                finally { _semaphoreSlimWallpaperLoadingLock.Release(); }
            }
        }

        // 普通单次应用复用模式的取片入口，不将延迟执行逻辑作为委托跨层传递
        private sealed class ModeWallpaperSelection(IWallpaperPlayMode mode) : IWallpaperSelection {
            public async Task<WallpaperPlayRequest?> PrepareAsync(CancellationToken token) => await mode.GetWallpaperAsync(token);
        }

        // 外层已持有播放器锁；首次应用只准备和应用一次，重试由模式决定
        private sealed class WallpaperApplyContext(WallpaperControl owner, WallpaperModeTargetScope target, IMonitor monitor) : IWallpaperApplyContext {
            internal Grpc_SetWallpaperResponse Response { get; private set; } = new() { IsFinished = false };
            internal WallpaperModeApplyResult ModeResult { get; private set; } = new(false, string.Empty);
            internal bool HasAppliedPlayers { get; private set; }

            public async Task<WallpaperModeApplyResult?> ApplyNextCandidateAsync(IWallpaperSelection selection, CancellationToken token) {
                var request = await selection.PrepareAsync(token).WaitAsync(token);
                token.ThrowIfCancellationRequested();
                if (request == null) return null;
                var data = request.Value.Data;
                Response = await owner.ApplyWallpaperCoreAsync(data, monitor, target.Arrangement, request.Value.IsFromPreview, token);
                // 复制布局可能部分成功，仍需保留实际已生效内容的模式归属
                HasAppliedPlayers = owner._wallpapers.Any(player => !player.IsExited && target.Contains(player)
                    && (Response.IsFinished || ReferenceEquals(player.Data, data)));
                ModeResult = new(Response.IsFinished, HasAppliedPlayers ? data.WallpaperUid : string.Empty);
                return ModeResult;
            }
        }

        private void FinishPlayMode(PlayModeSession session, IReadOnlyList<PlayModeSession> previous, bool hasAppliedPlayers) {
            var players = _wallpapers.ToArray();
            List<IWallpaperPlayMode> release;
            lock (_playModesLock) {
                release = CompletePlayModeBindings(session, previous, hasAppliedPlayers, players);
            }
            // 停止模式可能触发取消回调，统一放到锁外执行
            foreach (var mode in release) StopAndDisposeMode(mode);
        }

        private List<IWallpaperPlayMode> CompletePlayModeBindings(
            PlayModeSession session, IReadOnlyList<PlayModeSession> previous, bool hasAppliedPlayers, IWpPlayer[] players) {
            session.IsStarting = false;

            // 目标已关闭或被接管：回收本次及旧模式，不再恢复旧绑定
            if (!_playModes.Contains(session))
                return [session.Mode, .. previous.Select(item => item.Mode)];

            // 新模式已有内容生效且未取消：保留新绑定，只回收旧模式对象
            if (hasAppliedPlayers && !session.Mode.StoppingToken.IsCancellationRequested)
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
            Predicate<WallpaperModeTargetScope> matchesTarget = scope switch {
                PlayModeStopScope.All => static _ => true,
                PlayModeStopScope.Target when string.IsNullOrWhiteSpace(monitorId) =>
                    throw new ArgumentException("A valid monitor is required for the target scope.", nameof(monitor)),
                PlayModeStopScope.Target => target => target.IsShared || target.MonitorDeviceId == monitorId,
                PlayModeStopScope.InvalidOnly => target => !IsPlayTargetAvailable(target),
                _ => throw new ArgumentOutOfRangeException(nameof(scope)),
            };
            List<PlayModeSession> stopped;
            List<PendingPlayRequest> pending;
            lock (_playModesLock) {
                pending = RemovePendingPlayRequests(item => matchesTarget(item.Target));
                stopped = RemovePlayModeSessions(item => scope == PlayModeStopScope.InvalidOnly
                    ? IsPlayModeInvalid(item, players) : matchesTarget(item.Target));
            }
            foreach (var item in pending) item.Cancel();
            foreach (var item in stopped) StopAndDisposeMode(item.Mode);
            if (stopped.Count > 0) NotifyPlayModeChanged();
            return stopped.Any(item => item.Target.IsShared);
        }

        private List<PendingPlayRequest> RemovePendingPlayRequests(Predicate<PendingPlayRequest> matches) {
            List<PendingPlayRequest> removed = [];
            _pendingPlayRequests.RemoveAll(item => {
                if (!matches(item)) return false;
                removed.Add(item);
                return true;
            });
            return removed;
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
            if (!IsPlayTargetAvailable(session.Target)) return true;

            // 目前“没有播放器就自动回收”只适用于普通模式。其他模式可能有合法的等待阶段
            if (session.IsStarting || session.Mode.Mode != PlaybackMode.Normal) return false;

            return !players.Any(player => !player.IsExited && session.Target.Contains(player));
        }

        private bool IsPlayTargetAvailable(WallpaperModeTargetScope target) => _monitorManager.Monitors.Count > 0
            && (target.IsShared || _monitorManager.Monitors.Any(display => display.DeviceId == target.MonitorDeviceId));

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

        private sealed class PlayModeSession(WallpaperModeTargetScope target, IWallpaperPlayMode mode) {
            internal WallpaperModeTargetScope Target { get; } = target;
            internal IWallpaperPlayMode Mode { get; } = mode;
            internal bool IsStarting { get; set; } = true;
            internal Task? BackgroundTask { get; set; }
            internal PlayModeContext? Context { get; set; }
        }

        private sealed class PendingPlayRequest : IDisposable {
            internal PendingPlayRequest(WallpaperModeTargetScope target, CancellationToken token) {
                Target = target;
                _cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                Token = _cancellation.Token;
            }

            internal WallpaperModeTargetScope Target { get; }
            internal CancellationToken Token { get; }

            internal void Cancel() {
                lock (_lifecycleLock) {
                    if (_disposed) return;
                    try { _cancellation.Cancel(); }
                    catch (Exception ex) { ArcLog.GetLogger<WallpaperControl>().Error(ex); }
                }
            }

            public void Dispose() {
                lock (_lifecycleLock) {
                    if (_disposed) return;
                    _disposed = true;
                    _cancellation.Dispose();
                }
            }

            private readonly CancellationTokenSource _cancellation;
            private readonly object _lifecycleLock = new();
            private bool _disposed;
        }

        private readonly IWallpaperPlayModeFactory _playModeFactory;
        private readonly object _playModesLock = new();
        private readonly List<PlayModeSession> _playModes = [];
        private readonly List<PendingPlayRequest> _pendingPlayRequests = [];
    }
}
