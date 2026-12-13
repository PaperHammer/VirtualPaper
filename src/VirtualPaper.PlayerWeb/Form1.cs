using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using VirtualPaper.Common;
using VirtualPaper.Common.Events;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Common.Extensions;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Utils;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Common.Utils.Players;
using VirtualPaper.Common.Utils.ThreadContext;
using VirtualPaper.PlayerWeb.Extensions;
using VirtualPaper.PlayerWeb.Utils;
using WebView = Microsoft.Web.WebView2.WinForms.WebView2;

namespace VirtualPaper.PlayerWeb {
    public partial class Form1 : Form {
        protected override CreateParams CreateParams {
            get {
                CreateParams cp = base.CreateParams;
                // WS_EX_TOOLWINDOW: 从 Alt+Tab 切换器中隐藏窗口
                // 同时移除 WS_EX_APPWINDOW 防止其强制出现在任务栏/Alt+Tab 中
                const int WS_EX_TOOLWINDOW = 0x00000080;
                const int WS_EX_APPWINDOW = 0x00040000;
                cp.ExStyle |= WS_EX_TOOLWINDOW;
                cp.ExStyle &= ~WS_EX_APPWINDOW;
                return cp;
            }
        }

        #region native msg
        protected override void WndProc(ref Message m) {
            switch (m.Msg) {
                //case (int)Native.WM.MOUSEMOVE: {
                //        int x = (short)(m.LParam.ToInt32() & 0xFFFF);
                //        int y = (short)((m.LParam.ToInt32() >> 16) & 0xFFFF);
                //        _scriptExecutor?.EnqueueState("mousemove", Fields.MouseMove, x, y);
                //        return;
                //    }
                //case (int)Native.WM.LBUTTONDOWN: {
                //        int x = (short)(m.LParam.ToInt32() & 0xFFFF);
                //        int y = (short)((m.LParam.ToInt32() >> 16) & 0xFFFF);
                //        _scriptExecutor?.EnqueueEvent(Fields.MouseLeftButtonDown, x, y);
                //        return;
                //    }
                //case (int)Native.WM.LBUTTONUP: {
                //        int x = (short)(m.LParam.ToInt32() & 0xFFFF);
                //        int y = (short)((m.LParam.ToInt32() >> 16) & 0xFFFF);
                //        _scriptExecutor?.EnqueueEvent(Fields.MouseLeftButtonUp, x, y);
                //        return;
                //    }
                case (int)Native.WM.MOUSELEAVE: {
                        OnMouseOut();
                        return;
                    }
                case (int)Native.WM.APP_MOUSEENTER: {
                        OnMouseIn();
                        return;
                    }
            }
            base.WndProc(ref m);
        }

        private void OnMouseIn() {            
            Interlocked.Exchange(ref _isParallaxOnFromMouse, 1);
            RunParallax();
            
            _scriptExecutor?.EnqueueEvent(Fields.MouseIn);
        }

        private void OnMouseOut() {            
            Interlocked.Exchange(ref _isParallaxOnFromMouse, 0);
            RunParallax();
            
            _scriptExecutor?.EnqueueEvent(Fields.MouseOut);
        }
        #endregion

