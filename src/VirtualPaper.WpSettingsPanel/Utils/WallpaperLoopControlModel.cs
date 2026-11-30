using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.WpSettingsPanel.Utils;

/// <summary>浮窗的命令与状态，不创建控件，也不拥有 Core 的轮播生命周期</summary>
internal sealed class WallpaperLoopControlModel(IWallpaperControlClient client, WallpaperLoopStore store) {
    internal IReadOnlyList<WallpaperLoopGroup> Groups { get; private set; } = [];
    internal WallpaperLoopState State { get; private set; } = new();
    internal IMonitor? Target { get; private set; }
    internal string SelectedGroupId { get; set; } = string.Empty;
    internal int IntervalSeconds { get; set; } = WallpaperLoopState.DefaultIntervalSeconds;
    internal bool IsRandom { get; set; }
    internal bool IsBusy => _busy != 0;

    internal async Task LoadAsync(IMonitor? target, CancellationToken token) {
        Target = target;
        Groups = await store.LoadAsync(token);
        SelectedGroupId = Groups.FirstOrDefault()?.Id ?? string.Empty;
        State = new();
        await RefreshAsync(token);
    }

    internal Task SetTargetAsync(IMonitor? target, CancellationToken token) {
        Target = target;
        State = new();
        return RefreshAsync(token);
    }

    internal async Task RefreshAsync(CancellationToken token) {
        long version = Interlocked.Increment(ref _refreshVersion);
        var target = Target;
        if (target == null) return;
        var state = await client.GetWallpaperLoopStateAsync(target, token);
        token.ThrowIfCancellationRequested();
        if (version != _refreshVersion) return;
        if (state.IsActive && (!State.IsActive || State.GroupId != state.GroupId)) {
            if (Groups.Any(group => group.Id == state.GroupId)) SelectedGroupId = state.GroupId;
            IntervalSeconds = state.IntervalSeconds;
            IsRandom = state.IsRandom;
        }
        else if (state.IsActive && SelectedGroupId == state.GroupId) {
            IntervalSeconds = state.IntervalSeconds;
            IsRandom = state.IsRandom;
        }
        State = state;
    }

    internal Task<bool> PlayAsync(CancellationToken token) => ExecuteAsync(async target => {
        if (State.IsActive && SelectedGroupId == State.GroupId)
            return (await client.SetWallpaperLoopPausedAsync(target, !State.IsPaused, token)).IsFinished;
        if (!Groups.Any(group => group.Id == SelectedGroupId)) return false;
        WallpaperLoopState.ValidateInterval(IntervalSeconds);
        return (await client.StartWallpaperLoopAsync(target, SelectedGroupId, IntervalSeconds, IsRandom, token)).IsFinished;
    }, token);

    internal Task<bool> NextAsync(CancellationToken token) => ExecuteAsync(async target =>
        State.IsActive && (await client.NextWallpaperLoopAsync(target, token)).IsFinished, token);

    internal Task<bool> PreviousAsync(CancellationToken token) => ExecuteAsync(async target =>
        State.IsActive && State.CanGoPrevious && (await client.PreviousWallpaperLoopAsync(target, token)).IsFinished, token);

    internal Task<bool> SetRandomAsync(bool enabled, CancellationToken token) {
        if (IsBusy) return Task.FromResult(false);
        if (!State.IsActive || SelectedGroupId != State.GroupId) { IsRandom = enabled; return Task.FromResult(true); }
        return ExecuteAsync(async target => (await client.SetWallpaperLoopRandomAsync(target, enabled, token)).IsFinished, token);
    }

    internal Task<bool> StopAsync(CancellationToken token) => ExecuteAsync(async target =>
        State.IsActive && (await client.StopWallpaperLoopAsync(target, token)).IsFinished, token);

    private async Task<bool> ExecuteAsync(Func<IMonitor, Task<bool>> operation, CancellationToken token) {
        var target = Target;
        if (target == null || Interlocked.Exchange(ref _busy, 1) != 0) return false;
        try {
            bool success = await operation(target);
            if (Target?.DeviceId == target.DeviceId) await RefreshAsync(token);
            return success;
        }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    private int _busy;
    private long _refreshVersion;
}
