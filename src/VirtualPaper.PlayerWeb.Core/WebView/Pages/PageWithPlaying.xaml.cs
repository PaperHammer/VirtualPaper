using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using VirtualPaper.Common;
using VirtualPaper.Common.Events;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Utils;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.Common.Utils.Players;
using VirtualPaper.Common.Utils.Storage;
using VirtualPaper.Common.Utils.ThreadContext;
using VirtualPaper.PlayerWeb.Core.Utils;
using VirtualPaper.PlayerWeb.Core.Utils.Interfaces;
using VirtualPaper.PlayerWeb.Core.Utils.PreviewSystem.Server;
using VirtualPaper.UIComponent.Templates;
using VirtualPaper.UIComponent.Utils;
using Windows.Foundation;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace VirtualPaper.PlayerWeb.Core.WebView.Pages {
    /// <summary>
    /// An empty page that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class PageWithPlaying : ArcPage, IEffectService {
        public override Type ArcType => typeof(PageWithPlaying);
        protected override bool IsMultiInstance => true;

        /// <summary>
        /// Payload key for an external development-server URL such as Vite.
        /// This extends the existing preview shell without changing its
        /// rendering or WebView initialization logic.
        /// </summary>
        public const string PreviewUrlPayloadKey = "PreviewUrl";

        /// <summary>
        /// Development-server URL used by editor preview when available.
        /// </summary>
        internal string? PreviewUrl { get; set; }

        public PageWithPlaying() {
            _lifetimeToken = _lifetimeCts.Token;
            this.InitializeComponent();
            ArcContext.AttachLoadingComponent(this.MainHost.LoadingControlHost);
        }

        protected override void OnEnter(FrameworkPayload? payload) {
            base.OnEnter(payload);
            Payload = payload;
            if (payload != null) {
                if (_ownerWindow != null) _ownerWindow.Closed -= OwnerWindow_Closed;
                payload.TryGet(NaviPayloadKey.ArcWindow.ToString(), out _ownerWindow);
                if (_ownerWindow != null) _ownerWindow.Closed += OwnerWindow_Closed;
                payload.TryGet(NaviPayloadKey.StartArgs.ToString(), out _startArgs);
                payload.TryGet(PreviewUrlPayloadKey, out string? previewUrl);
                PreviewUrl = previewUrl;
                // 预览窗口使用
                //payload.TryGet(NaviPayloadKey.ArcWindow.ToString(), out _arcWindow);
                payload.Set(NaviPayloadKey.IEffectService.ToString(), this);
                payload.Set(NaviPayloadKey.AvailableConfigTab.ToString(), DataConfigTab.GeneralEffect | DataConfigTab.GeneralInfo);
            }

            SidePanel.Visibility = _startArgs.IsPreview ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        }

        protected override void ArcPage_Unloaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) {
            OnUnloaded();
            base.ArcPage_Unloaded(sender, e);
        }

        private async void ArcPage_Loaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) {
            var loadingCtx = ArcContext?.LoadingContext;
            if (loadingCtx == null || _unloaded || _initializing)
                return;

            _initializing = true;
            try {
                await loadingCtx.RunAsync(async _ => {
                    await InitializeWebViewAsync();
                    _lifetimeToken.ThrowIfCancellationRequested();
                    _scriptExecutor = new WebViewScriptExecutor(Webview2);
                    await _loadedTcs.Task.WaitAsync(_lifetimeToken);
                });
            }
            catch (Exception) when (_lifetimeToken.IsCancellationRequested) { }
            catch (Exception ex) {
                ArcLog.GetLogger<PageWithPlaying>().Error(ex);
                OnUnloaded();
            }
        }

        private void ArcPage_SizeChanged(object sender, Microsoft.UI.Xaml.SizeChangedEventArgs e) {
            _pageRegion = new Rect() {
                Width = e.NewSize.Width,
                Height = e.NewSize.Height
            };
            UpdateRectToWebview();
        }

        /// <summary>
        /// Starts a PreviewServer for the file's directory and returns an
        /// http://127.0.0.1:{port}/{filename} URL.  The server is tracked
        /// for cleanup in <see cref="OnUnloaded"/>.
        /// </summary>
        private async Task<string> ServeFileAsync(string? filePath) {
            _lifetimeToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(filePath)) return string.Empty;
            var dir = Path.GetDirectoryName(filePath)!;
            var entry = Path.GetFileName(filePath);
            var server = new PreviewServer();
            try {
                await server.StartAsync(dir, new PreviewServerOptions {
                    AllowedOrigin = _shellServer is null
                        ? null
                        : $"http://127.0.0.1:{_shellServer.Port}"
                });
                _lifetimeToken.ThrowIfCancellationRequested();
                _resourceServers.Add(server);
                return server.GetUrl(entry);
            }
            catch {
                await StopServerAsync(server);
                throw;
            }
        }

        //private void InputLayer_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) {
        //    _isPointerInsidePage = true;
        //}

        //private void InputLayer_PointerMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) {
        //    //if (_isParallaxRunning != 1) return;

        //    var point = e.GetCurrentPoint(this);
        //    _mousePos = point.Position;
        //}

        //private void InputLayer_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) {
        //    _isPointerInsidePage = false;
        //}

        #region effect change from ui
        public void UpdateEffectValue<T>(EffectValueChanged<T> e) {
            switch (e.Value) {
                case double:
                case int:
                    _scriptExecutor?.EnqueueState($"{Fields.PropertyListener}:{e.PropertyName}",
                        Fields.PropertyListener, e.PropertyName, e.Value);
                    break;
                case bool b:
                    ExecuteCheckBoxSet(e.PropertyName, b);
                    break;
                case string s:
                    break;
                default:
                    break;
            }
        }
        #endregion

        #region parallax        
        //private void StartParallax() {
        //    if (Interlocked.CompareExchange(ref _isParallaxRunning, 1, 0) == 1) return;

        //    Task.Run(async () => {
        //        try {
        //            int lastX = int.MinValue;
        //            int lastY = int.MinValue;
        //            bool lastInside = false;

        //            while (_isParallaxRunning == 1) {
        //                int x = (int)_mousePos.X;
        //                int y = (int)_mousePos.Y;

        //                if ((_arcWindow?.IsActive ?? false) && _isPointerInsidePage) {
        //                    _scriptExecutor?.EnqueueState(
        //                        key: "MouseMove",
        //                        functionName: Fields.MouseMove,
        //                        x, y
        //                    );
        //                    lastX = x;
        //                    lastY = y;
        //                }
        //                else if (lastInside) {
        //                    _scriptExecutor?.EnqueueState(
        //                        key: "MouseOut",
        //                        functionName: Fields.MouseOut
        //                    );
        //                }

        //                lastInside = _isPointerInsidePage;
        //            }
        //        }
        //        catch (Exception e) {
        //            ArcLog.GetLogger<PageWithPlaying>().Error("[Parallax] Loop error", e);
        //        }
        //    });
        //}

        //private void StopParallax() {
        //    if (Interlocked.CompareExchange(ref _isParallaxRunning, 0, 1) == 0) return;
        //    _scriptExecutor?.EnqueueState(
        //        key: "MouseOut",
        //        functionName: Fields.MouseOut
        //    );
        //}
        private void StartParallax() {
            _scriptExecutor?.EnqueueEvent(Fields.StartParallax);
        }

        private void StopParallax() {
            _scriptExecutor?.EnqueueEvent(Fields.StopParallax);
        }

        private void RunParallax(bool isParallaxOn) {
            if (isParallaxOn) {
                StartParallax();
            }
            else {
                StopParallax();
            }
        }
        #endregion

        #region time perception
        private void RunTimePerception(bool isTimePerceptionOn) {
            // 先停止旧任务
            _tpCts?.Cancel();
            _tpCts?.Dispose();
            _tpCts = null;

            if (_lifetimeToken.IsCancellationRequested) return;
            if (isTimePerceptionOn) {
                _tpCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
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
            try {
                while (!ct.IsCancellationRequested) {
                    // 计算今日参数并下发
                    await SendTimePerceptionConfigAsync(ct);

                    // 等到次日 00:01 再重新计算
                    var now = DateTime.Now;
                    var nextMidnight = now.Date.AddDays(1).AddMinutes(1);
                    var delay = nextMidnight - now;
                    await Task.Delay(delay, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) { ArcLog.GetLogger<PageWithPlaying>().Error(ex); }
        }

        private async Task SendTimePerceptionConfigAsync(CancellationToken token) {
            var (latitude, longitude) = await Win32Util.GetSystemLocationAsync().WaitAsync(token);
            token.ThrowIfCancellationRequested();
            var (sunriseLocal, sunsetLocal) = SunCalc.Calculate(DateTime.UtcNow.Date, latitude, longitude);

            //DebugUtil.Output($"sunriseLocal: {sunriseLocal:HH:mm}");
            //DebugUtil.Output($"sunriseLocal: {sunsetLocal:HH:mm}");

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

        #region webview2 event
        private async Task InitializeWebViewAsync() {
            var env = await AppServiceLocator.Services.GetRequiredService<UiWebViewEnvironment>().CreateAsync();
            _lifetimeToken.ThrowIfCancellationRequested();
            await Webview2.EnsureCoreWebView2Async(env);
            _lifetimeToken.ThrowIfCancellationRequested();

            Webview2.CoreWebView2.ProcessFailed += CoreWebView2_ProcessFailed;
            Webview2.CoreWebView2.DownloadStarting += CoreWebView2_DownloadStarting;

            string playingFile = GetPlayingFile();
            var shellDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PLAYER_Web");
            var entry = Path.GetFileName(playingFile); // default.html or 3d_depth_map.html

            var server = new PreviewServer();
            try {
                await server.StartAsync(shellDir);
                _lifetimeToken.ThrowIfCancellationRequested();
                _shellServer = server;
                Webview2.CoreWebView2.Navigate(server.GetUrl(entry));
            }
            catch {
                await StopServerAsync(server);
                throw;
            }
        }

        private void CoreWebView2_ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e) {
            if (_lifetimeToken.IsCancellationRequested) return;
            // Expected behavior: DebugActiveProcess(CEF_D3DRenderingSubProcess)
            // Ref: https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2processfailedkind
            if (e.Reason == CoreWebView2ProcessFailedReason.Unresponsive)
                return;

            ArcLog.GetLogger<PageWithPlaying>().Error($"CoreWebView2 process failed: {e.Reason}");
        }

        private void CoreWebView2_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e) {
            // Cancel user requested downloads.
            e.Cancel = true;
        }

        private async void Webview2_NavigationCompleted(WebView2 sender, CoreWebView2NavigationCompletedEventArgs args) {
            if (_lifetimeToken.IsCancellationRequested) return;
            try { await CompleteNavigationAsync(args); }
            catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
            catch (Exception ex) {
                if (!_lifetimeToken.IsCancellationRequested && !_loadedTcs.TrySetException(ex))
                    ArcLog.GetLogger<PageWithPlaying>().Error(ex);
            }
        }

        private async Task CompleteNavigationAsync(CoreWebView2NavigationCompletedEventArgs args) {
            if (!args.IsSuccess) {
                var error = new InvalidOperationException($"WebView navigation failed: {args.WebErrorStatus}");
                if (!_loadedTcs.TrySetException(error)) ArcLog.GetLogger<PageWithPlaying>().Error(error);
                return;
            }

            switch (_startArgs.RuntimeType) {
                case "RImage":
                    Webview2.IsHitTestVisible = true;
                    UpdateRectToWebview();
                    _scriptExecutor?.EnqueueEvent(Fields.ResourceLoad, _startArgs.RuntimeType,
                        await ServeFileAsync(_startArgs.FilePath));
                    break;
                case "RWeb":
                    Webview2.IsHitTestVisible = true;
                    UpdateRectToWebview(); {
                        string url;
                        if (!string.IsNullOrEmpty(PreviewUrl)) {
                            url = PreviewUrl;
                        }
                        else {
                            url = Webview2.CoreWebView2.GetVirtualHostUrl(_startArgs.FilePath);
                        }
                        if (!string.IsNullOrEmpty(url))
                            url += $"?_t={DateTime.Now.Ticks}";
                        _scriptExecutor?.EnqueueEvent(Fields.ResourceLoad, _startArgs.RuntimeType, url);
                    }
                    break;
                case "RVideo":
                    UpdateRectToWebview();
                    _scriptExecutor?.EnqueueEvent(Fields.ResourceLoad, _startArgs.RuntimeType,
                        await ServeFileAsync(_startArgs.FilePath));
                    break;
                case "RImage3D":
                    Webview2.IsHitTestVisible = true;
                    UpdateRectToWebview();
                    _scriptExecutor?.EnqueueEvent(Fields.ResourceLoad,
                        await ServeFileAsync(_startArgs.FilePath),
                        await ServeFileAsync(_startArgs.DepthFilePath));
                    break;
                default:
                    break;
            }
            _lifetimeToken.ThrowIfCancellationRequested();
            LoadWpEffect(_startArgs.WpEffectFilePathUsing);
            _scriptExecutor?.EnqueueEvent(Fields.Play);

            if (!_devToolsOpened) {
                _devToolsOpened = true;
#if DEBUG
                Webview2.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = true;
                Webview2.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                Webview2.CoreWebView2.OpenDevToolsWindow();
#else
                // Don't allow contextmenu and devtools.
                Webview2.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
                Webview2.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
#endif
                // Runtime debug mode: open DevTools even in Release builds (for editor Debug button)
                if (_startArgs.IsDebug) {
                    Webview2.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = true;
                    Webview2.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                    Webview2.CoreWebView2.OpenDevToolsWindow();
                }
            }

            _loadedTcs.TrySetResult();
        }

        private void CoreWebView2_ProcessFailed(CoreWebView2 sender, CoreWebView2ProcessFailedEventArgs args) {
            ArcLog.GetLogger<PageWithPlaying>().Error(args.Reason.ToString());
        }
        #endregion

        #region utils
        private string GetPlayingFile() {
            return _startArgs.RuntimeType switch {
                "RImage" => PlayingFileWeb.PlayerWeb,
                "RImage3D" => PlayingFileWeb.PlayerWeb3D,
                "RVideo" => PlayingFileWeb.PlayerWeb,
                "RWeb" => PlayingFileWeb.PlayerWeb,   // RWeb 同样用 default.html 作为宿主页
                _ => throw new ArgumentException(nameof(_startArgs.RuntimeType)),
            };
        }

        private void UpdateRectToWebview() {
            if (_lifetimeToken.IsCancellationRequested || Webview2 == null || Webview2.CoreWebView2 == null) return;

            _scriptExecutor?.EnqueueState(Fields.UpdateDimensions, Fields.UpdateDimensions,
                _pageRegion.Right - _pageRegion.Left, _pageRegion.Bottom - _pageRegion.Top);
        }

        private void LoadWpEffect(string? wpEffectFilePath) {
            // 旧配置可能没有律动字段，切换后先清除上一份配置的运行状态
            ExecuteCheckBoxSet(nameof(UniverseCostumise.AtmosphereMusicReactive), false);
            try {
                if (wpEffectFilePath == null) return;

                foreach (var item in JsonNodeUtil.GetReadonlyJson(wpEffectFilePath).EnumerateObject()) {
                    string uiElementType = item.Value.GetProperty("Type").ToString();
                    if (!uiElementType.Equals("Button", StringComparison.OrdinalIgnoreCase) && !uiElementType.Equals("Label", StringComparison.OrdinalIgnoreCase)) {
                        if (uiElementType.Equals("Slider", StringComparison.OrdinalIgnoreCase) ||
                            uiElementType.Equals("Dropdown", StringComparison.OrdinalIgnoreCase) ||
                            uiElementType.Equals("Color", StringComparison.OrdinalIgnoreCase) ||
                            uiElementType.Equals("Textbox", StringComparison.OrdinalIgnoreCase)) {
                            _scriptExecutor?.EnqueueEvent(Fields.PropertyListener, item.Name, item.Value.GetProperty("Value").ToString());
                        }
                        else if (uiElementType.Equals("Checkbox", StringComparison.OrdinalIgnoreCase)) {
                            ExecuteCheckBoxSet(item.Name, bool.Parse(item.Value.GetProperty("Value").ToString()));
                        }
                    }
                }
            }
            catch (Exception ex) {
                ArcLog.GetLogger<PageWithPlaying>().Error(ex);
            }
        }

        private void ExecuteCheckBoxSet(string propertyName, bool val) {
            switch (propertyName) {
                case nameof(UniverseCostumise.AtmosphereMusicReactive):
                    _scriptExecutor?.EnqueueEvent(Fields.PropertyListener, propertyName, val);
                    if (val && _audioBridge == null && !_unloaded)
                        _audioBridge = new SystemAudioPlaybackBridge(AppServiceLocator.Services.GetRequiredService<ISystemAudioSource>(), UpdateSystemAudioAsync);
                    _audioBridge?.SetEnabled(val);
                    break;
                case nameof(Picture3DCostumize.Parallax):
                    RunParallax(val);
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

        private void OnUnloaded() {
            if (_unloaded) return;
            _unloaded = true;
            if (_ownerWindow != null) _ownerWindow.Closed -= OwnerWindow_Closed;
            _ownerWindow = null;
            _lifetimeCts.Cancel();
            _loadedTcs.TrySetCanceled(_lifetimeToken);
            _tpCts?.Cancel();
            _tpCts?.Dispose();
            _tpCts = null;
            _audioBridge?.Dispose();
            _scriptExecutor?.Dispose();
            _scriptExecutor = null;
            Payload = null;
            var shell = _shellServer;
            _shellServer = null;
            if (shell != null) _ = StopServerAsync(shell);
            foreach (var server in _resourceServers) _ = StopServerAsync(server);
            _resourceServers.Clear();
            try {
                if (Webview2?.CoreWebView2 is { } core) {
                    core.ProcessFailed -= CoreWebView2_ProcessFailed;
                    core.DownloadStarting -= CoreWebView2_DownloadStarting;
                }
                Webview2!.NavigationCompleted -= Webview2_NavigationCompleted;
                Webview2?.Close();
            }
            catch (Exception ex) { ArcLog.GetLogger<PageWithPlaying>().Error(ex); }
            finally { _lifetimeCts.Dispose(); }
        }

        private void OwnerWindow_Closed(object sender, Microsoft.UI.Xaml.WindowEventArgs args) => OnUnloaded();

        private Task UpdateSystemAudioAsync(CancellationToken token) => CrossThreadInvoker.InvokeOnUIThreadAsync(async () => {
            token.ThrowIfCancellationRequested();
            if (!_unloaded && Webview2.CoreWebView2 != null && _audioBridge != null)
                await Webview2.ExecuteScriptAsync(_audioBridge.CurrentScript);
        });

        private static async Task StopServerAsync(PreviewServer server) {
            try { await server.StopAsync(); }
            catch (Exception ex) { ArcLog.GetLogger<PageWithPlaying>().Error(ex); }
        }
        #endregion

        private WebViewScriptExecutor? _scriptExecutor;
        private SystemAudioPlaybackBridge? _audioBridge;
        private StartArgsWeb _startArgs = null!;
        //private ArcWindow? _arcWindow;
        //private Point _mousePos;
        private Rect _pageRegion;
        //private volatile int _isParallaxRunning = 0; // 0 = stopped, 1 = running
        //private bool _isPointerInsidePage;
        private bool _devToolsOpened;
        private readonly TaskCompletionSource _loadedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _lifetimeCts = new();
        private readonly CancellationToken _lifetimeToken;
        private bool _unloaded;
        private bool _initializing;
        private ArcWindow? _ownerWindow;
        private PreviewServer? _shellServer;
        private readonly List<PreviewServer> _resourceServers = [];
    }
}
