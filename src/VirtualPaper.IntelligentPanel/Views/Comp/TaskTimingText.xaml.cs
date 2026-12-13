using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VirtualPaper.IntelligentPanel.Models;

namespace VirtualPaper.IntelligentPanel.Views.Comp;

public sealed partial class TaskTimingText : UserControl {
    public TaskTimingText() => InitializeComponent();

    private void OnLoaded(object sender, RoutedEventArgs args) => Rebind();
    private void OnDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args) => Rebind();
    private void OnUnloaded(object sender, RoutedEventArgs args) => Detach();

    private void Rebind() {
        Detach();
        _task = IsLoaded ? DataContext as IntelligentTaskItem : null;
        if (_task == null) return;
        _task.PropertyChanged += TaskChanged;
        _task.RefreshTiming();
        UpdateClock();
    }

    private void TaskChanged(object? sender, PropertyChangedEventArgs args) {
        if (args.PropertyName == nameof(IntelligentTaskItem.IsProcessing)) UpdateClock();
    }

    private void UpdateClock() {
        if (_task?.IsProcessing != true) { StopClock(); return; }
        if (_clock != null) return;
        _clock = DispatcherQueue.CreateTimer();
        _clock.Interval = System.TimeSpan.FromSeconds(1);
        _clock.Tick += Tick;
        _clock.Start();
    }

    private void Tick(DispatcherQueueTimer sender, object args) => _task?.RefreshTiming();

    private void StopClock() {
        if (_clock == null) return;
        _clock.Stop();
        _clock.Tick -= Tick;
        _clock = null;
    }

    private void Detach() {
        StopClock();
        if (_task != null) _task.PropertyChanged -= TaskChanged;
        _task = null;
    }

    private IntelligentTaskItem? _task;
    private DispatcherQueueTimer? _clock;
}
