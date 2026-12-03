using VirtualPaper.Common.Runtime.PlayerWeb;

namespace VirtualPaper.ScreenSaver.Runtime;

internal interface IScreenSaverContentView {
    StartArgsWeb? DisplayedData { get; }
    bool IsPlaybackStarted { get; }
    Task<bool> ShowContentAsync(StartArgsWeb data, CancellationToken token);
    Task<double> GetVideoPositionAsync();
    Task ResumeAsync(double position);
}

// 内容准备与开始播放分开，宿主可以在两阶段之间重新检查显示器是否变化
internal sealed class ScreenSaverContentBatch(IEnumerable<IScreenSaverContentView> views, StartArgsWeb data) {
    public async Task<bool> PrepareAsync(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var snapshot = views.ToArray();
        _reference = snapshot.FirstOrDefault(view => ReferenceEquals(view.DisplayedData, data) && view.IsPlaybackStarted);
        _starting = snapshot.Where(view => !ReferenceEquals(view.DisplayedData, data) || !view.IsPlaybackStarted).ToArray();
        var loading = snapshot.Where(view => !ReferenceEquals(view.DisplayedData, data)).ToArray();
        var ready = await WaitAsync(Task.WhenAll(loading.Select(view => view.ShowContentAsync(data, token))), token);
        token.ThrowIfCancellationRequested();
        return _ready = snapshot.Length > 0 && ready.All(success => success);
    }

    public async Task ResumeAsync(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (!_ready) throw new InvalidOperationException("Screen saver displays are not ready.");
        if (_starting.Length == 0) return;
        // 重连窗口复用已有视频的位置，不重载其他屏，也不重置轮播计时
        double position = _reference == null ? 0 : await WaitAsync(_reference.GetVideoPositionAsync(), token);
        token.ThrowIfCancellationRequested();
        await WaitAsync(Task.WhenAll(_starting.Select(view => view.ResumeAsync(position))), token);
    }

    private static async Task<T> WaitAsync<T>(Task<T> operation, CancellationToken token) {
        await WaitAsync((Task)operation, token);
        return await operation;
    }

    private static async Task WaitAsync(Task operation, CancellationToken token) {
        try { await operation.WaitAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) {
            // WebView2 等组件不一定响应取消，宿主先退出等待，并观察稍后结束的任务
            _ = operation.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    private IScreenSaverContentView? _reference;
    private IScreenSaverContentView[] _starting = [];
    private bool _ready;
}
