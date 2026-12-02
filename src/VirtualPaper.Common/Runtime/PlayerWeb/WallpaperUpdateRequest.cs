namespace VirtualPaper.Common.Runtime.PlayerWeb;

/// <summary>一条播放器更新命令的回执，迟到或其他请求的结果不会完成本次等待</summary>
public sealed class WallpaperUpdateRequest {
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public bool Complete(string? id, bool success) => id == Id && _completion.TrySetResult(success);
    public void Fail() => _completion.TrySetResult(false);
    public Task<bool> WaitAsync(CancellationToken token) => _completion.Task.WaitAsync(TimeSpan.FromSeconds(35), token);
    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
