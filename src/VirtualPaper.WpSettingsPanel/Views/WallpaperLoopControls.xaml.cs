using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.WpSettingsPanel.Utils;

namespace VirtualPaper.WpSettingsPanel.Views;

public sealed partial class WallpaperLoopControls : UserControl {
    public WallpaperLoopControls() => InitializeComponent();
    public event EventHandler? ManageRequested;

    public void Open(IMonitor? monitor) {
        if (_lifetime != null) return;
        _lifetime = new();
        _client = AppServiceLocator.Services.GetRequiredService<IWallpaperControlClient>();
        _model = new(_client, new WallpaperLoopStore());
        _client.PlayModeChanged += PlayMode_Changed;
        LanguageUtil.LanguageUpdated += Language_Updated;
        _loading = true; _failed = false; _actionFailed = false;
        Render();
        _ = LoadAsync(_model, monitor, _lifetime);
    }

    public void Close() {
        var lifetime = _lifetime;
        if (lifetime == null) return;
        _lifetime = null;
        if (_client != null) _client.PlayModeChanged -= PlayMode_Changed;
        LanguageUtil.LanguageUpdated -= Language_Updated;
        lifetime.Cancel(); lifetime.Dispose();
        _model = null; _client = null;
        GroupPicker.ItemsSource = null;
        _loading = false; _busy = false;
        LoadProgress.IsActive = false;
        LoadProgress.Visibility = Visibility.Collapsed;
        Interlocked.Exchange(ref _refreshQueued, 0);
    }

    public void SetTarget(IMonitor? monitor) {
        if (_model == null || _lifetime == null) return;
        _actionFailed = false;
        _ = RefreshTargetAsync(_model, monitor, _lifetime);
    }