        public Form1(StartArgsWeb args, IpcSystemAudioSource audio) {
            _systemAudio = audio ?? throw new ArgumentNullException(nameof(audio));
            InitializeComponent();

            // To customize application configuration such as set high DPI settings or default font,
            // see https://aka.ms/applicationconfiguration.
            // SynchronizationContext.Current 在 WinForms 应用程序启动初期是 null
            // 只有当 第一个窗体（Form）被创建 或者调用了 Application.Run() 之后，WinForms 才会将系统的 WindowsFormsSynchronizationContext 绑定到当前线程
            CrossThreadInvoker.Initialize(new UiSynchronizationContext());
            this.SizeChanged += Form1_SizeChanged;

            if (args.IsDebug) {
                this.FormBorderStyle = FormBorderStyle.Sizable;
                this.WindowState = FormWindowState.Normal;
                this.StartPosition = FormStartPosition.Manual;
                this.Size = new Size(1440, 810);
                this.ShowInTaskbar = true;
                this.MaximizeBox = true;
                this.MinimizeBox = true;
            }
            else {
                this.FormBorderStyle = FormBorderStyle.None;
                this.WindowState = FormWindowState.Minimized;
                this.StartPosition = FormStartPosition.Manual;
                this.ShowInTaskbar = false;
                this.Location = new Point(-9999, 0);
            }

            _startArgs = args;
            // 主控登记播放器后再下发策略，等待首帧期间先保持静音和暂停
            // 预览和屏保仍按原来的方式自行播放
            _isMuted = _isPaused = !args.IsPreview;

            InitializeWebView2Async().Await(() => {
                _scriptExecutor = new WebViewScriptExecutor(_webView2);
                _ = StdInListener();
            },
            (ex) => {
                Program.WriteToParent(new VirtualPaperMessageConsole() {
                    MsgType = ConsoleMessageType.Error,
                    Message = $"Failed to initialize WebView2: {ex}"
                });
                // Exit or display custom error page.
                Environment.Exit(1);
            });
        }

        protected override void OnFormClosing(FormClosingEventArgs e) {
            base.OnFormClosing(e);

            this.Hide();
            _ctsConsoleIn?.Cancel();
            StopParallax();
            _audioBridge?.Dispose();
            _scriptExecutor?.Dispose();
        }

        private void Form1_SizeChanged(object? sender, EventArgs e) {
            _windowRc = new Native.RECT {
                Left = this.Left,
                Top = this.Top,
                Right = this.Right,
                Bottom = this.Bottom
            };
            UpdateRectToWebview();
        }

        #region webview2
        public async Task InitializeWebView2Async() {
            _webView2 = new WebView() {
                DefaultBackgroundColor = Color.Transparent
            };
            _webView2.NavigationCompleted += WebView2_NavigationCompleted;
            _webView2.NavigationStarting += (_, _) => _hasReadyContent = false;

            // WebView2 does not have in-memory mode, ref: https://github.com/MicrosoftEdge/WebView2Feedback/issues/3637
            // Custom user data folder, ref: https://docs.microsoft.com/en-us/microsoft-edge/webview2/concepts/user-data-folder
            var env = await CoreWebView2Environment.CreateAsync(null, Constants.CommonPaths.TempWebView2Dir, _environmentOptions);
            await _webView2.EnsureCoreWebView2Async(env);
            _webView2.CoreWebView2.WebMessageReceived += Content_WebMessageReceived;

#if DEBUG
            _webView2.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = true;
            _webView2.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            _webView2.CoreWebView2.OpenDevToolsWindow();
#else
            // Don't allow contextmenu and devtools.
            _webView2.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
            _webView2.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
#endif

            _webView2.CoreWebView2.ProcessFailed += CoreWebView2_ProcessFailed;
            _webView2.CoreWebView2.DownloadStarting += CoreWebView2_DownloadStarting;
            _webView2.CoreWebView2.NewWindowRequested += CoreWebView2_NewWindowRequested;

            #region devtools protocol
            var exceptions = _webView2.CoreWebView2.GetDevToolsProtocolEventReceiver("Runtime.exceptionThrown");
            exceptions.DevToolsProtocolEventReceived += (_, args) => Program.WriteToParent(new VirtualPaperMessageConsole {
                MsgType = ConsoleMessageType.Error, Message = "Browser script exception: " + args.ParameterObjectAsJson
            });
            await _webView2.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");
            var browserLog = _webView2.CoreWebView2.GetDevToolsProtocolEventReceiver("Log.entryAdded");
            browserLog.DevToolsProtocolEventReceived += (_, args) => {
                using var entry = JsonDocument.Parse(args.ParameterObjectAsJson);
                if (entry.RootElement.GetProperty("entry").GetProperty("level").GetString() == "error")
                    Program.WriteToParent(new VirtualPaperMessageConsole {
                        MsgType = ConsoleMessageType.Error, Message = "Browser resource error: " + args.ParameterObjectAsJson
                    });
            };
            await _webView2.CoreWebView2.CallDevToolsProtocolMethodAsync("Log.enable", "{}");
            #endregion

            // 在首次导航前注册已知库，避免当前页面的资源加载器仍持有旧映射
            foreach (string root in (_startArgs.WallpaperRoots ?? []).Append(GetWallpaperDirectory())) MapWallpaperRoot(root);
            string playingFile = GetPlayingFile();
            string fullPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, playingFile);
            _webView2.NavigateToLocalPath(new Uri(fullPath).LocalPath,
                _startArgs.RuntimeType == "RImage3D" ? Path.GetDirectoryName(_startArgs.FilePath!) : null,
                GetWallpaperDirectory());

