using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Globalization;
using CommandLine;
using Microsoft.Web.WebView2.Core;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.ScreenSaver.Utils;

namespace VirtualPaper.ScreenSaver.Runtime;

// 一份 IPC 和内容调度服务多个显示窗口，各屏不另建轮播模式或计时器
internal sealed class ScreenSaverHost : IDisposable {
    public ScreenSaverHost() { _token = _lifetime.Token; }
    public bool IsStopping => _token.IsCancellationRequested;

    public async Task StartAsync(string[] arguments) {
        _token.ThrowIfCancellationRequested();
        _args = Parser.Default.ParseArguments<StartArgs>(arguments)
            .MapResult(value => value, _ => throw new ArgumentException("Invalid screen saver arguments."));
        _layout = string.IsNullOrWhiteSpace(_args.Displays) ? new ScreenSaverDisplayLayout {
            Displays = [new ScreenSaverDisplay { DeviceId = "primary", IsPrimary = true,
                Width = Native.GetSystemMetrics(0), Height = Native.GetSystemMetrics(1) }],
        } : JsonSerializer.Deserialize(_args.Displays, ScreenSaverDisplayContext.Default.ScreenSaverDisplayLayout)
            ?? throw new InvalidDataException("Screen saver display layout is empty.");
        var data = _args.GetPlaybackData();
        if (_layout.GetTargets().Length == 0)
            throw new InvalidOperationException("No connected screen saver display is available.");
        Mouse.OverrideCursor = Cursors.None;
        // 所有 WebView 共用浏览器环境和资料目录，每个显示窗口保留自己的渲染尺寸
        _environment = CoreWebView2Environment.CreateAsync(null, Constants.CommonPaths.TempScrWebView2Dir,
            new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--disk-cache-size=1 --autoplay-policy=no-user-gesture-required" });
        _ = Task.Run(() => ListenAsync(_token));
        if (!_args.IsPreview) _ = Task.Run(() => new TaskManagerListener().RunAsync(_token));
        await ApplyRequestAsync(data, null);
    }

    private async Task ListenAsync(CancellationToken token) {
        try {
            while (!token.IsCancellationRequested) {
                string? line = await Console.In.ReadLineAsync(token).ConfigureAwait(false);
                if (line == null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                try {
                    var message = JsonSerializer.Deserialize(line, IpcMessageContext.Default.IpcMessage);
                    if (message is VirtualPaperCloseCmd) break;
                    if (message is VirtualPaperAudioState audio) {
                        _systemAudio.Accept(audio);
                        continue;
                    }
                    await Application.Current.Dispatcher.InvokeAsync(() => {
                        if (message is VirtualPaperUpdateCmd update) _ = UpdateContentAsync(update);
                        else if (message is VirtualPaperScreenSaverDisplaysCmd displays) _ = UpdateLayoutAsync(displays.Layout);
                    });
                }
                catch (JsonException ex) { LogError(ex.Message); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (IOException ex) { LogError(ex.Message); }
        finally { App.ShutDown(); }
    }

    private async Task UpdateContentAsync(VirtualPaperUpdateCmd update) {
        if (_token.IsCancellationRequested || update.RequestId == null) return;
        try {
            if (update.Cancel) { Fail(); return; }
            var data = JsonSerializer.Deserialize(update.Args ?? "", StartArgsWebContext.Default.StartArgsWeb)
                ?? throw new InvalidDataException("Screen saver update is empty.");
            await ApplyRequestAsync(data, update.RequestId);
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception ex) { LogError(ex.Message); Report(update.RequestId, false); }
    }

    private async Task ApplyRequestAsync(StartArgsWeb data, string? requestId) {
        await _updates.WaitAsync(_token);
        try {
            bool success;
            try { success = await ShowOnDisplaysAsync(data); }
            catch (OperationCanceledException) when (_token.IsCancellationRequested) { return; }
            catch (Exception ex) { LogError(ex.Message); success = false; }
            _token.ThrowIfCancellationRequested();
            if (success) _displayedData = data;
            Report(requestId, success);
            if (!success && requestId == null && !_args.KeepOnLoadFailure) App.ShutDown(1);
        }
        finally { _updates.Release(); }
    }

    private async Task UpdateLayoutAsync(ScreenSaverDisplayLayout layout) {
        if (_token.IsCancellationRequested) return;
        _layout = layout;
        unchecked { _layoutVersion++; }
        try {
            // 立即关闭已断开或角色变化的窗口，使它们尚未结束的内容等待及时退出
            ReconcileWindows();
            await _updates.WaitAsync(_token);
            try {
                if (_windows.Count == 0) { App.ShutDown(); return; }
                if (_displayedData != null && !await ShowOnDisplaysAsync(_displayedData)) Fail();
            }
            finally { _updates.Release(); }
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception ex) { LogError(ex.Message); Fail(); }
    }

    private async Task<bool> ShowOnDisplaysAsync(StartArgsWeb data) {
        while (true) {
            _token.ThrowIfCancellationRequested();
            long version = _layoutVersion;
            ReconcileWindows();
            var players = _windows.Values.Select(surface => surface.Window).OfType<MainWindow>().ToArray();
            if (players.Length == 0) throw new InvalidOperationException("No connected screen saver display is available.");
            var batch = new ScreenSaverContentBatch(players, data);
            bool ready = await batch.PrepareAsync(_token);
            // 插拔期间以最新目标重新汇总，已就绪且保留的窗口不会重复载入或重置进度
            if (version != _layoutVersion) continue;
            if (!ready) return false;
            string title = await _overlayTitle.GetAsync(data, _layout.Overlay.ShowTitle, _token);
            if (version != _layoutVersion) continue;
            try { await batch.ResumeAsync(_token); }
            catch (Exception) when (version != _layoutVersion && !_token.IsCancellationRequested) { continue; }
            if (version == _layoutVersion) {
                _displayedTitle = title;
                RefreshOverlay();
                return true;
            }
        }
    }

    private void ReconcileWindows() {
        var targets = _layout.GetTargets().ToDictionary(target => target.Display.DeviceId, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, surface) in _windows.ToArray()) {
            if (!targets.TryGetValue(id, out var target) || target.PlayContent != (surface.Window is MainWindow)) RemoveWindow(id, surface);
        }
        foreach (var (id, target) in targets) {
            if (_windows.TryGetValue(id, out var existing)) { existing.Placement.Update(target.Display); continue; }
            Window window;
            if (target.PlayContent) {
                var player = new MainWindow(_environment, _args.DynamicEffect, _systemAudio);
                player.PlayerFailed += Player_Failed;
                window = player;
            }
            else window = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                Background = Brushes.Black, Topmost = true, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            var placement = new ScreenSaverWindowPlacement(window, target.Display);
            _windows.Add(id, new Surface(window, placement));
            window.Closed += Window_Closed;
            window.Show();
            placement.Update(target.Display);
        }
        RefreshOverlay();
    }

    // 所有内容窗口共用一份格式化结果和一个分钟计时器，黑屏占位窗口不显示叠加信息
    private void RefreshOverlay() {
        if (_disposed) return;
        var options = _layout.Overlay ?? new();
        var now = DateTimeOffset.Now;
        var culture = new CultureInfo(SupportedLanguages.GetLanguage(_layout.Language).Codes[0]);
        var text = ScreenSaverOverlayText.Create(options, now, culture, _displayedTitle);
        foreach (var surface in _windows.Values)
            if (surface.Window is MainWindow player) player.UpdateOverlay(text, options);
        if (!options.ShowClock && !options.ShowDate) { _overlayTimer?.Stop(); return; }
        if (_overlayTimer == null) {
            _overlayTimer = new DispatcherTimer(DispatcherPriority.Background);
            _overlayTimer.Tick += OverlayTimer_Tick;
        }
        _overlayTimer.Interval = ScreenSaverOverlayText.UntilNextMinute(now);
        _overlayTimer.Start();
    }

    private void OverlayTimer_Tick(object? sender, EventArgs args) => RefreshOverlay();

    private void RemoveWindow(string id, Surface surface) {
        _windows.Remove(id);
        surface.Window.Closed -= Window_Closed;
        if (surface.Window is MainWindow player) player.PlayerFailed -= Player_Failed;
        surface.Placement.Dispose();
        if (surface.Window.IsVisible) surface.Window.Close();
    }

    private void Window_Closed(object? sender, EventArgs args) { Dispose(); App.ShutDown(); }
    private void Player_Failed(object? sender, EventArgs args) => Fail();
    private void Fail() {
        if (_token.IsCancellationRequested) return;
        _lifetime.Cancel();
        Report(null, false);
        App.ShutDown(1);
    }
    private static void Report(string? id, bool success) => App.WriteToParent(new VirtualPaperMessageWallpaperLoaded { RequestId = id, Success = success });
    private static void LogError(string message) => App.WriteToParent(new VirtualPaperMessageConsole { MsgType = ConsoleMessageType.Error, Message = message });

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        _systemAudio.Dispose();
        _lifetime.Cancel();
        if (_overlayTimer != null) {
            _overlayTimer.Stop();
            _overlayTimer.Tick -= OverlayTimer_Tick;
            _overlayTimer = null;
        }
        foreach (var (id, surface) in _windows.ToArray()) RemoveWindow(id, surface);
        Mouse.OverrideCursor = null;
        _lifetime.Dispose();
    }

    private sealed record Surface(Window Window, ScreenSaverWindowPlacement Placement);
    private readonly Dictionary<string, Surface> _windows = new(StringComparer.OrdinalIgnoreCase);
    private readonly IpcSystemAudioSource _systemAudio = new(App.WriteToParent);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _token;
    private readonly SemaphoreSlim _updates = new(1, 1);
    private Task<CoreWebView2Environment> _environment = null!;
    private StartArgs _args = null!;
    private ScreenSaverDisplayLayout _layout = new();
    private StartArgsWeb? _displayedData;
    private readonly ScreenSaverOverlayTitle _overlayTitle = new();
    private string _displayedTitle = string.Empty;
    private long _layoutVersion;
    private bool _disposed;
    private DispatcherTimer? _overlayTimer;
}
