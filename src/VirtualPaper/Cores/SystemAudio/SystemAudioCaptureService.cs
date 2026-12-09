using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services.Interfaces;

namespace VirtualPaper.Cores.SystemAudio;

/// <summary>管理系统音频的采集开关、后台会话与状态快照，设备读取和音量分析由后端负责</summary>
/// <remarks>启停请求串行执行；会话和快照在短锁内更新，设备释放与状态通知在锁外进行</remarks>
public sealed class SystemAudioCaptureService(IUserSettingsService settings, ISystemAudioBackend backend) : ISystemAudioCaptureService {
    /// <summary>通知订阅者重新读取 Current，回调可能来自后台线程</summary>
    public event EventHandler? StateChanged;
    /// <summary>读取最新的不可变快照，不等待后台采集任务</summary>
    public SystemAudioSnapshot Current => Volatile.Read(ref _current);

    public void Initialize() {
        lock (_stateLock) {
            if (_disposed || _initialized) return;
            _initialized = true;
            if (settings.Settings.SystemAudioCaptureEnabled && _session == null) StartCaptureUnsafe();
        }
        NotifyChanged();
    }

    /// <summary>保存用户的采集选择并启停会话，返回操作完成时的最新状态</summary>
    /// <param name="enabled">是否启用采集，传入 true 前应已取得用户明确同意</param>
    /// <param name="token">取消本次请求的等待，不作为后台采集会话的生命周期令牌</param>
    public async Task<SystemAudioSnapshot> SetEnabledAsync(bool enabled, CancellationToken token = default) {
        // 串行处理设置写盘与启停，避免并发请求交错覆盖用户选择
        await _changes.WaitAsync(token).ConfigureAwait(false);
        try {
            ObjectDisposedException.ThrowIf(_disposed, this);
            token.ThrowIfCancellationRequested();
            if (!enabled) {
                // 先撤销当前会话并清零，即使写盘失败也不能继续采集
                Task stopped = StopCapture();
                settings.Settings.SystemAudioCaptureEnabled = false;
                try { settings.Save<ISettings>(); }
                finally { await stopped.WaitAsync(ReleaseTimeout, token).ConfigureAwait(false); }
            }
            else {
                if (Current.Enabled) return Current;
                // 旧会话可能仍在释放设备，结束后才能再次使用同一个后端
                await _captureTask.WaitAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                bool previous = settings.Settings.SystemAudioCaptureEnabled;
                settings.Settings.SystemAudioCaptureEnabled = true;
                // 同意设置保存成功后才启动；失败时还原内存设置，不开始采集
                try { settings.Save<ISettings>(); }
                catch { settings.Settings.SystemAudioCaptureEnabled = previous; throw; }
                lock (_stateLock) {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    StartCaptureUnsafe();
                }
                NotifyChanged();
            }
            return Current;
        }
        finally { _changes.Release(); }
    }

    /// <summary>创建独立的采集会话，调用方须持有状态锁，并确保旧后端任务已结束</summary>
    private void StartCaptureUnsafe() {
        _session?.Dispose();
        _session = new CancellationTokenSource();
        var session = _session;
        // 排队前取得令牌，后台执行时不再读取可能已被释放的取消源
        var token = session.Token;
        _current = new(true, SystemAudioCaptureStatus.Starting, Revision: ++_revision);
        _captureTask = Task.Run(async () => {
            void Changed(object? sender, SystemAudioSnapshot value) {
                lock (_stateLock) {
                    // 关闭或替换会话后，丢弃旧后端迟到的通知，避免音量和启用状态被恢复
                    if (_disposed || !ReferenceEquals(_session, session) || token.IsCancellationRequested) return;
                    // 修订号由服务统一递增，客户端据此过滤乱序到达的快照
                    _current = value with { Enabled = true, Revision = ++_revision };
                }
                NotifyChanged();
            }
            backend.StateChanged += Changed;
            try {
                token.ThrowIfCancellationRequested();
                await backend.RunAsync(token).ConfigureAwait(false);
                // 后端意外结束时保留用户的启用选择，仅将运行状态标记为不可用
                if (!token.IsCancellationRequested) Changed(this, new(true, SystemAudioCaptureStatus.Unavailable));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) {
                ArcLog.GetLogger<SystemAudioCaptureService>().Error(ex);
                Changed(this, new(true, SystemAudioCaptureStatus.Unavailable));
            }
            // 每次会话结束都解除订阅，避免后端保留旧会话的闭包
            finally { backend.StateChanged -= Changed; }
        });
    }

    /// <summary>立即撤销当前会话并清零状态，返回等待后端结束及取消源释放的任务</summary>
    private Task StopCapture() {
        CancellationTokenSource? session;
        Task stopped;
        lock (_stateLock) {
            session = _session;
            // 先解除会话身份，后端即使尚未响应取消，也不能再提交状态
            _session = null;
            _current = new(false, SystemAudioCaptureStatus.Disabled, Revision: ++_revision);
            stopped = _captureTask;
        }
        // 取消可能同步执行回调，通知也会调用外部订阅者，均在状态锁外进行
        session?.Cancel();
        NotifyChanged();
        return ReleaseSessionAsync(stopped, session);
    }

    /// <summary>后台任务结束后才释放它使用的取消源，即使调用方已停止等待也继续清理</summary>
    private static async Task ReleaseSessionAsync(Task task, CancellationTokenSource? session) {
        try { await task.ConfigureAwait(false); }
        finally { session?.Dispose(); }
    }

    /// <summary>逐个通知订阅者，隔离单个订阅者的异常，避免影响采集与其他通知</summary>
    private void NotifyChanged() {
        if (StateChanged is not { } handlers) return;
        foreach (EventHandler handler in handlers.GetInvocationList()) {
            try { handler(this, EventArgs.Empty); }
            catch (Exception ex) { ArcLog.GetLogger<SystemAudioCaptureService>().Error(ex); }
        }
    }

    /// <summary>退出时结束运行会话，保留已保存的用户选择，供下次启动恢复</summary>
    public void Dispose() {
        lock (_stateLock) {
            if (_disposed) return;
            _disposed = true;
        }
        // 驱动失去响应时也不无限阻塞应用退出；旧任务继续负责它尚未释放的资源
        if (!StopCapture().Wait(ReleaseTimeout))
            ArcLog.GetLogger<SystemAudioCaptureService>().Warn("The audio driver did not finish releasing before shutdown.");
        // 异步请求可能仍在归还此信号量，不提前销毁
    }

    // 状态锁只保护会话身份和快照更新；启停信号量覆盖包含异步等待的完整设置操作
    private readonly Lock _stateLock = new();
    private readonly SemaphoreSlim _changes = new(1);
    private SystemAudioSnapshot _current = new(false, SystemAudioCaptureStatus.Disabled, Revision: 1);
    private CancellationTokenSource? _session;
    private Task _captureTask = Task.CompletedTask;
    private ulong _revision = 1;
    private bool _initialized, _disposed;
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(3);
}
