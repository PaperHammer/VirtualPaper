using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using CommandLine;
using Microsoft.Web.WebView2.Core;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.ScreenSaver.Effects;
using VirtualPaper.ScreenSaver.Runtime;
using VirtualPaper.ScreenSaver.Utils;

namespace VirtualPaper.ScreenSaver {
    public partial class MainWindow : Window {
        public MainWindow(string[] args) {
            _stopToken = _lifetime.Token;
            _startArgs = Parser.Default.ParseArguments<StartArgs>(args)
                .MapResult(value => value, _ => throw new ArgumentException("Invalid screen saver arguments."));
            _content = new ScreenSaverContent(_startArgs.GetPlaybackData());
            Mouse.OverrideCursor = Cursors.None;
            InitializeComponent();
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e) {
            _lifetime.Cancel();
            _contentReady.Fail();
            _bubble?.Dispose();
            if (Webview2.CoreWebView2 is { } core) {
                core.NavigationCompleted -= Webview2_NavigationCompleted;
                core.WebMessageReceived -= Content_WebMessageReceived;
                core.ProcessFailed -= Webview2_ProcessFailed;
            }
        }

        protected override void OnClosed(EventArgs e) {
            Mouse.OverrideCursor = null;
            _lifetime.Dispose();
            base.OnClosed(e);
        }

        protected override async void OnContentRendered(EventArgs e) {
            base.OnContentRendered(e);
            // 在 WebView 初始化之前监听关闭命令，启动中也能被输入取消
            _ = Task.Run(() => StdInListenerAsync(_stopToken));
            if (!_content.Data.IsPreview) _ = Task.Run(() => new TaskManagerListener().RunAsync(_stopToken));
            try {
                await InitializeWebViewAsync().WaitAsync(TimeSpan.FromSeconds(45), _stopToken);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception ex) { FailStartup(ex); }
        }

        private async Task StdInListenerAsync(CancellationToken token) {
            try {
                while (!token.IsCancellationRequested) {
                    string? message = await Console.In.ReadLineAsync(token).ConfigureAwait(false);
                    if (message == null) break;
                    if (string.IsNullOrWhiteSpace(message)) continue;
                    try {
                        if (JsonSerializer.Deserialize(message, IpcMessageContext.Default.IpcMessage) is VirtualPaperCloseCmd) break;
                    }
                    catch (JsonException ex) { LogError($"Invalid screen saver command: {ex.Message}"); }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (IOException ex) { LogError($"Screen saver input closed: {ex.Message}"); }
            finally { App.ShutDown(); }
        }

        private async Task InitializeWebViewAsync() {
            var environment = await CoreWebView2Environment.CreateAsync(null, Constants.CommonPaths.TempScrWebView2Dir,
                new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--disk-cache-size=1 --autoplay-policy=no-user-gesture-required" });
            _stopToken.ThrowIfCancellationRequested();
            await Webview2.EnsureCoreWebView2Async(environment);
            _stopToken.ThrowIfCancellationRequested();
            var core = Webview2.CoreWebView2;
            core.ProcessFailed += Webview2_ProcessFailed;
            core.NavigationCompleted += Webview2_NavigationCompleted;
            core.WebMessageReceived += Content_WebMessageReceived;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.IsMuted = true;
            core.SetVirtualHostNameToFolderMapping("screensaver.localhost", Path.Combine(AppContext.BaseDirectory, "PLAYER_Web"),
                CoreWebView2HostResourceAccessKind.DenyCors);
            // 3D 纹理由宿主 WebGL 跨域读取，普通 Web 素材仍使用 DenyCors
            core.SetVirtualHostNameToFolderMapping(_content.Resource.HostName, _content.Resource.Root,
                _content.DepthResource.HasValue ? CoreWebView2HostResourceAccessKind.Allow : CoreWebView2HostResourceAccessKind.DenyCors);
            _pageUrl = $"https://screensaver.localhost/{_content.PageName}";
            core.Navigate(_pageUrl);
            if (!await _contentReady.WaitAsync(_stopToken))
                throw new InvalidDataException("Screen saver content could not be loaded.");
            _stopToken.ThrowIfCancellationRequested();
            if (_startArgs.DynamicEffect == "Bubble") {
                _bubble = new Bubble(this, canvas);
                _bubble.Start();
            }
            App.WriteToParent(new VirtualPaperMessageWallpaperLoaded { Success = true });
        }

        private async void Webview2_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e) {
            if (_lifetime.IsCancellationRequested) return;
            if (!e.IsSuccess) { _contentReady.Fail(); return; }
            try {
                // 保留旧版无效果配置的默认显示，不能让 base.js 的初始零值把素材变黑
                await ExecuteAsync(ScreenSaverContent.Script("propertyListener", "Saturation", "1"));
                await ExecuteAsync(ScreenSaverContent.Script("propertyListener", "Brightness", "1"));
                await ExecuteAsync(ScreenSaverContent.Script("propertyListener", "Contrast", "1"));
                await ExecuteAsync(ScreenSaverContent.Script("propertyListener", "Scaling", "2"));
                if (!_content.DepthResource.HasValue) await ExecuteAsync(ScreenSaverContent.Script("audioMuteChanged", true));
                await ExecuteAsync(ScreenSaverContent.Script("playbackChanged", false));
                string[] effectScripts;
                try { effectScripts = _content.ReadEffectScripts().ToArray(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) {
                    // 可选特效配置损坏时沿用默认效果，不阻止正常素材显示
                    LogError($"Screen saver effect configuration is unavailable; using defaults: {ex.Message}");
                    effectScripts = [];
                }
                foreach (string script in effectScripts) await ExecuteAsync(script);
                await ExecuteAsync(_content.LoadScript(_contentReady.Id));
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception ex) { FailStartup(ex); }
        }

        private void Content_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e) {
            if (!_stopToken.IsCancellationRequested && _pageUrl != null)
                ScreenSaverContent.TryCompleteLoad(_contentReady, e.Source, _pageUrl, e.WebMessageAsJson);
        }

        private Task<string> ExecuteAsync(string script) {
            _stopToken.ThrowIfCancellationRequested();
            return Webview2.ExecuteScriptAsync(script);
        }

        private void Webview2_ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e) =>
            FailStartup(new InvalidOperationException($"Screen saver WebView2 process failed: {e.ProcessFailedKind}"));

        private void FailStartup(Exception exception) {
            if (_failed || _stopToken.IsCancellationRequested) return;
            _failed = true;
            LogError(exception.Message);
            _contentReady.Fail();
            App.WriteToParent(new VirtualPaperMessageWallpaperLoaded { Success = false });
            App.ShutDown(1);
        }

        private static void LogError(string message) => App.WriteToParent(new VirtualPaperMessageConsole {
            MsgType = ConsoleMessageType.Error, Message = message,
        });

        private readonly StartArgs _startArgs;
        private readonly ScreenSaverContent _content;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly CancellationToken _stopToken;
        private readonly WallpaperUpdateRequest _contentReady = new();
        private string? _pageUrl;
        private Bubble? _bubble;
        private bool _failed;
    }
}
