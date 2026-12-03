using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.ScreenSaver.Effects;
using VirtualPaper.ScreenSaver.Runtime;

namespace VirtualPaper.ScreenSaver {
    public partial class MainWindow : Window, IScreenSaverContentView {
        public MainWindow(Task<CoreWebView2Environment> environment, string effect) {
            _stopToken = _lifetime.Token;
            _environment = environment;
            _effect = effect;
            InitializeComponent();
        }

        public StartArgsWeb? DisplayedData { get; private set; }
        public bool IsPlaybackStarted { get; private set; }
        public event EventHandler? PlayerFailed;

        internal void UpdateOverlay(ScreenSaverOverlayText text) {
            ClockText.Text = text.Clock;
            DateText.Text = text.Date;
            ClockText.Visibility = string.IsNullOrEmpty(text.Clock) ? Visibility.Collapsed : Visibility.Visible;
            DateText.Visibility = string.IsNullOrEmpty(text.Date) ? Visibility.Collapsed : Visibility.Visible;
            OverlayPanel.Visibility = ClockText.Visibility == Visibility.Visible || DateText.Visibility == Visibility.Visible
                ? Visibility.Visible : Visibility.Collapsed;
            OverlayPanel.Language = System.Windows.Markup.XmlLanguage.GetLanguage(text.Language);
        }

        public async Task<bool> ShowContentAsync(StartArgsWeb data, CancellationToken token) {
            if (ReferenceEquals(DisplayedData, data)) return true;
            try {
                await (_initialization ??= InitializeWebViewAsync()).WaitAsync(TimeSpan.FromSeconds(45), token);
                return await LoadContentAsync(new ScreenSaverContent(data), token);
            }
            catch (OperationCanceledException) when (_stopToken.IsCancellationRequested) { return false; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException) { LogError(ex.Message); return false; }
        }

        public async Task<double> GetVideoPositionAsync() {
            if (DisplayedData?.RuntimeType != "RVideo") return 0;
            string json = await ExecuteAsync("document.getElementById('videoEle')?.currentTime ?? 0");
            return double.TryParse(json, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double position)
                && double.IsFinite(position) && position >= 0 ? position : 0;
        }

        public async Task ResumeAsync(double position) {
            if (DisplayedData?.RuntimeType == "RVideo")
                await ExecuteAsync("(()=>{const v=document.getElementById('videoEle');if(v&&Number.isFinite(v.duration)&&v.duration>0)v.currentTime="
                    + JsonSerializer.Serialize(position) + "%v.duration;})();");
            await ExecuteAsync(ScreenSaverContent.Script("playbackChanged", false));
            IsPlaybackStarted = true;
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e) {
            _lifetime.Cancel();
            _shown.TrySetCanceled(_stopToken);
            _contentReady?.Fail();
            _bubble?.Dispose();
            if (Webview2.CoreWebView2 is { } core) {
                core.NavigationCompleted -= Webview2_NavigationCompleted;
                core.WebMessageReceived -= Content_WebMessageReceived;
                core.ProcessFailed -= Webview2_ProcessFailed;
            }
        }

        protected override void OnClosed(EventArgs e) {
            _lifetime.Dispose();
            base.OnClosed(e);
        }

        protected override void OnContentRendered(EventArgs e) {
            base.OnContentRendered(e);
            _shown.TrySetResult();
        }

        private async Task InitializeWebViewAsync() {
            await _shown.Task.WaitAsync(_stopToken);
            var environment = await _environment.WaitAsync(_stopToken);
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
        }

        private async Task<bool> LoadContentAsync(ScreenSaverContent content, CancellationToken token) {
            await _updates.WaitAsync(token);
            try {
                DisplayedData = null;
                IsPlaybackStarted = false;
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
                bool success = await ready.WaitAsync(token);
                _stopToken.ThrowIfCancellationRequested();
                if (success) DisplayedData = content.Data;
                if (success && _bubble == null && _effect == "Bubble") {
                    _bubble = new Bubble(this, canvas);
                    _bubble.Start();
                }
                return success;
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
            // 各屏先准备同一候选，宿主收到全部就绪后统一开始播放
            await ExecuteAsync(ScreenSaverContent.Script("playbackChanged", true));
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
            PlayerFailed?.Invoke(this, EventArgs.Empty);
        }

        private static void LogError(string message) => App.WriteToParent(new VirtualPaperMessageConsole {
            MsgType = ConsoleMessageType.Error, Message = message,
        });

        private ScreenSaverContent? _content;
        private readonly Task<CoreWebView2Environment> _environment;
        private readonly string _effect;
        private Task? _initialization;
        private readonly TaskCompletionSource _shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
