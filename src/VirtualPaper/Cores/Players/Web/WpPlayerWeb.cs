using System.Diagnostics;
using System.IO;
using System.Text.Json;
using VirtualPaper.Common;
using VirtualPaper.Common.Extensions;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Cores.SystemAudio;
using VirtualPaper.Common.Utils;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Common.Utils.Shell;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Cores.Players.Web {
    internal partial class WpPlayerWeb : IWpPlayer {
        public Process Proc { get; private set; }
        public nint RealPlayerWindowHandle { get; private set; }
        public nint ProcWindowHandle { get; private set; }
        public IWpPlayerData Data { get; private set; }
        public IMonitor? Monitor { get; set; }
        public bool IsExited { get; private set; }
        public bool IsLoaded { get; private set; }
        public bool IsPreview { get; private set; }
        public string StartArgs { get; private set; } = null!;
        public EventHandler? Closing { get; set; }

        public WpPlayerWeb(IWpPlayerData data, IMonitor? monitor, bool isPreview, ISystemAudioSource? systemAudio = null) {
            _systemAudio = systemAudio;
            string workingDir = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                Constants.WorkingDir.PlayerWeb);

            CheckParams(data);
            IsPreview = isPreview;

            ProcessStartInfo start = new() {
                FileName = Path.Combine(workingDir, Constants.ModuleName.PlayerWeb),
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = false,
                UseShellExecute = false,
                WorkingDirectory = workingDir,
                WindowStyle = ProcessWindowStyle.Minimized
            };

            Process process = new() {
                EnableRaisingEvents = true,
                StartInfo = start,
            };

            Proc = process;
            Data = data;
            _runtimeType = data.RType;
            Monitor = monitor;
            _uniqueId = _globalCount++;
        }

        private static void CheckParams(IWpPlayerData data) {
            if (string.IsNullOrEmpty(data.FilePath) ||
                string.IsNullOrEmpty(data.WpEffectFilePathUsing) ||
                string.IsNullOrEmpty(data.WpEffectFilePathTemplate) ||
                //string.IsNullOrEmpty(data.WpEffectFilePathTemporary) ||
                data.RType == RuntimeType.RImage3D && string.IsNullOrEmpty(data.DepthFilePath)) {
                throw new Exception("Some necessary parameters are missing when starting WpPlayerWeb.");
            }
        }

        public void Close() {
            Terminate();
        }

        public void Pause() {
            if (Interlocked.Exchange(ref _playbackPaused, 1) != 1)
                SendMessage(new VirtualPaperSuspendCmd());
        }

        public void Play() {
            if (Interlocked.Exchange(ref _playbackPaused, 0) != 0)
                SendMessage(new VirtualPaperResumeCmd());
        }

        public void PauseParallax() {
            if (Interlocked.CompareExchange(ref _parallaxState, 1, 0) == 0) {
                SendMessage(new VirtualPaperParallaxSuspendCmd());
            }
        }

        public void ResumeParallax() {
            if (Interlocked.CompareExchange(ref _parallaxState, 0, 1) == 1) {
                SendMessage(new VirtualPaperParallaxResumeCmd());
            }
        }

        public async Task ScreenCapture(string filePath) {
            await _captureGate.WaitAsync();
            try {
                if (IsExited || !IsLoaded) throw new InvalidOperationException("Wallpaper player is not loaded.");
                _capturePath = Path.GetFullPath(filePath);
                var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _captureCompletion = completion;
                SendMessage(new VirtualPaperScreenshotCmd { FilePath = _capturePath, Format = ScreenshotFormat.png });
                if (!await completion.Task.WaitAsync(TimeSpan.FromSeconds(10)))
                    throw new IOException("Wallpaper player could not capture the rendered frame.");
            }
            finally {
                _captureCompletion = null;
                _captureGate.Release();
            }
        }

        public void SetMute(bool mute) {
            // 不直接判断 type，例如：当前播放图片 → 策略要求静音 → 切换到视频。图片阶段就把静音状态记录在默认页面中，后续视频就绪时直接继承，避免短暂出声
            if (PlayerWebRuntime.IsDefault(_runtimeType) && Interlocked.Exchange(ref _muted, mute ? 1 : 0) != (mute ? 1 : 0))
                SendMessage(new VirtualPaperMutedCmd() { IsMuted = mute });
        }

        public void SetPlaybackPos(float pos, PlaybackPosType type) { }

        public async Task<bool> ShowAsync(CancellationToken token) {
            if (_isDisposed)
                return false;

            try {
                token.ThrowIfCancellationRequested(); // 在开始前检查一次

                Proc.Exited += Proc_Exited;
                Proc.OutputDataReceived += Proc_OutputDataReceived;
                Proc.Start();
                App.Jobs.AddProcess(Proc.Id, PluginName.PlayerWeb);
                Proc.BeginOutputReadLine();

                StartArgs = new PlayerWebSrartArgs(Data, IsPreview).ToJson();
                SendMessage(StartArgs);

                var startupError = await _tcsProcessWait.Task.WaitAsync(TimeSpan.FromSeconds(35), token);
                if (startupError is not null) throw startupError;
                if (!await _initialContentReady.Task.WaitAsync(TimeSpan.FromSeconds(35), token)) return false;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) {
                Terminate();
            }
            catch (Exception ex) {
                App.Log.Error(ex);
                Terminate();
                throw;
            }

            return _isInitialized && !Proc.HasExited;
        }

        public bool CanUpdate(IWpPlayerData data) => !_isDisposed && !IsExited && PlayerWebRuntime.CanReuse(_runtimeType, data.RType);

        public async Task<bool> UpdateAsync(IWpPlayerData data, CancellationToken token = default) {
            if (!CanUpdate(data)) throw new InvalidOperationException("The wallpaper requires a different player runtime.");
            CheckParams(data);
            string args = new PlayerWebSrartArgs(data, IsPreview).ToJson();
            var request = new WallpaperUpdateRequest();
            if (Interlocked.CompareExchange(ref _updateRequest, request, null) != null)
                throw new InvalidOperationException("A wallpaper update is already in progress.");
            bool sent = false, acknowledged = false;
            try {
                token.ThrowIfCancellationRequested();
                IpcMessage command = new VirtualPaperUpdateCmd { Args = args, RequestId = request.Id };
                if (!SendMessage(JsonSerializer.Serialize(command, IpcMessageContext.Default.IpcMessage)))
                    throw new IOException("The wallpaper player could not receive the update.");
                sent = true;
                bool loaded = await request.WaitAsync(token);
                acknowledged = true;
                if (!loaded) return false;
                // 成功回执表示页面已提交新内容，即使此时发生取消也要同步本地数据
                Data = data;
                _runtimeType = data.RType;
                StartArgs = args;
                return true;
            }
            finally {
                Interlocked.CompareExchange(ref _updateRequest, null, request);
                if (sent && !acknowledged && !IsExited)
                    SendMessage(new VirtualPaperUpdateCmd { RequestId = request.Id, Cancel = true });
            }
        }

        public void Stop() {
            Pause();
        }

        private void Terminate() {
            lock (_audioLock) {
                _audioStopped = true;
                _audioPublisher?.Dispose();
            }
            try {
                Proc.StandardInput?.Close();
                Closing?.Invoke(this, EventArgs.Empty);
                Proc?.Kill();
                Proc?.Dispose();
            }
            catch { }
            DesktopUtil.RefreshDesktop();
        }

        public void SendMessage(IpcMessage obj) {
            SendMessage(JsonSerializer.Serialize(obj, IpcMessageContext.Default.IpcMessage), obj is not VirtualPaperAudioState);
        }

        private bool SendMessage(string msg, bool log = true) {
            try {
                if (log) DebugUtil.Output($"WpPlayerWeb Send: {msg} to {ProcWindowHandle}");
                lock (_stdinLock) {
                    Proc?.StandardInput.WriteLine(msg);
                    Proc?.StandardInput.Flush();
                }
                return true;
            }
            catch (Exception e) {
                App.Log.Error($"Stdin write fail: {e.Message}");
                Terminate();
                return false;
            }
        }

        private void Proc_OutputDataReceived(object sender, DataReceivedEventArgs e) {
            //When the redirected stream is closed, a null line is sent to the event handler.
            if (!string.IsNullOrEmpty(e.Data)) {
                IpcMessage obj;
                try {
                    obj = JsonSerializer.Deserialize(e.Data, IpcMessageContext.Default.IpcMessage) ?? throw new InvalidDataException("null msg received");
                    if (obj is VirtualPaperAudioSubscription or VirtualPaperAudioAcknowledgement) {
                        lock (_audioLock) {
                            if (_isDisposed || IsExited || _audioStopped) return;
                            if (obj is VirtualPaperAudioSubscription && _systemAudio != null)
                                _audioPublisher ??= new SystemAudioIpcPublisher(_systemAudio, SendMessage);
                            _audioPublisher?.Handle(obj);
                        }
                        return; // 音量回执不写日志，避免记录高频数据
                    }
                    if (obj is VirtualPaperMessageConsole messageConsole && messageConsole.MsgType == ConsoleMessageType.Error) {
                        App.Log.Error($"WpPlayerWeb-{_uniqueId}: {messageConsole.Message} form {ProcWindowHandle}");
                    }
                    else {
                        App.Log.Info($"WpPlayerWeb-{_uniqueId}: {e.Data} from {ProcWindowHandle}");
                    }
                }
                catch (Exception ex) {
                    ArcLog.GetLogger<WpPlayerWeb>().Error(ex);
                    ArcLog.GetLogger<WpPlayerWeb>().Error(e.Data);
                    return;
                }

                if (!_isInitialized || !IsLoaded) {
                    if (obj.Type == MessageType.msg_hwnd) {
                        Exception? error = null;
                        try {
                            var handle = new IntPtr(((VirtualPaperMessageHwnd)obj).Hwnd);
                            //WindowsForms10.Window.8.app.0.141b42a_r9_ad1
                            var chrome_WidgetWin_0 = Native.FindWindowEx(handle, IntPtr.Zero, "Chrome_WidgetWin_0", null);
                            if (!chrome_WidgetWin_0.Equals(IntPtr.Zero)) {
                                RealPlayerWindowHandle = Native.FindWindowEx(chrome_WidgetWin_0, IntPtr.Zero, "Chrome_WidgetWin_1", null);
                            }
                            ProcWindowHandle = Proc.GetProcessWindow(true);

                            App.Log.Info($"WpPlayerWeb-{_uniqueId}: ProcId: {Proc.Id} - ProcWindowHandle: 0x{ProcWindowHandle.ToInt64():X} - RealPlayerWindowHandle: 0x{RealPlayerWindowHandle.ToInt64():X}");

                            IsLoaded = true;
                        }
                        catch (Exception ie) {
                            error = ie;
                        }
                        finally {
                            _isInitialized = true;
                            _tcsProcessWait.TrySetResult(error);
                        }
                    }
                }

                switch (obj) {
                    case VirtualPaperMessageConsole message:
                        DebugUtil.Output(message.Message);
                        break;
                    case VirtualPaperMessageWallpaperLoaded loaded:
                        if (loaded.RequestId == null) _initialContentReady.TrySetResult(loaded.Success);
                        else Volatile.Read(ref _updateRequest)?.Complete(loaded.RequestId, loaded.Success);
                        break;
                    case VirtualPaperMessageScreenshot screenshot
                        when string.Equals(screenshot.FileName, _capturePath, StringComparison.OrdinalIgnoreCase):
                        _captureCompletion?.TrySetResult(screenshot.Success);
                        break;
                }
            }
            else {
                _tcsProcessWait.TrySetResult(new ArgumentException(e.Data));
            }
        }

        private void Proc_Exited(object? sender, EventArgs e) {
            Volatile.Read(ref _updateRequest)?.Fail();
            _initialContentReady.TrySetResult(false);
            _captureCompletion?.TrySetException(new IOException("Wallpaper player exited during capture."));
            var pid = Proc.Id;
            _tcsProcessWait.TrySetResult(null);
            Proc.OutputDataReceived -= Proc_OutputDataReceived;
            Terminate();
            IsExited = true;
            if (!App.IsShuttingDown) {
                App.Jobs.StopPlugin(pid);
            }
        }

        public bool Equals(IWpPlayer? other) {
            return this.Data.WallpaperUid == other?.Data.WallpaperUid && this.Data.RType == other?.Data.RType;
        }

        #region dispose
        private bool _isDisposed;
        private void Dispose(bool disposing) {
            if (!_isDisposed) {
                _isDisposed = true;
                lock (_audioLock) _audioPublisher?.Dispose();
                // 结束各阶段的等待，释放时不能留下仍在等待句柄、内容或截图的调用
                Volatile.Read(ref _updateRequest)?.Fail();
                _tcsProcessWait.TrySetResult(new ObjectDisposedException(nameof(WpPlayerWeb)));
                _initialContentReady.TrySetResult(false);
                _captureCompletion?.TrySetResult(false);
                if (disposing) {
                    Closing = null;
                }
                Proc.Exited -= Proc_Exited;
                Proc.OutputDataReceived -= Proc_OutputDataReceived;
                try { lock (_stdinLock) Proc.StandardInput.Close(); }
                // 未启动或已解除进程关联时无法读取 StandardInput，仍需完成其余释放
                catch (InvalidOperationException) { }
                finally {
                    Proc.Dispose();
                    RealPlayerWindowHandle = default;
                    Monitor = null;
                }
            }
        }

        public void Dispose() {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        #endregion

        private readonly TaskCompletionSource<Exception?> _tcsProcessWait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private static int _globalCount;
        private readonly int _uniqueId;
        private bool _isInitialized;
        private readonly ISystemAudioSource? _systemAudio;
        private readonly Lock _audioLock = new();
        private readonly Lock _stdinLock = new();
        private SystemAudioIpcPublisher? _audioPublisher;
        private bool _audioStopped;
        private int _parallaxState = 0; // 0: 运行中, 1: 已暂停
        private int _playbackPaused = -1, _muted = -1;
        private RuntimeType _runtimeType;
        private readonly SemaphoreSlim _captureGate = new(1, 1);
        private volatile TaskCompletionSource<bool>? _captureCompletion;
        private string? _capturePath;
        private WallpaperUpdateRequest? _updateRequest;
        private readonly TaskCompletionSource<bool> _initialContentReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