            this.Controls.Add(_webView2);
            _webView2.Dock = DockStyle.Fill;
        }

        private void CoreWebView2_ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e) {
            Program.WriteToParent(new VirtualPaperMessageConsole() {
                MsgType = ConsoleMessageType.Error,
                Message = $"CoreWebView2 process failed: {e.ProcessFailedKind}, reason={e.Reason}, exitCode=0x{e.ExitCode:X8}, description={e.ProcessDescription}"
            });
        }

        private void CoreWebView2_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e) {
            // Cancel user requested downloads.
            e.Cancel = true;
        }

        private void CoreWebView2_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e) {
            // Avoid popups.
            e.Handled = true;
        }

        private async void WebView2_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e) {
            // Restore default.
            _webView2.DefaultBackgroundColor = Color.Gray;

            if (!e.IsSuccess) {
                CompleteContentUpdate(_pendingContentUpdate?.RequestId, false);
                Program.WriteToParent(new VirtualPaperMessageConsole() {
                    MsgType = ConsoleMessageType.Error,
                    Message = $"WebView navigation failed: {e.WebErrorStatus}"
                });
                return;
            }

            try {
                string playback = $"{Fields.PlaybackChanged}({(_isPaused ? "true" : "false")});";
                if (_startArgs.RuntimeType is "RImage" or "RVideo" or "RWeb")
                    playback += $"{Fields.AudioMuteChanged}({(_isMuted ? "true" : "false")});";
                await _webView2.ExecuteScriptAsync(playback);
                Run();
                Program.WriteToParent(new VirtualPaperMessageHwnd() {
                    Hwnd = _webView2.Handle.ToInt64(),
                });
            }
            catch (Exception ex) {
                CompleteContentUpdate(_pendingContentUpdate?.RequestId, false);
                Program.WriteToParent(new VirtualPaperMessageConsole {
                    MsgType = ConsoleMessageType.Error, Message = $"Wallpaper initialization failed: {ex.Message}"
                });
            }
        }

        private string GetWallpaperDirectory() {
            // Metadata is stored in the wallpaper's folder, directly under its actual library.
            return Path.GetDirectoryName(Path.GetDirectoryName(_startArgs.WpBasicDataFilePath))
                ?? throw new InvalidOperationException("Wallpaper metadata directory is missing.");
        }

        string GetWallpaperVirtualPath(string? filePath) {
            if (string.IsNullOrEmpty(filePath))
                throw new ArgumentNullException(nameof(filePath));
            var resource = WallpaperResourcePath.Create(GetWallpaperDirectory(), filePath);
            return resource.Url;
        }

        private bool MapWallpaperRoot(string root) {
            if (string.IsNullOrWhiteSpace(root)) return false;
            string host = WallpaperResourcePath.GetHostName(root);
            // 缓存粒度是库根目录，不随轮播条目数增长；目录迁移会重建播放器
            if (_mappedWallpaperHosts.Contains(host)) return false;
            if (!Directory.Exists(root)) return false;
            _webView2.CoreWebView2.SetVirtualHostNameToFolderMapping(host, root, CoreWebView2HostResourceAccessKind.DenyCors);
            _mappedWallpaperHosts.Add(host);
            return true;
        }

        string GetTextureVirtualPath(string? filePath) {
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentNullException(nameof(filePath));
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(filePath)),
                Path.GetDirectoryName(Path.GetFullPath(_startArgs.FilePath!)), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("3D textures must belong to the current wallpaper directory.");
            return $"https://texture.wallpaper.localhost/{Uri.EscapeDataString(Path.GetFileName(filePath))}";
        }
        #endregion

        private async Task StdInListener() {
            try {
                await Task.Run(async () => {
                    while (!_ctsConsoleIn.IsCancellationRequested) {
                        var msg = await Console.In.ReadLineAsync(_ctsConsoleIn.Token);
                        if (string.IsNullOrEmpty(msg)) {
                            Program.WriteToParent(new VirtualPaperMessageConsole {
                                MsgType = ConsoleMessageType.Log,
                                Message = "Ipc stdin none, closing"
                            });
                            //When the redirected stream is closed, a null line is sent to the event handler. 
#if !DEBUG
                            break;
#endif
                        }
                        else {
                            HandleIpcMessage(msg);
                        }
                    }
                });
            }
            catch (Exception e) {
                Program.WriteToParent(new VirtualPaperMessageConsole {
                    MsgType = ConsoleMessageType.Error,
                    Message = $"Ipc stdin Error: {e.Message}"
                });
            }
        }

        private void HandleIpcMessage(string message) {
            try {
                var obj = JsonSerializer.Deserialize(message, IpcMessageContext.Default.IpcMessage);
                if (obj == null) return;
                switch (obj.Type) {
                    case MessageType.audio_state:
                        _systemAudio.Accept((VirtualPaperAudioState)obj);
                        break;
                    case MessageType.cmd_close:
                        HandleCloseCommand();
                        break;
                    case MessageType.cmd_apply:
                        _scriptExecutor?.EnqueueEvent(Fields.ApplyFilter);
                        _scriptExecutor?.EnqueueEvent(Fields.Play);
                        break;
                    case MessageType.cmd_reload:
                        CrossThreadInvoker.InvokeOnUIThread(() => {
                            _webView2?.Reload();
                        });
                        break;
                    case MessageType.cmd_reload_effect:
                        LoadWpEffect(_startArgs.WpEffectFilePathUsing);
                        break;
                    case MessageType.cmd_suspend:
                        HandlePlaybackCommand(true);
                        break;
                    case MessageType.cmd_resume:
                        HandlePlaybackCommand(false);
                        break;
                    case MessageType.cmd_screenshot:
                        CrossThreadInvoker.InvokeOnUIThread(() => _ = CaptureAsync((VirtualPaperScreenshotCmd)obj));
                        break;
                    case MessageType.cmd_muted:
                        HandleMuteCommand((VirtualPaperMutedCmd)obj);
                        break;
                    case MessageType.cmd_update:
                        CrossThreadInvoker.InvokeOnUIThread(() => {
                            HandleUpdateCommand((VirtualPaperUpdateCmd)obj);
                        });
                        break;
                    case MessageType.cmd_suspend_parallax:
                        Interlocked.Exchange(ref _isParallaxOnFromIpc, 0);
                        RunParallax();
                        break;
                    case MessageType.cmd_resume_parallax:
                        Interlocked.Exchange(ref _isParallaxOnFromIpc, 1);
                        RunParallax();
                        break;
                    case MessageType.vp_general_effect:
                        HandleGenerealEffect((VirtualPaperGeneralEffect)obj);
                        break;
                    default:
                        throw new InvalidOperationException($"Unsupported message type: {obj.Type}");
                }
            }
            catch (Exception e) {
                Program.WriteToParent(new VirtualPaperMessageConsole {
                    MsgType = ConsoleMessageType.Error,
                    Message = $"Ipc action Error: {e.Message}"
                });
            }
        }

        #region handel_ipcmessage
        private void HandleGenerealEffect(VirtualPaperGeneralEffect ge) {
            switch (ge.EffectValue) {
                case EffectValueChanged<double> d:
                    UpdateEffectValueNumber(d);
                    break;
                case EffectValueChanged<int> i:
                    UpdateEffectValueNumber(i);
                    break;
                case EffectValueChanged<bool> b:
                    UpdateEffectValue(b);
                    break;
                case EffectValueChanged<string> s:
                    UpdateEffectValue(s);
                    break;
            }
        }

        public void UpdateEffectValueNumber<T>(EffectValueChanged<T> e) where T : struct {
            _scriptExecutor?.EnqueueEvent(Fields.PropertyListener, e.PropertyName, e.Value);
        }

        public void UpdateEffectValue(EffectValueChanged<bool> e) {
            ExecuteCheckBoxSet(e.PropertyName, e.Value);
        }

        public void UpdateEffectValue(EffectValueChanged<string> e) {
        }

        private void HandleCloseCommand() {
            CrossThreadInvoker.InvokeOnUIThread(() => {
                this.Close();
            });
        }

        private void HandlePlaybackCommand(bool pause) {
            CrossThreadInvoker.InvokeOnUIThread(() => {
                _isPaused = pause;
                _playbackTask = ChangePlaybackAsync(_playbackTask);
            });
        }

        private async Task ChangePlaybackAsync(Task previous) {
            await previous;
            try {
                // The bundled runtime stops video, WebGL RAF and atmosphere through this hook.
                // Never attach a debugger to Chromium's rendering process to pause playback.
                await _webView2.ExecuteScriptAsync($"{Fields.PlaybackChanged}({(_isPaused ? "true" : "false")});");
            }
            catch (Exception ex) {
                Program.WriteToParent(new VirtualPaperMessageConsole {
                    MsgType = ConsoleMessageType.Error, Message = $"Playback state change failed: {ex.Message}"
                });
            }
        }

        private async Task CaptureAsync(VirtualPaperScreenshotCmd command) {
            bool success = false;
            try {
                await _playbackTask;
                if (command.Delay > 0) await Task.Delay(checked((int)command.Delay));
                var format = command.Format switch {
                    ScreenshotFormat.png => CoreWebView2CapturePreviewImageFormat.Png,
                    ScreenshotFormat.jpeg => CoreWebView2CapturePreviewImageFormat.Jpeg,
                    _ => throw new NotSupportedException($"Screenshot format: {command.Format}")
                };
                string path = Path.GetFullPath(command.FilePath);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var stream = File.Create(path);
                await _webView2.CoreWebView2.CapturePreviewAsync(format, stream);
                success = true;
            }
            catch (Exception ex) {
                Program.WriteToParent(new VirtualPaperMessageConsole {
                    MsgType = ConsoleMessageType.Error, Message = $"Screenshot failed: {ex.Message}"
                });
            }
            finally {
                Program.WriteToParent(new VirtualPaperMessageScreenshot { FileName = command.FilePath, Success = success });
            }
        }

        private void HandleMuteCommand(VirtualPaperMutedCmd muted) {
            CrossThreadInvoker.InvokeOnUIThread(() => {
                _isMuted = muted.IsMuted;
                _scriptExecutor?.EnqueueEvent(Fields.AudioMuteChanged, muted.IsMuted);
            });
        }

        private void HandleUpdateCommand(VirtualPaperUpdateCmd update) {
            if (update.Cancel) {
                if (_pendingContentUpdate is { } pending && pending.RequestId == update.RequestId) {
                    _scriptExecutor?.EnqueueEvent("cancelResourceLoad", update.RequestId);
                    CompleteContentUpdate(update.RequestId, false);
                }
                return;
            }
            try { ApplyContentUpdate(update); }
            catch (Exception ex) {
                if (_pendingContentUpdate is { } pending && pending.RequestId == update.RequestId)
                    CompleteContentUpdate(update.RequestId, false);
                else Program.WriteToParent(new VirtualPaperMessageWallpaperLoaded { RequestId = update.RequestId, Success = false });
                Program.WriteToParent(new VirtualPaperMessageConsole {
                    MsgType = ConsoleMessageType.Error, Message = $"Wallpaper update failed: {ex.Message}"
                });
            }
        }

        private void ApplyContentUpdate(VirtualPaperUpdateCmd update) {
            var args = JsonSerializer.Deserialize<StartArgsWeb>(update.Args ?? throw new InvalidDataException("Wallpaper update arguments are missing."))
                ?? throw new InvalidDataException("Wallpaper update arguments are empty.");
            if (!Enum.TryParse<RuntimeType>(_startArgs.RuntimeType, out var current) || !Enum.TryParse<RuntimeType>(args.RuntimeType, out var next)
                || !PlayerWebRuntime.CanReuse(current, next))
                throw new InvalidOperationException("The wallpaper requires a different player page.");
            // 导航或加载失败后，即使路径相同也必须重试，不能把空页面确认为已就绪
            bool resourceChanged = !_hasReadyContent || _startArgs.FilePath != args.FilePath || _startArgs.DepthFilePath != args.DepthFilePath || current != next;
            if (_pendingContentUpdate != null) CompleteContentUpdate(_pendingContentUpdate.RequestId, false);
            if (update.RequestId != null) _pendingContentUpdate = new(update.RequestId, _startArgs);
            _startArgs = args;
            if (!resourceChanged) { LoadWpEffect(_startArgs.WpEffectFilePathUsing); CompleteContentUpdate(update.RequestId, true); return; }
            bool addedRoot = MapWallpaperRoot(GetWallpaperDirectory());
            // 旧启动参数没有其他库映射时，仅重载宿主页面，不重建进程
            if (next == RuntimeType.RImage3D || addedRoot) {
                _webView2.NavigateToLocalPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, GetPlayingFile()),
                    Path.GetDirectoryName(_startArgs.FilePath!), GetWallpaperDirectory());
            }
            else Run();
        }

        private void Content_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs args) {
            // 只接受宿主页面的完成通知，Web 壁纸 iframe 无权伪造更新回执
            if (!string.Equals(args.Source, _webView2.Source?.AbsoluteUri, StringComparison.Ordinal)) return;
            JsonDocument message;
            try { message = JsonDocument.Parse(args.WebMessageAsJson); }
            catch (JsonException) { return; }
            using (message) {
                var root = message.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "wallpaperUpdate"
                    && root.TryGetProperty("requestId", out var id) && id.ValueKind is JsonValueKind.String or JsonValueKind.Null
                    && root.TryGetProperty("success", out var success) && success.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    CompleteContentUpdate(id.GetString(), success.GetBoolean());
            }
        }

        private void CompleteContentUpdate(string? id, bool success) {
            if (id == null) {
                _hasReadyContent = success;
                Program.WriteToParent(new VirtualPaperMessageWallpaperLoaded { Success = success });
                return;
            }
            if (_pendingContentUpdate is not { } pending || pending.RequestId != id) return;
            _pendingContentUpdate = null;
            if (success) _hasReadyContent = true;
            if (!success) { _startArgs = pending.Previous; LoadWpEffect(_startArgs.WpEffectFilePathUsing); }
            Program.WriteToParent(new VirtualPaperMessageWallpaperLoaded { RequestId = id, Success = success });
        }
        #endregion

        #region utils
        private void Run() {
            switch (_startArgs.RuntimeType) {
                case "RImage":
                case "RVideo":
                    UpdateRectToWebview();
                    _scriptExecutor?.EnqueueEvent(Fields.ResourceLoad, _startArgs.RuntimeType, GetWallpaperVirtualPath(_startArgs.FilePath), _pendingContentUpdate?.RequestId, _startArgs.Transition);
                    break;
                case "RImage3D":
                    UpdateRectToWebview();
                    // Three.js requests CORS-enabled textures; expose only this wallpaper's folder.
                    // RWeb continues using the separate DenyCors wallpaper mapping.
                    _scriptExecutor?.EnqueueEvent(Fields.ResourceLoad, GetTextureVirtualPath(_startArgs.FilePath), GetTextureVirtualPath(_startArgs.DepthFilePath), _pendingContentUpdate?.RequestId);
                    break;
                case "RWeb":
                    UpdateRectToWebview();
                    _scriptExecutor?.EnqueueEvent(Fields.ResourceLoad, _startArgs.RuntimeType, GetWallpaperVirtualPath(_startArgs.FilePath), _pendingContentUpdate?.RequestId, _startArgs.Transition);
                    break;
                default:
                    break;
            }
            LoadWpEffect(_startArgs.WpEffectFilePathUsing);
        }

        private string GetPlayingFile() {
            return _startArgs.RuntimeType switch {
                "RImage" => PlayingFileWeb.PlayerWeb,
                "RImage3D" => PlayingFileWeb.PlayerWeb3D,
                "RVideo" => PlayingFileWeb.PlayerWeb,
                "RWeb" => PlayingFileWeb.PlayerWeb,
                _ => throw new ArgumentException(nameof(_startArgs.RuntimeType)),
            };
        }

        private void LoadWpEffect(string? wpEffectFilePath) {
            var type = Enum.TryParse<RuntimeType>(_startArgs.RuntimeType, out var runtime) ? runtime : RuntimeType.RUnknown;
            IReadOnlyList<WallpaperEffectProperty> properties;
            try {
                properties = WallpaperEffectProperties.Load(type, wpEffectFilePath);
            }
            catch (Exception ex) {
                Program.WriteToParent(new VirtualPaperMessageConsole() {
                    MsgType = ConsoleMessageType.Error,
                    Message = $"Failed to load effect config: {ex.Message}"
                });
                properties = WallpaperEffectProperties.Defaults(type);
            }
            foreach (var property in properties) {
                if (property.IsCheckbox) ExecuteCheckBoxSet(property.Name, bool.Parse(property.Value));
                else _scriptExecutor?.EnqueueEvent(Fields.PropertyListener, property.Name, property.Value);
            }
        }

        private void ExecuteCheckBoxSet(string propertyName, bool val) {
            switch (propertyName) {
                case nameof(UniverseCostumise.AtmosphereMusicReactive):
                case nameof(UniverseCostumise.SpectrumEnabled):
                    CrossThreadInvoker.InvokeOnUIThread(() => {
                        if (IsDisposed || _ctsConsoleIn.IsCancellationRequested) return;
                        _scriptExecutor?.EnqueueEvent(Fields.PropertyListener, propertyName, val);
                        _audioOptions = _audioOptions.With(propertyName, val);
                        if (!_audioOptions.IsEnabled) {
                            _audioBridge?.Dispose();
                            _audioBridge = null;
                            return;
                        }
                        if (_audioBridge == null) {
                            _audioBridge = new SystemAudioPlaybackBridge(_systemAudio, UpdateSystemAudioAsync);
                        }
                        _audioBridge?.SetEnabled(_audioOptions.IsEnabled);
                    });
                    break;
                case nameof(Picture3DCostumize.Parallax):
                    Interlocked.Exchange(ref _isParallaxOnFromUser, val ? 1 : 0);
                    RunParallax();
                    break;
                case nameof(Picture3DCostumize.TimeAtmoPerception):
                    RunTimePerception(val);
                    break;
                case nameof(Picture3DCostumize.ParallaxAutoDrift):
                case nameof(Picture3DCostumize.DepthOfField):
                case ParallaxProperties.DepthOfFieldGuide:
                case ParallaxProperties.DepthOfFieldGuideDragging:
                    _scriptExecutor?.EnqueueEvent(Fields.PropertyListener, propertyName, val);
                    break;
                default:
                    break;
            }
        }

        private void UpdateRectToWebview() {
            if (_webView2 == null || _webView2.CoreWebView2 == null) return;

            _scriptExecutor?.EnqueueEvent(Fields.UpdateDimensions, _windowRc.Right - _windowRc.Left, _windowRc.Bottom - _windowRc.Top);
        }

        private Task UpdateSystemAudioAsync(CancellationToken token) => CrossThreadInvoker.InvokeOnUIThreadAsync(async () => {
            token.ThrowIfCancellationRequested();
            if (_webView2.CoreWebView2 != null && _audioBridge != null)
                await _webView2.ExecuteScriptAsync(_audioBridge.CurrentScript);
        });
        #endregion

        #region time perception
        private void RunTimePerception(bool isTimePerceptionOn) {
            // 先停止旧任务
            _tpCts?.Cancel();
            _tpCts?.Dispose();
            _tpCts = null;

            if (isTimePerceptionOn) {
                _tpCts = new CancellationTokenSource();
                _ = TimePerceptionLoopAsync(_tpCts.Token);
            }
            else {
                // 通知 JS 关闭
                var payload = JsonSerializer.Serialize(new { enabled = false });
                _scriptExecutor?.EnqueueEvent(Fields.TimePerception, payload);
            }
        }

        /// <summary>
        /// 每天重新计算日出日落，下发参数给 JS
        /// </summary>
        private async Task TimePerceptionLoopAsync(CancellationToken ct) {
            while (!ct.IsCancellationRequested) {
                // 计算今日参数并下发
                await SendTimePerceptionConfigAsync();

                // 等到次日 00:01 再重新计算
                var now = DateTime.Now;
                var nextMidnight = now.Date.AddDays(1).AddMinutes(1);
                var delay = nextMidnight - now;

                try {
                    await Task.Delay(delay, ct);
                }
                catch (TaskCanceledException) {
                    break;
                }
            }
        }

        private async Task SendTimePerceptionConfigAsync() {
            var (latitude, longitude) = await Win32Util.GetSystemLocationAsync();
            var (sunriseLocal, sunsetLocal) = SunCalc.Calculate(DateTime.UtcNow.Date, latitude, longitude);

            var config = new {
                enabled = true,
                sunrise = sunriseLocal.ToString("HH:mm"),
                sunset = sunsetLocal.ToString("HH:mm"),
                transitionMinutes = 30,
                phases = new {
                    night = new { brightness = -0.30, hue = 0, saturate = -0.15, warmth = -0.55 },
                    dawn = new { brightness = -0.01, hue = 0, saturate = 0.02, warmth = 0.40 },
                    day = new { brightness = 0.0, hue = 0, saturate = 0.0, warmth = 0.0 },
                    dusk = new { brightness = -0.06, hue = 0, saturate = 0.05, warmth = 0.85 },
                }
            };

            var payload = JsonSerializer.Serialize(config);
            _scriptExecutor?.EnqueueEvent(Fields.TimePerception, payload);
        }

        private CancellationTokenSource? _tpCts;
        #endregion

        #region parallax

        private void StartParallax() {
            _scriptExecutor?.EnqueueEvent(Fields.StartParallax);
        }

        private void StopParallax() {
            _scriptExecutor?.EnqueueEvent(Fields.StopParallax);
        }

        /// <summary>
        /// 视差启动条件：用户开启 AND 鼠标在本壁纸上 AND IPC 未挂起（无全屏/焦点应用遮盖）
        /// </summary>
        private void RunParallax() {
            if (Interlocked.CompareExchange(ref _isParallaxOnFromUser, 0, 0) == 1 &&
                Interlocked.CompareExchange(ref _isParallaxOnFromMouse, 0, 0) == 1 &&
                Interlocked.CompareExchange(ref _isParallaxOnFromIpc, 0, 0) == 1) {
                StartParallax();
            }
            else {
                StopParallax();
            }
        }

        #endregion

        private StartArgsWeb _startArgs;
        private WebView _webView2 = null!;
        private WebViewScriptExecutor? _scriptExecutor;
        private readonly IpcSystemAudioSource _systemAudio;
        private SystemAudioPlaybackBridge? _audioBridge;
        private WallpaperAudioOptions _audioOptions;
        private bool _isPaused = false;
        private bool _isMuted;
        private bool _hasReadyContent;
        private readonly HashSet<string> _mappedWallpaperHosts = new(StringComparer.Ordinal);
        private sealed record PendingContentUpdate(string RequestId, StartArgsWeb Previous);
        private PendingContentUpdate? _pendingContentUpdate;
        private Native.RECT _windowRc;
        private Task _playbackTask = Task.CompletedTask;
        private int _isParallaxOnFromUser;      // 0=关闭, 1=开启（用户效果设置）
        private int _isParallaxOnFromMouse;     // 0=鼠标不在本壁纸上, 1=在（MouseEnter/Leave）
        private int _isParallaxOnFromIpc = 1;   // 0=IPC 挂起（全屏/焦点应用遮盖）, 1=IPC 允许（默认允许）
        private readonly CancellationTokenSource _ctsConsoleIn = new();
        private static readonly CoreWebView2EnvironmentOptions _environmentOptions = new() {
            AdditionalBrowserArguments = "--disk-cache-size=1 --autoplay-policy=no-user-gesture-required"
        };
    }
}