    private async Task LoadAsync(WallpaperLoopControlModel model, IMonitor? monitor, CancellationTokenSource lifetime) {
        var token = lifetime.Token;
        try { await model.LoadAsync(monitor, token); }
        catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or RpcException { StatusCode: StatusCode.Cancelled }) { }
        catch (Exception ex) {
            ArcLog.GetLogger<WallpaperLoopControls>().Error(ex);
            if (ReferenceEquals(_lifetime, lifetime)) _failed = true;
        }
        finally {
            if (ReferenceEquals(_lifetime, lifetime)) { _loading = false; Render(); }
        }
    }

    private async Task RefreshTargetAsync(WallpaperLoopControlModel model, IMonitor? monitor, CancellationTokenSource lifetime) {
        var token = lifetime.Token;
        try { await model.SetTargetAsync(monitor, token); }
        catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or RpcException { StatusCode: StatusCode.Cancelled }) { }
        catch (Exception ex) {
            ArcLog.GetLogger<WallpaperLoopControls>().Error(ex);
            if (ReferenceEquals(_lifetime, lifetime)) _actionFailed = true;
        }
        finally { if (ReferenceEquals(_lifetime, lifetime)) Render(); }
    }

    private void PlayMode_Changed(object? sender, EventArgs args) {
        if (Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
        if (!DispatcherQueue.TryEnqueue(async () => {
            Interlocked.Exchange(ref _refreshQueued, 0);
            var model = _model; var lifetime = _lifetime;
            if (model == null || lifetime == null || _busy || _loading) return;
            var token = lifetime.Token;
            try { await model.RefreshAsync(token); }
            catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or RpcException { StatusCode: StatusCode.Cancelled }) { }
            catch (Exception ex) { ArcLog.GetLogger<WallpaperLoopControls>().Error(ex); }
            finally { if (ReferenceEquals(_lifetime, lifetime)) Render(); }
        })) Interlocked.Exchange(ref _refreshQueued, 0);
    }

    private async Task ExecuteAsync(Func<WallpaperLoopControlModel, CancellationToken, Task<bool>> operation) {
        var model = _model; var lifetime = _lifetime;
        if (model == null || lifetime == null || _busy) return;
        _busy = true; _actionFailed = false; Render();
        // 隐藏浮窗只结束界面刷新，已发出的桌面操作继续完成，并由独立超时收尾
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try {
            bool success = await operation(model, timeout.Token);
            if (ReferenceEquals(_lifetime, lifetime)) _actionFailed = !success;
        }
        catch (Exception ex) {
            ArcLog.GetLogger<WallpaperLoopControls>().Error(ex);
            if (ReferenceEquals(_lifetime, lifetime)) _actionFailed = true;
        }
        finally {
            if (ReferenceEquals(_lifetime, lifetime)) { _busy = false; Render(); }
        }
    }

    private void Render() {
        var model = _model;
        var state = model?.State ?? new WallpaperLoopState();
        bool ready = model?.Target != null && !_loading && !_failed && !_busy;
        _rendering = true;
        try {
            if (!ReferenceEquals(GroupPicker.ItemsSource, model?.Groups)) GroupPicker.ItemsSource = model?.Groups;
            GroupPicker.SelectedItem = model?.Groups.FirstOrDefault(group => group.Id == model.SelectedGroupId);
            IntervalUnitPicker.SelectedItem = IntervalUnitPicker.Items.OfType<ComboBoxItem>()
                .First(item => (string)item.Tag == (model?.IntervalUnitSeconds ?? 60).ToString(System.Globalization.CultureInfo.InvariantCulture));
            IntervalBox.Maximum = model?.MaximumIntervalValue ?? 1440;
            IntervalBox.LargeChange = model?.IntervalUnitSeconds == 3600 ? 1 : 10;
            IntervalBox.Value = model?.IntervalValue ?? 5;
            if (!_busy) RandomButton.IsChecked = model?.IsRandom ?? false;
        }
        finally { _rendering = false; }
        bool selectedActive = state.IsActive && state.GroupId == model?.SelectedGroupId;
        PlayText.Text = LanguageUtil.GetI18n(selectedActive ? (state.IsPaused ? "WallpaperLoop_Resume" : "WallpaperLoop_Pause") : "WallpaperLoop_Start");
        PlayIcon.Glyph = selectedActive && !state.IsPaused ? "\uE769" : "\uE768";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PlayButton, PlayText.Text);
        GroupPicker.IsEnabled = ready;
        IntervalBox.IsEnabled = ready && !selectedActive;
        IntervalUnitPicker.IsEnabled = ready && !selectedActive;
        PlayButton.IsEnabled = ready && GroupPicker.SelectedItem != null;
        NextButton.IsEnabled = ready && state.IsActive;
        PreviousButton.IsEnabled = ready && state.IsActive && state.CanGoPrevious;
        RandomButton.IsEnabled = ready && GroupPicker.SelectedItem != null;
        StopButton.IsEnabled = ready && state.IsActive;
        string key = _loading ? "WallpaperLoop_ControlLoading" : _failed ? "WallpaperLoop_LoadError"
            : _actionFailed ? "WallpaperLoop_ActionFailed" : state.HasError ? "WallpaperLoop_FailedPaused"
            : state.IsPolicyPaused ? "WallpaperLoop_PolicyPausedState"
            : state.IsActive ? (state.IsPaused ? "WallpaperLoop_PausedState" : "WallpaperLoop_RunningState")
            : model?.Groups.Count == 0 ? "WallpaperLoop_NoGroups" : "WallpaperLoop_ReadyState";
        string text = LanguageUtil.GetI18n(key);
        var group = model?.Groups.FirstOrDefault(item => item.Id == state.GroupId);
        StateText.Text = state.IsActive && group != null && !_actionFailed && !_failed && !_loading
            ? text + " · " + group.Name : text;
        LoadProgress.IsActive = _loading || _busy;
        LoadProgress.Visibility = _loading || _busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Group_Changed(object sender, SelectionChangedEventArgs args) {
        if (_rendering || _model == null) return;
        _model.SelectedGroupId = (GroupPicker.SelectedItem as WallpaperLoopGroup)?.Id ?? string.Empty;
        if (_model.State.IsActive && _model.SelectedGroupId == _model.State.GroupId) {
            _model.IntervalSeconds = _model.State.IntervalSeconds;
            _model.IsRandom = _model.State.IsRandom;
        }
        Render();
    }
    private void Interval_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args) {
        if (!_rendering && _model != null && double.IsFinite(args.NewValue)) {
            _model.SetIntervalValue(args.NewValue);
            if (sender.Value != _model.IntervalValue) sender.Value = _model.IntervalValue;
        }
    }
    private void IntervalUnit_Changed(object sender, SelectionChangedEventArgs args) {
        if (_rendering || _model == null || IntervalUnitPicker.SelectedItem is not ComboBoxItem { Tag: string unit }) return;
        _model.SetIntervalUnit(int.Parse(unit, System.Globalization.CultureInfo.InvariantCulture));
        Render();
    }
    private async void Play_Click(object sender, RoutedEventArgs args) => await ExecuteAsync((model, token) => model.PlayAsync(token));
    private async void Next_Click(object sender, RoutedEventArgs args) => await ExecuteAsync((model, token) => model.NextAsync(token));
    private async void Previous_Click(object sender, RoutedEventArgs args) => await ExecuteAsync((model, token) => model.PreviousAsync(token));
    private async void Random_Changed(object sender, RoutedEventArgs args) {
        if (_rendering || _model == null) return;
        bool enabled = RandomButton.IsChecked == true;
        await ExecuteAsync((model, token) => model.SetRandomAsync(enabled, token));
    }
    private async void Stop_Click(object sender, RoutedEventArgs args) => await ExecuteAsync((model, token) => model.StopAsync(token));
    private void Language_Updated(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() => { if (_lifetime != null) Render(); });
    private void Manage_Click(object sender, RoutedEventArgs args) => ManageRequested?.Invoke(this, EventArgs.Empty);
    private void Control_Unloaded(object sender, RoutedEventArgs args) => Close();

    private IWallpaperControlClient? _client;
    private WallpaperLoopControlModel? _model;
    private CancellationTokenSource? _lifetime;
    private bool _loading, _failed, _actionFailed, _busy, _rendering;
    private int _refreshQueued;
}
