using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.UIComponent.Utils;

namespace VirtualPaper.WpSettingsPanel.Views;

public sealed partial class WallpaperLoopControls : UserControl {
    public WallpaperLoopControls() => InitializeComponent();
    public event EventHandler? ManageRequested;

    public void Open() {
        if (_lifetime != null) return;
        _lifetime = new();
        LanguageUtil.LanguageUpdated += Language_Updated;
        _loading = true; _failed = false; Render();
        _ = LoadGroupsAsync(_lifetime);
    }

    public void Close() {
        var lifetime = _lifetime;
        if (lifetime == null) return;
        _lifetime = null;
        LanguageUtil.LanguageUpdated -= Language_Updated;
        lifetime.Cancel(); lifetime.Dispose();
        _groups = [];
        GroupPicker.ItemsSource = null;
        _loading = false;
    }

    private async Task LoadGroupsAsync(CancellationTokenSource lifetime) {
        var token = lifetime.Token;
        try {
            var groups = await _store.LoadAsync(token);
            if (ReferenceEquals(_lifetime, lifetime)) _groups = groups.ToArray();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) {
            ArcLog.GetLogger<WallpaperLoopControls>().Error(ex);
            if (ReferenceEquals(_lifetime, lifetime)) _failed = true;
        }
        finally {
            if (ReferenceEquals(_lifetime, lifetime)) { _loading = false; RefreshGroups(); }
        }
    }

    private void RefreshGroups() {
        string? selected = (GroupPicker.SelectedItem as WallpaperLoopGroup)?.Id;
        GroupPicker.ItemsSource = _groups;
        GroupPicker.SelectedItem = _groups.FirstOrDefault(group => group.Id == selected) ?? _groups.FirstOrDefault();
        Render();
    }

    private void Render() {
        string key = _loading ? "WallpaperLoop_ControlLoading" : _failed ? "WallpaperLoop_LoadError"
            : GroupPicker.Items.Count == 0 ? "WallpaperLoop_NoGroups" : "WallpaperLoop_ControlsUnavailable";
        StateText.Text = LanguageUtil.GetI18n(key);
        PlayText.Text = LanguageUtil.GetI18n("WallpaperLoop_Start");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PlayButton, PlayText.Text);
        GroupPicker.IsEnabled = !_loading && !_failed && GroupPicker.Items.Count > 0;
        LoadProgress.IsActive = _loading;
        LoadProgress.Visibility = _loading ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Language_Updated(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() => {
        if (_lifetime != null) Render();
    });
    private void Manage_Click(object sender, RoutedEventArgs args) => ManageRequested?.Invoke(this, EventArgs.Empty);
    private void Control_Unloaded(object sender, RoutedEventArgs args) => Close();

    private readonly WallpaperLoopStore _store = new();
    private WallpaperLoopGroup[] _groups = [];
    private CancellationTokenSource? _lifetime;
    private bool _loading, _failed;
}
