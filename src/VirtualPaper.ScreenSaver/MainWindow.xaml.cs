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
            _startupData = _startArgs.GetPlaybackData();
            Mouse.OverrideCursor = Cursors.None;
            InitializeComponent();
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e) {
            _lifetime.Cancel();
            _contentReady?.Fail();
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
            _ = Task.Run(() => StdInListenerAsync(_stopToken));
            if (!_startupData.IsPreview) _ = Task.Run(() => new TaskManagerListener().RunAsync(_stopToken));
            try { await InitializeWebViewAsync().WaitAsync(TimeSpan.FromSeconds(45), _stopToken); }
            catch (OperationCanceledException) when (_stopToken.IsCancellationRequested) { }
            catch (Exception ex) { FailPlayer(ex); }
        }

        private async Task StdInListenerAsync(CancellationToken token) {
            try {
                while (!token.IsCancellationRequested) {
                    string? message = await Console.In.ReadLineAsync(token).ConfigureAwait(false);
                    if (message == null) break;
                    if (string.IsNullOrWhiteSpace(message)) continue;
                    try {
                        var command = JsonSerializer.Deserialize(message, IpcMessageContext.Default.IpcMessage);
                        if (command is VirtualPaperCloseCmd) break;
                        if (command is VirtualPaperUpdateCmd update)
                            await Dispatcher.InvokeAsync(() => { _ = UpdateContentAsync(update); });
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
            try { await LoadContentAsync(new ScreenSaverContent(_startupData), null); }
            catch (Exception ex) when (_startArgs.KeepOnLoadFailure && ex is (IOException or InvalidDataException or ArgumentException)) {
                LogError(ex.Message);
                App.WriteToParent(new VirtualPaperMessageWallpaperLoaded { Success = false });
            }
        }

        private async Task UpdateContentAsync(VirtualPaperUpdateCmd update) {
            if (_stopToken.IsCancellationRequested || update.RequestId == null) return;
            try {
                if (update.Cancel) { _contentReady?.Complete(_contentReady.Id, false); return; }
                var data = JsonSerializer.Deserialize(update.Args ?? "", StartArgsWebContext.Default.StartArgsWeb)
                    ?? throw new InvalidDataException("Screen saver update is empty.");
                await LoadContentAsync(new ScreenSaverContent(data), update.RequestId);
            }
            catch (OperationCanceledException) when (_stopToken.IsCancellationRequested) { }
            catch (Exception ex) {
                LogError(ex.Message);
                App.WriteToParent(new VirtualPaperMessageWallpaperLoaded { RequestId = update.RequestId, Success = false });
            }
        }

        private async Task LoadContentAsync(ScreenSaverContent content, string? parentRequestId) {
            await _updates.WaitAsync(_stopToken);
            try {
                _content = content;
                var ready = new WallpaperUpdateRequest();
                _contentReady = ready;
                var core = Webview2.CoreWebView2;
                if (!_mappedHosts.Contains(content.Resource.HostName)) {
                    core.SetVirtualHostNameToFolderMapping(content.Resource.HostName, content.Resource.Root,
                        content.DepthResource.HasValue ? CoreWebView2HostResourceAccessKind.Allow : CoreWebView2HostResourceAccessKind.DenyCors);
                    _mappedHosts.Add(content.Resource.HostName);
                }
                string page = $"https://screensaver.localhost/{content.PageName}";
                if (_pageUrl == page) await LoadSourceAsync(content, ready.Id);
                else { _pageUrl = page; core.Navigate(page); }
                bool success = await ready.WaitAsync(_stopToken);
                _stopToken.ThrowIfCancellationRequested();
                App.WriteToParent(new VirtualPaperMessageWallpaperLoaded { RequestId = parentRequestId, Success = success });
                if (!success && parentRequestId == null && !_startArgs.KeepOnLoadFailure) App.ShutDown(1);
                if (success && _bubble == null && _startArgs.DynamicEffect == "Bubble") {
                    _bubble = new Bubble(this, canvas);
                    _bubble.Start();
                }
            }
            finally { _contentReady = null; _updates.Release(); }
        }

        private async void Webview2_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e) {
            if (_stopToken.IsCancellationRequested || _contentReady == null || _content == null) return;
            if (!e.IsSuccess) { _contentReady.Fail(); return; }
            try { await LoadSourceAsync(_content, _contentReady.Id); }
            catch (OperationCanceledException) when (_stopToken.IsCancellationRequested) { }
            catch (Exception ex) { LogError(ex.Message); _contentReady?.Fail(); }
        }

        private async Task LoadSourceAsync(ScreenSaverContent content, string requestId) {
            // 跨类型切换先停止旧视差，参数随后由共用默认值与当前壁纸配置完整下发
            await ExecuteAsync(ScreenSaverContent.Script("stopParallax"));
            await ExecuteAsync(ScreenSaverContent.Script("propertyListener", "ParallaxAutoDrift", false));
            if (!content.DepthResource.HasValue) await ExecuteAsync(ScreenSaverContent.Script("audioMuteChanged", true));
            await ExecuteAsync(ScreenSaverContent.Script("playbackChanged", false));
            string[] scripts;
            try { scripts = content.ReadEffectScripts().ToArray(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException) {
                LogError($"Screen saver effect configuration is unavailable; using defaults: {ex.Message}");
                scripts = content.ReadEffectScripts(defaultsOnly: true).ToArray();
            }
            foreach (string script in scripts) await ExecuteAsync(script);
            await ExecuteAsync(content.LoadScript(requestId));
        }

        private void Content_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e) {
            if (!_stopToken.IsCancellationRequested && _pageUrl != null && _contentReady is { } ready)
                ScreenSaverContent.TryCompleteLoad(ready, e.Source, _pageUrl, e.WebMessageAsJson);
        }

        private Task<string> ExecuteAsync(string script) {
            _stopToken.ThrowIfCancellationRequested();
            return Webview2.ExecuteScriptAsync(script);
        }

        private void Webview2_ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e) =>
            FailPlayer(new InvalidOperationException($"Screen saver WebView2 process failed: {e.ProcessFailedKind}"));

        private void FailPlayer(Exception exception) {
            if (_failed || _stopToken.IsCancellationRequested) return;
            _failed = true;
            LogError(exception.Message);
            _contentReady?.Fail();
            App.WriteToParent(new VirtualPaperMessageWallpaperLoaded { Success = false });
            App.ShutDown(1);
        }

        private static void LogError(string message) => App.WriteToParent(new VirtualPaperMessageConsole {
            MsgType = ConsoleMessageType.Error, Message = message,
        });

        private readonly StartArgs _startArgs;
        private ScreenSaverContent? _content;
        private readonly StartArgsWeb _startupData;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly CancellationToken _stopToken;
        private WallpaperUpdateRequest? _contentReady;
        private readonly SemaphoreSlim _updates = new(1, 1);
        private readonly HashSet<string> _mappedHosts = new(StringComparer.OrdinalIgnoreCase);
        private string? _pageUrl;
        private Bubble? _bubble;
        private bool _failed;
    }
}
