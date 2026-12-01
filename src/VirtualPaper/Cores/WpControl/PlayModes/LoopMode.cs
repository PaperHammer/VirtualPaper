using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Cores.WpControl.PlayModes {
    /// <summary>轮播模式提供组内启用的壁纸，不持有播放器或显示器</summary>
    public sealed partial class LoopMode : IWallpaperLoopMode, IWallpaperPlayModeRunner {
        public PlaybackMode Mode => PlaybackMode.Loop;
        public CancellationToken StoppingToken { get; }

        public LoopMode(WallpaperLoopGroup group, Func<string, CancellationToken, Task<IWpPlayerData?>> resolveWallpaper,
            TimeProvider? timeProvider = null, Func<CancellationToken, Task<WallpaperLoopGroup?>>? readGroup = null) {
            ArgumentNullException.ThrowIfNull(group);
            ArgumentNullException.ThrowIfNull(resolveWallpaper);
            GroupId = group.Id;
            _timeProvider = timeProvider ?? TimeProvider.System;
            _nextSwitchAt = _timeProvider.GetUtcNow().AddSeconds(_intervalSeconds);
            _wallpaperUids = GetEnabledWallpapers(group);
            _loadedGroup = group;
            _resolveWallpaper = resolveWallpaper;
            _readGroup = readGroup;
            StoppingToken = _stop.Token;
        }

        public async Task<WallpaperPlayRequest> GetWallpaperAsync(CancellationToken token = default) =>
            await SelectWallpaperAsync(previous: false, token)
                ?? throw new InvalidOperationException("The wallpaper group has no available wallpapers.");

        public void Stop() {
            lock (_lifecycleLock) {
                if (!_disposed) { DetachContext(); _stop.Cancel(); }
            }
        }

        public void Dispose() {
            lock (_lifecycleLock) {
                if (_disposed) return;
                _disposed = true;
                DetachContext();
                _stop.Cancel();
                _stop.Dispose();
            }
        }

        private string[] _wallpaperUids;
        private readonly Func<string, CancellationToken, Task<IWpPlayerData?>> _resolveWallpaper;
        private readonly Func<CancellationToken, Task<WallpaperLoopGroup?>>? _readGroup;
        // 取片任务即 GetWallpaperAsync：选择下一项壁纸 UID，异步解析并返回播放数据
        // 模式关闭时任务可能尚未结束，仍需调用 Release，因此不在此时 Dispose 信号量
        // 当前未创建系统等待句柄；任务退出且模式不再被引用后，信号量随模式由 GC 回收
        private readonly SemaphoreSlim _selectionLock = new(1, 1);
        private readonly CancellationTokenSource _stop = new();
        private readonly object _lifecycleLock = new();
        private int _currentCandidateIndex = -1;
        private bool _disposed;
    }
}
