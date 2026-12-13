using VirtualPaper.Common;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Cores.WpControl.PlayModes {
    /// <summary>布局决定模式归属范围，复制和扩展布局各自使用一个共享目标</summary>
    public readonly record struct WallpaperModeTargetScope {
        public WallpaperArrangement Arrangement { get; }
        public string? MonitorDeviceId { get; }
        public bool IsShared => Arrangement != WallpaperArrangement.Per;

        private WallpaperModeTargetScope(WallpaperArrangement arrangement, string? monitorDeviceId) {
            Arrangement = arrangement;
            MonitorDeviceId = monitorDeviceId;
        }

        public static WallpaperModeTargetScope Create(WallpaperArrangement arrangement, IMonitor monitor) {
            ArgumentNullException.ThrowIfNull(monitor);
            if (string.IsNullOrWhiteSpace(monitor.DeviceId)) throw new ArgumentException("The display identifier is empty.", nameof(monitor));
            if (arrangement is not (WallpaperArrangement.Per or WallpaperArrangement.Duplicate or WallpaperArrangement.Expand))
                throw new ArgumentOutOfRangeException(nameof(arrangement));
            return new(arrangement, arrangement == WallpaperArrangement.Per ? monitor.DeviceId : null);
        }

        internal bool Overlaps(WallpaperModeTargetScope other) => IsShared || other.IsShared || MonitorDeviceId == other.MonitorDeviceId;

        internal bool Contains(IWpPlayer player) => player.Data.Arrangement == Arrangement
            && (IsShared || player.Monitor?.DeviceId == MonitorDeviceId);
    }
}
