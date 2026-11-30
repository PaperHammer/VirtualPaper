using System.IO;
using System.Text.Json;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Cores.WpControl.PlayModes {
    /// <summary>轮播模式按组内顺序提供启用的壁纸，不持有播放器或显示器</summary>
    public sealed partial class LoopMode : IWallpaperLoopMode, IWallpaperPlayModeRunner {
        public PlaybackMode Mode => PlaybackMode.Loop;
        public CancellationToken StoppingToken { get; }

        public LoopMode(WallpaperLoopGroup group, Func<string, CancellationToken, Task<IWpPlayerData?>> resolveWallpaper, TimeProvider? timeProvider = null) {
            ArgumentNullException.ThrowIfNull(group);
            ArgumentNullException.ThrowIfNull(resolveWallpaper);
            GroupId = group.Id;
            _timeProvider = timeProvider ?? TimeProvider.System;
            _nextSwitchAt = _timeProvider.GetUtcNow().AddSeconds(_intervalSeconds);
            var disabled = group.DisabledWallpaperUids.ToHashSet(StringComparer.OrdinalIgnoreCase);
            _wallpaperUids = group.WallpaperUids.Where(uid => !disabled.Contains(uid)).ToArray();
            _resolveWallpaper = resolveWallpaper;
            StoppingToken = _stop.Token;
        }

        public async Task<WallpaperPlayRequest> GetWallpaperAsync(CancellationToken token = default) {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, StoppingToken);
            await _selectionLock.WaitAsync(cancellation.Token);
            try {
                // 每次最多检查一轮，空组或全部不可用时立即失败，避免循环重试
                for (int i = 0; i < _wallpaperUids.Length; i++) {
                    cancellation.Token.ThrowIfCancellationRequested();
                    int index = (_currentIndex + 1 + i) % _wallpaperUids.Length;
                    IWpPlayerData? data;
                    try {
                        data = await _resolveWallpaper(_wallpaperUids[index], cancellation.Token).WaitAsync(cancellation.Token);
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) {
                        cancellation.Token.ThrowIfCancellationRequested();
                        ArcLog.GetLogger<LoopMode>().Warn($"Skipping unavailable wallpaper: {_wallpaperUids[index]} | {ex.Message}");
                        continue;
                    }
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (data == null || data.RType == RuntimeType.RUnknown || !File.Exists(data.FilePath)) continue;

                    _currentIndex = index;
                    return new(data);
                }
                cancellation.Token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("The wallpaper group has no available wallpapers.");
            }
            finally { _selectionLock.Release(); }
        }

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

        private readonly string[] _wallpaperUids;
        private readonly Func<string, CancellationToken, Task<IWpPlayerData?>> _resolveWallpaper;
        // 取片任务即 GetWallpaperAsync：选择下一项壁纸 UID，异步解析并返回播放数据
        // 模式关闭时任务可能尚未结束，仍需调用 Release，因此不在此时 Dispose 信号量
        // 当前未创建系统等待句柄；任务退出且模式不再被引用后，信号量随模式由 GC 回收
        private readonly SemaphoreSlim _selectionLock = new(1, 1);
        private readonly CancellationTokenSource _stop = new();
        private readonly object _lifecycleLock = new();
        private int _currentIndex = -1;
        private bool _disposed;
    }
}
