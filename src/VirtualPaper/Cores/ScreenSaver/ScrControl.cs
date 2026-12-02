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
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Models.Cores;
using VirtualPaper.Services.Interfaces;
using VirtualPaper.Utils.Interfcaes;
using VirtualPaper.Views.WindowsMsg;

namespace VirtualPaper.Cores.ScreenSaver {
    public partial class ScrControl : IScrControl {
        public bool IsRunning { get { lock (_lifecycleLock) return _session?.IsReady == true; } }

        public ScrControl(IUserSettingsService userSettings, IWallpaperControl wpControl,
            IRawInputMsg msgWindow, IDispatcherTimer dispatcherTimer, INativeService nativeService,
            IProcessLauncher processLauncher, IJobService jobService, TimeProvider? timeProvider = null) {
            _userSettings = userSettings;
            _msgWindow = msgWindow;
            _wpControl = wpControl;
            _nativeService = nativeService;
            _processLauncher = processLauncher;
            _jobService = jobService;
            _dispatcherTimer = dispatcherTimer;
            _timeProvider = timeProvider ?? TimeProvider.System;
            _msgWindow.MouseMoveRaw += MsgWindow_MouseMoveRaw;
            _msgWindow.MouseDownRaw += MsgWindow_MouseDownRaw;
            _msgWindow.MouseUpRaw += MsgWindow_MouseUpRaw;
            _msgWindow.KeyboardClickRaw += MsgWindow_KeyboardClickRaw;
            foreach (var proc in userSettings.Settings.WhiteListScr) _scrWhiteListProcState[proc.ProcName] = false;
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

        public void ChangeLockStatu(bool isLock) { lock (_lifecycleLock) _isRunningLock = isLock; }
        public void AddToWhiteList(string procName) => _scrWhiteListProcState[procName] = false;
        public void RemoveFromWhiteList(string procName) => _scrWhiteListProcState.Remove(procName, out _);

        // 以下计时和进程状态转换均由 _lifecycleLock 串行保护
        private void RestartTimer() {
            if (_isDisposed || !_enabled || !_userSettings.Settings.IsScreenSaverOn || App.IsShuttingDown || _session != null || _isTiming) return;
            _dispatcherTimer.Interval = TimeSpan.FromMinutes(_userSettings.Settings.WaitingTime);
            _dispatcherTimer.Tick += DispatcherTimer_Tick;
            _dispatcherTimer.Start();
            _isTiming = true;
        }

        private void StopTimerTask() {
            _dispatcherTimer.Tick -= DispatcherTimer_Tick;
            _dispatcherTimer.Stop();
            _isTiming = false;
        }

        private void ResetTimer() {
            lock (_lifecycleLock) {
                if (_isDisposed || !_enabled) return;
                StopTimerTask();
                if (_session is { } session) {
                    // 启动中取消、禁用和异常退出不锁屏；已显示的真实屏保按用户设置锁屏
                    StopProc(session, lockWorkstation: session.IsReady && _isRunningLock);
                }
                else RestartTimer();
            }
        }

        private void DispatcherTimer_Tick(object? sender, EventArgs e) {
            lock (_lifecycleLock) {
                StopTimerTask();
                if (_isDisposed || !_enabled || !_userSettings.Settings.IsScreenSaverOn || _session != null) return;
                try {
                    var (filePath, runtimeType) = _wpControl.GetPrimaryWpFilePathRType();
                    if (string.IsNullOrWhiteSpace(filePath) || runtimeType is null or RuntimeType.RUnknown) { RestartTimer(); return; }
                    if (_nativeService.SHQueryUserNotificationState(out var state) == 0 && state is
                        Native.QUERY_USER_NOTIFICATION_STATE.QUNS_NOT_PRESENT or Native.QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY or
                        Native.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN or Native.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE) {
                        RestartTimer(); return;
                    }
                    var hwnd = _nativeService.GetForegroundWindow();
                    _nativeService.GetWindowThreadProcessId(hwnd, out int processId);
                    if (_scrWhiteListProcState.ContainsKey(_nativeService.GetProcessNameById(processId))) { RestartTimer(); return; }
                    LaunchProc(filePath, runtimeType.Value);
                }
                catch (Exception ex) {
                    ArcLog.GetLogger<ScrControl>().Error($"ScreenSaver startup failed: {ex.Message}");
                    if (_session is { } session) CleanupProc(session);
                    RestartTimer();
                }
            }
        }

        private void LaunchProc(string filePath, RuntimeType runtimeType) {
            var startInfo = BuildStartInfo(filePath, runtimeType);
            var session = new ProcessSession();
            session.Exited = (_, _) => Proc_Exited(session);
            session.Output = (_, e) => Proc_OutputDataReceived(session, e);
            _session = session;
            _processLauncher.Exited += session.Exited;
            _processLauncher.OutputDataReceived += session.Output;
            _processLauncher.Launch(startInfo);
            // Launch 中进程可能已退出，不能继续登记过期会话
            if (!ReferenceEquals(_session, session)) return;
            session.ProcessId = _processLauncher.ProcessId;
            _jobService.AddProcess(session.ProcessId, PluginName.ScrSaver);
            session.Timeout = _timeProvider.CreateTimer(_ => ProcessTimedOut(session), null, TimeSpan.FromSeconds(50), Timeout.InfiniteTimeSpan);
            _processLauncher.BeginOutputReadLine();
            ArcLog.GetLogger<ScrControl>().Info("ScreenSaver launched.");
        }

        private void StopProc(ProcessSession session, bool lockWorkstation) {
            if (session.IsStopping) return;
            session.IsStopping = true;
            ArcLog.GetLogger<ScrControl>().Info("Requesting ScreenSaver stop...");
            session.Timeout?.Dispose();
            session.Timeout = _timeProvider.CreateTimer(_ => ProcessTimedOut(session), null, TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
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
                CleanupProc(session);
                RestartTimer();
            }
        }

        private void CleanupProc(ProcessSession session) {
            _processLauncher.OutputDataReceived -= session.Output;
            _processLauncher.Exited -= session.Exited;
            session.Timeout?.Dispose();
            _session = null;
            try { _processLauncher.Kill(); }
            catch (Exception ex) { ArcLog.GetLogger<ScrControl>().Error($"ScreenSaver cleanup failed: {ex.Message}"); }
            if (session.ProcessId > 0 && !App.IsShuttingDown) _jobService.StopPlugin(session.ProcessId);
        }

        private void Proc_OutputDataReceived(ProcessSession session, ProcessOutputEventArgs e) {
            if (string.IsNullOrEmpty(e.Data)) return;
            ArcLog.GetLogger<ScrControl>().Info($"ScreenSaver: {e.Data}");
            IpcMessage? message;
            try { message = JsonSerializer.Deserialize(e.Data, IpcMessageContext.Default.IpcMessage); }
            catch (JsonException ex) { ArcLog.GetLogger<ScrControl>().Warn($"Invalid ScreenSaver message: {ex.Message}"); return; }
            if (message is not VirtualPaperMessageWallpaperLoaded loaded || loaded.RequestId != null) return;
            lock (_lifecycleLock) {
                if (!ReferenceEquals(_session, session) || session.IsStopping) return;
                if (!loaded.Success) { StopProc(session, lockWorkstation: false); return; }
                session.Timeout?.Dispose();
                session.Timeout = null;
                session.IsReady = true;
            }
        }

        private void MsgWindow_KeyboardClickRaw(object? sender, KeyboardClickRawArgs e) => ResetTimer();
        private void MsgWindow_MouseUpRaw(object? sender, MouseClickRawArgs e) => ResetTimer();
        private void MsgWindow_MouseDownRaw(object? sender, MouseClickRawArgs e) => ResetTimer();
        private void MsgWindow_MouseMoveRaw(object? sender, MouseRawArgs e) => ResetTimer();

        private ProcessStartInfo BuildStartInfo(string filePath, RuntimeType runtimeType) {
            string workingDir = Path.Combine(AppContext.BaseDirectory, Constants.WorkingDir.ScrSaver);
            var data = _wpControl.Wallpapers?.FirstOrDefault(player => !player.IsExited && player.Monitor?.IsPrimary == true)?.Data
                ?? new WpPlayerData { FilePath = filePath, RType = runtimeType, FolderPath = Path.GetDirectoryName(filePath)! };
            var info = new ProcessStartInfo {
                FileName = Path.Combine(workingDir, Constants.ModuleName.ScrSaver),
                RedirectStandardInput = true, RedirectStandardOutput = true,
                UseShellExecute = false, WorkingDirectory = workingDir,
            };
            // ArgumentList 负责逐项转义，路径和 JSON 不需要手工拼接引号
            foreach (string argument in new[] { "--file-path", filePath, "--wallpaper-type", runtimeType.ToString(),
                "--effect", _userSettings.Settings.ScreenSaverEffect.ToString(), "--startup-data",
                new PlayerWebSrartArgs(data, IsPreview: false, Settings: _userSettings.Settings).ToJson() }) info.ArgumentList.Add(argument);
            return info;
        }

        public void Dispose() {
            lock (_lifecycleLock) {
                if (_isDisposed) return;
                _isDisposed = true;
                _enabled = false;
                _startRequest?.Cancel();
                _startRequest = null;
                StopTimerTask();
                if (_session is { } session) CleanupProc(session);
                _processLauncher.Dispose();
                _msgWindow.MouseMoveRaw -= MsgWindow_MouseMoveRaw;
                _msgWindow.MouseDownRaw -= MsgWindow_MouseDownRaw;
                _msgWindow.MouseUpRaw -= MsgWindow_MouseUpRaw;
                _msgWindow.KeyboardClickRaw -= MsgWindow_KeyboardClickRaw;
            }
            GC.SuppressFinalize(this);
        }

        private sealed class ProcessSession {
            public EventHandler? Exited;
            public EventHandler<ProcessOutputEventArgs>? Output;
            public ITimer? Timeout;
            public int ProcessId;
            public bool IsReady;
            public bool IsStopping;
        }

        private readonly IProcessLauncher _processLauncher;
        private readonly IJobService _jobService;
        private readonly IUserSettingsService _userSettings;
        private readonly IRawInputMsg _msgWindow;
        private readonly IWallpaperControl _wpControl;
        private readonly INativeService _nativeService;
        private readonly IDispatcherTimer _dispatcherTimer;
        private readonly TimeProvider _timeProvider;
        private readonly ConcurrentDictionary<string, bool> _scrWhiteListProcState = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _lifecycleLock = new();
        private ProcessSession? _session;
        private CancellationTokenSource? _startRequest;
        private bool _isRunningLock;
        private bool _enabled;
        private bool _isTiming;
        private bool _isDisposed;
    }
}
