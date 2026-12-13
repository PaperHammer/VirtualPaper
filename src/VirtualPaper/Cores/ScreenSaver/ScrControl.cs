using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Cores.AppUpdate;
using VirtualPaper.Cores.Players.Web;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Services.Interfaces;
using VirtualPaper.Utils.Interfcaes;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Cores.SystemAudio;

namespace VirtualPaper.Cores.ScreenSaver {
    public partial class ScrControl : IScrControl {
        public bool IsRunning { get { lock (_lifecycleLock) return _session?.IsReady == true; } }
        public event EventHandler? RunningChanged;

        public ScrControl(IUserSettingsService userSettings,
            IRawInputMsg msgWindow, IDispatcherTimer dispatcherTimer, INativeService nativeService,
            IProcessLauncher processLauncher, IJobService jobService, ScreenSaverPlaybackFactory playbackFactory, IMonitorManager monitors,
            IScreenSaverEnvironment environment, TimeProvider? timeProvider = null, ISystemAudioSource? systemAudio = null) {
            _userSettings = userSettings;
            _msgWindow = msgWindow;
            _nativeService = nativeService;
            _processLauncher = processLauncher;
            _jobService = jobService;
            _playbackFactory = playbackFactory;
            _monitors = monitors;
            _environment = environment;
            _systemAudio = systemAudio;
            _monitors.MonitorUpdated += Monitors_Updated;
            _dispatcherTimer = dispatcherTimer;
            _timeProvider = timeProvider ?? TimeProvider.System;
            foreach (var proc in userSettings.Settings.WhiteListScr) _scrWhiteListProcState[proc.ProcName] = false;
            // 依赖初始化完成后再订阅，避免构造期间的通知访问尚未赋值的定时器
            _msgWindow.UserActivity += MsgWindow_UserActivity;
            _environment.AvailabilityChanged += Environment_AvailabilityChanged;
        }

        public async Task StartAsync() {
            using var request = new CancellationTokenSource();
            var token = request.Token;
            lock (_lifecycleLock) {
                if (_isDisposed) return;
                _startRequest?.Cancel();
                _startRequest = request;
            }
            try {
                await UpdateLock.WaitAllAsync(token);
                lock (_lifecycleLock) {
                    // 等待更新期间可能已关闭屏保或释放服务，旧的启动请求不能重新启用它
                    if (_isDisposed || !ReferenceEquals(_startRequest, request)) return;
                    _enabled = _userSettings.Settings.IsScreenSaverOn;
                    _isRunningLock = _userSettings.Settings.IsRunningLock;
                    RestartTimer();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally {
                lock (_lifecycleLock) {
                    if (ReferenceEquals(_startRequest, request)) _startRequest = null;
                }
            }
        }

        public void Stop() {
            lock (_lifecycleLock) {
                _enabled = false;
                _startRequest?.Cancel();
                _startRequest = null;
                StopTimerTask();
                if (_session is { } session) StopProc(session, lockWorkstation: false);
            }
            ArcLog.GetLogger<ScrControl>().Info("ScreenSaver idle timer disabled.");
        }

        public async Task<bool> PreviewAsync(CancellationToken token = default) {
            await UpdateLock.WaitAllAsync(token);
            ProcessSession session;
            lock (_lifecycleLock) {
                token.ThrowIfCancellationRequested();
                if (_isDisposed || App.IsShuttingDown || !_environment.IsAvailable || _session != null) return false;
                session = StartPlayback(isPreview: true);
            }
            try { return await session.Ready.Task.WaitAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) {
                lock (_lifecycleLock) {
                    if (ReferenceEquals(_session, session)) StopProc(session, lockWorkstation: false);
                }
                throw;
            }
        }

        public void ChangeLockStatu(bool isLock) { lock (_lifecycleLock) _isRunningLock = isLock; }
        public void AddToWhiteList(string procName) => _scrWhiteListProcState[procName] = false;
        public void RemoveFromWhiteList(string procName) => _scrWhiteListProcState.Remove(procName, out _);

        // 以下计时和进程状态转换均由 _lifecycleLock 串行保护
        private void RestartTimer() {
            if (_isDisposed || !_enabled || !_environment.IsAvailable || !_userSettings.Settings.IsScreenSaverOn || App.IsShuttingDown || _session != null || _isTiming) return;
            _lastActivityTimestamp = _timeProvider.GetTimestamp();
            _msgWindow.ResetActivityBaseline();
            StartTimer(TimeSpan.FromMinutes(_userSettings.Settings.WaitingTime));
        }

        private void StartTimer(TimeSpan delay) {
            _dispatcherTimer.Interval = delay;
            _dispatcherTimer.Tick += DispatcherTimer_Tick;
            _dispatcherTimer.Start();
            _isTiming = true;
        }

        private void StopTimerTask() {
            _dispatcherTimer.Tick -= DispatcherTimer_Tick;
            _dispatcherTimer.Stop();
            _isTiming = false;
        }

        private void MsgWindow_UserActivity(object? sender, EventArgs e) {
            lock (_lifecycleLock) {
                if (_isDisposed || (!_enabled && _session == null) || !_environment.IsAvailable) return;
                // 高频输入只更新活动时间，由下一次 Tick 计算剩余等待，不反复启停定时器，原定时器到点后，才计算剩余时间
                _lastActivityTimestamp = _timeProvider.GetTimestamp();
                if (_session is { } session) {
                    // 启动中取消、预览、禁用和异常退出不锁屏；自动屏保已显示时按用户设置锁屏
                    StopProc(session, lockWorkstation: !session.IsPreview && session.IsReady && _isRunningLock);
                }
                else RestartTimer();
            }
        }

        // 自动触发只接受明确可用的状态，查询失败时重新等待，不影响手动预览
        private bool CanStartAutomatically() {
            if (_isDisposed || !_enabled || !_environment.IsAvailable || !_userSettings.Settings.IsScreenSaverOn || App.IsShuttingDown) return false;
            try {
                if (_nativeService.SHQueryUserNotificationState(out var state) != 0
                    || state is not (Native.QUERY_USER_NOTIFICATION_STATE.QUNS_ACCEPTS_NOTIFICATIONS
                        or Native.QUERY_USER_NOTIFICATION_STATE.QUNS_QUIET_TIME)) return false;
                var hwnd = _nativeService.GetForegroundWindow();
                if (hwnd == 0 || _nativeService.GetWindowThreadProcessId(hwnd, out int processId) == 0 || processId <= 0) return false;
                string name = _nativeService.GetProcessNameById(processId);
                return !string.IsNullOrWhiteSpace(name) && !_scrWhiteListProcState.ContainsKey(name);
            }
            catch (Exception ex) {
                ArcLog.GetLogger<ScrControl>().Warn($"Could not evaluate automatic ScreenSaver conditions: {ex.Message}");
                return false;
            }
        }

        private void DispatcherTimer_Tick(object? sender, EventArgs e) {
            lock (_lifecycleLock) {
                StopTimerTask();
                if (_isDisposed || !_enabled || !_environment.IsAvailable || !_userSettings.Settings.IsScreenSaverOn || _session != null) return;
                try {
                    // 原定时器到点后，才计算剩余时间
                    // 使用单调时间判断实际空闲时长，不受系统日期或时区调整影响
                    var remaining = TimeSpan.FromMinutes(_userSettings.Settings.WaitingTime) - _timeProvider.GetElapsedTime(_lastActivityTimestamp);
                    if (remaining > TimeSpan.Zero) { StartTimer(remaining); return; }
                    if (!CanStartAutomatically()) { RestartTimer(); return; }
                    StartPlayback(isPreview: false);
                }
                catch (Exception ex) {
                    ArcLog.GetLogger<ScrControl>().Error($"ScreenSaver startup failed: {ex.Message}");
                    if (_session is { } session) CleanupProc(session);
                    RestartTimer();
                }
            }
        }

        // 自动触发与手动预览共用素材选择、播放和清理；预览不改变自动启用与锁屏配置
        private ProcessSession StartPlayback(bool isPreview) {
            if (_isTiming) StopTimerTask();
            try {
                _msgWindow.ResetActivityBaseline();
                var session = new ProcessSession(this, isPreview);
                _session = session;
                session.PlaybackTask = RunPlaybackAsync(session);
                return session;
            }
            catch { RestartTimer(); throw; }
        }

        private async Task RunPlaybackAsync(ProcessSession session) {
            try {
                var mode = await _playbackFactory.CreateAsync(session.Token).ConfigureAwait(false);
                if (mode == null) return;
                // 模式工厂可能在取消后才返回，仍需释放尚未被会话接管的实例
                if (session.Token.IsCancellationRequested) { mode.Stop(); mode.Dispose(); return; }
                session.KeepOnContentFailure = mode is IWallpaperPlayModeApplier;
                await new ScreenSaverPlaybackSession(mode, session).RunAsync(session.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (session.Token.IsCancellationRequested) { }
            catch (Exception ex) { ArcLog.GetLogger<ScrControl>().Error($"ScreenSaver playback failed: {ex.Message}"); }
            finally {
                lock (_lifecycleLock) {
                    if (ReferenceEquals(_session, session)) StopProc(session, lockWorkstation: false);
                }
                lock (_lifecycleLock) {
                    session.PlaybackFinished = true;
                    if (session.Cleaned) session.Lifetime.Dispose();
                }
            }
        }

        private async Task<bool> ShowContentAsync(ProcessSession session, IWpPlayerData data, CancellationToken token) {
            // 指定壁纸与轮播候选共用此入口，文件读取在生命周期锁外完成
            data = await _playbackFactory.LoadPlaybackDataAsync(data, token).ConfigureAwait(false);
            Task<bool> ready;
            lock (_lifecycleLock) {
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(_session, session) || session.IsStopping) return false;
                if (!session.Launched) {
                    // 异步准备期间前台场景可能变化；只复核首次启动，不干扰已启动屏保的轮播更新
                    if (!_environment.IsAvailable || App.IsShuttingDown || (!session.IsPreview && !CanStartAutomatically())) {
                        StopProc(session, lockWorkstation: false);
                        return false;
                    }
                    try { LaunchProc(session, data); }
                    catch { CleanupProc(session); RestartTimer(); throw; }
                    ready = session.InitialReady.Task;
                }
                else {
                    var request = new WallpaperUpdateRequest();
                    session.Update = request;
                    _processLauncher.WriteStdin(JsonSerializer.Serialize(new VirtualPaperUpdateCmd {
                        RequestId = request.Id, Args = new PlayerWebSrartArgs(data, false, Settings: _userSettings.Settings).ToJson(),
                    }, IpcMessageContext.Default.IpcMessage));
                    ready = request.WaitAsync(token);
                }
            }
            return await ready.WaitAsync(token).ConfigureAwait(false);
        }

        private void LaunchProc(ProcessSession session, IWpPlayerData data) {
            session.DisplayLayout = JsonSerializer.Serialize(_playbackFactory.GetDisplayLayout(), ScreenSaverDisplayContext.Default.ScreenSaverDisplayLayout);
            var startInfo = BuildStartInfo(data, session.DisplayLayout);
            if (session.KeepOnContentFailure) startInfo.ArgumentList.Add("--keep-on-load-failure");
            session.Exited = (_, _) => Proc_Exited(session);
            session.Output = (_, e) => Proc_OutputDataReceived(session, e);
            _processLauncher.Exited += session.Exited;
            _processLauncher.OutputDataReceived += session.Output;
            _processLauncher.Launch(startInfo);
            session.Launched = true;
            // Launch 中进程可能已退出，不能继续登记过期会话
            if (!ReferenceEquals(_session, session)) return;
            session.ProcessId = _processLauncher.ProcessId;
            // Job 随 Core 退出而关闭，未受保护的屏保不能继续启动
            if (!_jobService.AddProcess(session.ProcessId, PluginName.ScrSaver))
                throw new InvalidOperationException("Could not register the screen saver process with its lifetime job.");
            SetProcessTimeout(session, TimeSpan.FromSeconds(50));
            _processLauncher.BeginOutputReadLine();
            ArcLog.GetLogger<ScrControl>().Info("ScreenSaver launched.");
        }

        private void StopProc(ProcessSession session, bool lockWorkstation) {
            if (session.IsStopping) return;
            session.IsStopping = true;
            session.Audio?.Dispose();
            session.Ready.TrySetResult(false);
            session.Lifetime.Cancel();
            if (!session.Launched) { CleanupProc(session); RestartTimer(); return; }
            ArcLog.GetLogger<ScrControl>().Info("Requesting ScreenSaver stop...");
            SetProcessTimeout(session, TimeSpan.FromSeconds(5));
            try {
                _processLauncher.WriteStdin(JsonSerializer.Serialize(new VirtualPaperCloseCmd(), IpcMessageContext.Default.IpcMessage));
            }
            catch (Exception ex) {
                ArcLog.GetLogger<ScrControl>().Error($"ScreenSaver close request failed: {ex.Message}");
                CleanupProc(session);
                RestartTimer();
            }
            if (lockWorkstation) _nativeService.LockWorkStation();
        }

        private void ProcessTimedOut(ProcessSession session) {
            lock (_lifecycleLock) {
                if (!ReferenceEquals(_session, session)) return;
                ArcLog.GetLogger<ScrControl>().Warn(session.IsStopping ? "ScreenSaver did not exit after the close request." : "ScreenSaver startup timed out.");
                if (!session.IsStopping) StopProc(session, lockWorkstation: false);
                else { CleanupProc(session); RestartTimer(); }
            }
        }

        private void Proc_Exited(ProcessSession session) {
            lock (_lifecycleLock) {
                if (!ReferenceEquals(_session, session)) return;
                CleanupProc(session, processExited: true);
                RestartTimer();
            }
        }

        private void SetProcessTimeout(ProcessSession session, TimeSpan delay) {
            session.Timeout?.Dispose();
            session.Timeout = _timeProvider.CreateTimer(_ => ProcessTimedOut(session), null, delay, Timeout.InfiniteTimeSpan);
        }

        private void CleanupProc(ProcessSession session, bool processExited = false) {
            if (session.Cleaned) return;
            session.IsStopping = true;
            session.Audio?.Dispose();
            session.Lifetime.Cancel();
            session.InitialReady.TrySetCanceled(session.Token);
            session.Ready.TrySetResult(false);
            session.Update?.Fail();
            if (!processExited) {
                try { _processLauncher.Kill(); }
                catch (Exception ex) { ArcLog.GetLogger<ScrControl>().Error($"ScreenSaver cleanup failed: {ex.Message}"); }
                // Kill 可能同步触发退出回调，已完成清理的会话不能再次访问取消源
                if (session.Cleaned) return;
                try { processExited = !session.Launched || _processLauncher.HasExited; }
                catch (Exception ex) { ArcLog.GetLogger<ScrControl>().Error($"Could not confirm ScreenSaver exit: {ex.Message}"); }
                if (!processExited) {
                    // 终止请求不等于进程已退出；保留会话和退出订阅，防止再次启动全屏窗口
                    SetProcessTimeout(session, TimeSpan.FromSeconds(5));
                    return;
                }
            }
            // 未就绪的全屏窗口也可能触发前台暂停规则，进程退出后同样需要重新评估
            bool refreshPlayback = session.IsReady || session.Launched;
            _processLauncher.OutputDataReceived -= session.Output;
            _processLauncher.Exited -= session.Exited;
            session.Timeout?.Dispose();
            _session = null;
            session.Cleaned = true;
            if (session.PlaybackFinished) session.Lifetime.Dispose();
            if (refreshPlayback) NotifyRunningChanged();
            if (session.ProcessId > 0 && !App.IsShuttingDown) _jobService.StopPlugin(session.ProcessId);
            if (_isDisposed) _processLauncher.Dispose();
        }

        private void Proc_OutputDataReceived(ProcessSession session, ProcessOutputEventArgs e) {
            if (string.IsNullOrEmpty(e.Data)) return;
            IpcMessage? message;
            try { message = JsonSerializer.Deserialize(e.Data, IpcMessageContext.Default.IpcMessage); }
            catch (JsonException ex) { ArcLog.GetLogger<ScrControl>().Warn($"Invalid ScreenSaver message: {ex.Message}"); return; }
            if (message is VirtualPaperAudioSubscription or VirtualPaperAudioAcknowledgement) {
                lock (_lifecycleLock) {
                    if (!ReferenceEquals(_session, session) || session.IsStopping) return;
                    if (message is VirtualPaperAudioSubscription && _systemAudio != null)
                        session.Audio ??= new SystemAudioIpcPublisher(_systemAudio, command => {
                            if (!session.Token.IsCancellationRequested)
                                _processLauncher.WriteStdin(JsonSerializer.Serialize(command, IpcMessageContext.Default.IpcMessage));
                        });
                    session.Audio?.Handle(message);
                }
                return;
            }
            ArcLog.GetLogger<ScrControl>().Info($"ScreenSaver: {e.Data}");
            if (message is not VirtualPaperMessageWallpaperLoaded loaded) return;
            lock (_lifecycleLock) {
                if (!ReferenceEquals(_session, session) || session.IsStopping) return;
                if (loaded.RequestId != null) {
                    if (session.Update?.Complete(loaded.RequestId, loaded.Success) == true && loaded.Success) MarkSessionReady(session);
                    return;
                }
                if (session.InitialReady.Task.IsCompleted) {
                    if (!loaded.Success && session.IsReady) StopProc(session, lockWorkstation: false);
                    return;
                }
                session.Timeout?.Dispose();
                session.Timeout = null;
                if (loaded.Success) MarkSessionReady(session);
                session.InitialReady.TrySetResult(loaded.Success);
                if (!loaded.Success && !session.IsReady && !session.KeepOnContentFailure) StopProc(session, lockWorkstation: false);
            }
        }

        private void MarkSessionReady(ProcessSession session) {
            if (session.IsReady) return;
            session.IsReady = true;
            session.Ready.TrySetResult(true);
            NotifyRunningChanged();
        }

        // 仅通知运行状态变化，协调器的回调只排队，桌面策略不在生命周期锁内执行
        private void NotifyRunningChanged() {
            var handlers = RunningChanged;
            if (handlers == null) return;
            foreach (EventHandler handler in handlers.GetInvocationList()) {
                try { handler(this, EventArgs.Empty); }
                catch (Exception ex) { ArcLog.GetLogger<ScrControl>().Error(ex); }
            }
        }

        private void Environment_AvailabilityChanged(object? sender, EventArgs args) {
            lock (_lifecycleLock) {
                if (_isDisposed) return;
                if (!_environment.IsAvailable) {
                    StopTimerTask();
                    // 临时不可见只结束当前会话，不禁用设置，也不因系统通知再次锁屏
                    if (_session is { } session) StopProc(session, lockWorkstation: false);
                }
                else RestartTimer(); // 从完整空闲时长重新计时；退出中的进程由原有清理流程接续
            }
        }

        private void Monitors_Updated(object? sender, EventArgs args) {
            lock (_lifecycleLock) {
                if (_isDisposed || _session is not { Launched: true, IsStopping: false } session) return;
                var layout = _playbackFactory.GetDisplayLayout();
                string json = JsonSerializer.Serialize(layout, ScreenSaverDisplayContext.Default.ScreenSaverDisplayLayout);
                if (json == session.DisplayLayout) return;
                try {
                    _processLauncher.WriteStdin(JsonSerializer.Serialize(new VirtualPaperScreenSaverDisplaysCmd { Layout = layout }, IpcMessageContext.Default.IpcMessage));
                    session.DisplayLayout = json;
                }
                catch (Exception ex) {
                    ArcLog.GetLogger<ScrControl>().Error(ex);
                    StopProc(session, lockWorkstation: false);
                }
            }
        }

        private ProcessStartInfo BuildStartInfo(IWpPlayerData data, string displays) {
            string workingDir = Path.Combine(AppContext.BaseDirectory, Constants.WorkingDir.ScrSaver);
            var info = new ProcessStartInfo {
                FileName = Path.Combine(workingDir, Constants.ModuleName.ScrSaver),
                RedirectStandardInput = true, RedirectStandardOutput = true,
                UseShellExecute = false, WorkingDirectory = workingDir,
            };
            // ArgumentList 负责逐项转义，路径和 JSON 不需要手工拼接引号
            foreach (string argument in new[] { "--file-path", data.FilePath, "--wallpaper-type", data.RType.ToString(),
                "--effect", _userSettings.Settings.ScreenSaverEffect.ToString(), "--startup-data",
                new PlayerWebSrartArgs(data, IsPreview: false, Settings: _userSettings.Settings).ToJson(), "--displays", displays }) info.ArgumentList.Add(argument);
            return info;
        }

        public void Dispose() {
            lock (_lifecycleLock) {
                if (_isDisposed) return;
                _isDisposed = true;
                _environment.AvailabilityChanged -= Environment_AvailabilityChanged;
                _monitors.MonitorUpdated -= Monitors_Updated;
                _enabled = false;
                _startRequest?.Cancel();
                _startRequest = null;
                StopTimerTask();
                if (_session is { } session) CleanupProc(session);
                else _processLauncher.Dispose(); // 添加 else 避免屏保尚未退出，就把跟踪它的进程对象释放掉
                _msgWindow.UserActivity -= MsgWindow_UserActivity;
            }
            GC.SuppressFinalize(this);
        }

        private sealed class ProcessSession : IScreenSaverPlayer {
            public ProcessSession(ScrControl owner, bool isPreview) { _owner = owner; IsPreview = isPreview; Token = Lifetime.Token; }
            public bool IsPreview { get; }
            // 整个会话首次就绪，轮播首项失败后继续尝试时不能提前报告预览失败
            public TaskCompletionSource<bool> Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public CancellationTokenSource Lifetime { get; } = new();
            public CancellationToken Token { get; }
            public Task PlaybackTask = Task.CompletedTask;
            public TaskCompletionSource<bool> InitialReady { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public WallpaperUpdateRequest? Update;
            public SystemAudioIpcPublisher? Audio;
            public bool Launched;
            public string? DisplayLayout;
            public bool KeepOnContentFailure, PlaybackFinished, Cleaned;
            public Task<bool> ShowAsync(IWpPlayerData data, CancellationToken token) => _owner.ShowContentAsync(this, data, token);
            public void Close() { lock (_owner._lifecycleLock) { if (ReferenceEquals(_owner._session, this)) _owner.StopProc(this, lockWorkstation: false); } }
            private readonly ScrControl _owner;
            public EventHandler? Exited;
            public EventHandler<ProcessOutputEventArgs>? Output;
            public ITimer? Timeout;
            public int ProcessId;
            public bool IsReady;
            public bool IsStopping;
        }

        private readonly IProcessLauncher _processLauncher;
        private readonly IJobService _jobService;
        private readonly ScreenSaverPlaybackFactory _playbackFactory;
        private readonly IMonitorManager _monitors;
        private readonly IScreenSaverEnvironment _environment;
        private readonly ISystemAudioSource? _systemAudio;
        private readonly IUserSettingsService _userSettings;
        private readonly IRawInputMsg _msgWindow;
        private readonly INativeService _nativeService;
        private readonly IDispatcherTimer _dispatcherTimer;
        private readonly TimeProvider _timeProvider;
        private readonly ConcurrentDictionary<string, bool> _scrWhiteListProcState = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _lifecycleLock = new();
        private long _lastActivityTimestamp;
        private ProcessSession? _session;
        private CancellationTokenSource? _startRequest;
        private bool _isRunningLock;
        private bool _enabled;
        private bool _isTiming;
        private bool _isDisposed;
    }
}
