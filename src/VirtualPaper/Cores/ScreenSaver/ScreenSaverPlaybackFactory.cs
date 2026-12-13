using System.IO;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services;
using VirtualPaper.Services.Interfaces;

namespace VirtualPaper.Cores.ScreenSaver;

public sealed class ScreenSaverPlaybackFactory(IUserSettingsService settings, IWallpaperControl wallpapers,
    WallpaperLibraryResolver library, IWallpaperPlayModeFactory modes, IMonitorManager monitors) {
    public async Task<IWallpaperPlayMode?> CreateAsync(CancellationToken token) {
        var options = (settings.Settings.ScreenSaverSource ?? new()).Normalize();
        if (options.Source == ScreenSaverSource.Group)
            return await modes.CreateAsync(new WallpaperModeRequest.Loop(options.GroupId, options.IntervalSeconds, options.Random), token);

        IWpPlayerData? data;
        if (options.Source == ScreenSaverSource.Wallpaper) {
            ArgumentException.ThrowIfNullOrWhiteSpace(options.WallpaperUid);
            var locations = await library.FindLocationsAsync([options.WallpaperUid], token);
            var basic = locations.TryGetValue(options.WallpaperUid, out var location)
                ? await library.LoadAsync(location, options.WallpaperUid, token) : null;
            if (basic == null || !File.Exists(basic.FilePath)) throw new FileNotFoundException("The selected screen saver wallpaper is unavailable.");
            data = new WpPlayerData { WallpaperUid = basic.WallpaperUid, FolderPath = basic.FolderPath,
                FilePath = basic.FilePath, ThumbnailPath = basic.ThumbnailPath, RType = basic.FType switch {
                    FileType.FImage or FileType.FGif => RuntimeType.RImage,
                    FileType.FVideo => RuntimeType.RVideo, FileType.FWebZip => RuntimeType.RWeb,
                    _ => throw new InvalidDataException("The selected wallpaper type is not supported."),
                } };
        }
        else {
            string? monitorId = GetPlaybackMonitor()?.DeviceId;
            data = wallpapers.Wallpapers?.FirstOrDefault(player => !player.IsExited && player.Monitor != null
                && (string.IsNullOrWhiteSpace(monitorId) ? player.Monitor.IsPrimary : player.Monitor.DeviceId == monitorId))?.Data;
            if (data == null) {
                var (path, type) = wallpapers.GetPrimaryWpFilePathRType();
                if (string.IsNullOrWhiteSpace(path) || type is null or RuntimeType.RUnknown) return null;
                data = new WpPlayerData { FilePath = path, FolderPath = Path.GetDirectoryName(path)!, RType = type.Value };
            }
        }
        token.ThrowIfCancellationRequested();
        return await modes.CreateAsync(new WallpaperModeRequest.Normal(data), token);
    }

    internal async Task<IWpPlayerData> LoadPlaybackDataAsync(IWpPlayerData data, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        // 跟随桌面时直接读取该播放器已选定的配置，不改动桌面播放器的数据
        if (!string.IsNullOrWhiteSpace(data.WpEffectFilePathUsing) || string.IsNullOrWhiteSpace(data.FolderPath)) return data;
        string? content = settings.Settings.WallpaperArrangement == WallpaperArrangement.Per
            ? GetPlaybackMonitor()?.Content : settings.Settings.WallpaperArrangement.ToString();
        if (string.IsNullOrWhiteSpace(content)) return data;
        string path = Path.Combine(data.FolderPath, content, data.RType.ToString(), Constants.Field.WpRuntimeDataFileName);
        if (!File.Exists(path)) return data;
        try {
            var runtime = await WpRuntimeData.LoadAsync(path).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (runtime.RType != data.RType || runtime.MonitorContent != content)
                throw new InvalidDataException("Wallpaper runtime configuration does not match the playback target.");
            // 只读已有运行配置；尚未配置的壁纸由播放器使用共用默认参数，不创建或覆盖桌面文件
            return new WpPlayerData {
                WallpaperUid = data.WallpaperUid, FilePath = data.FilePath, FolderPath = data.FolderPath,
                ThumbnailPath = data.ThumbnailPath, RType = data.RType, Arrangement = data.Arrangement,
                DepthFilePath = data.DepthFilePath, WpEffectFilePathUsing = runtime.WpEffectFilePathUsing,
                WpEffectFilePathTemplate = runtime.WpEffectFilePathTemplate, WpEffectFilePathTemporary = runtime.WpEffectFilePathTemporary,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or VirtualPaper.Common.Errors.FileAccessException) {
            token.ThrowIfCancellationRequested();
            ArcLog.GetLogger<ScreenSaverPlaybackFactory>().Warn($"Screen saver runtime configuration is unavailable; using defaults: {path} | {ex.Message}");
            return data;
        }
    }

    internal ScreenSaverDisplayLayout GetDisplayLayout() => new() {
        Options = settings.Settings.ScreenSaverDisplay ?? new(),
        Overlay = settings.Settings.ScreenSaverOverlay ?? new(),
        Language = settings.Settings.Language,
        Displays = (monitors.Monitors?.ToArray() ?? []).Select(monitor => new ScreenSaverDisplay {
            DeviceId = monitor.DeviceId, X = monitor.Bounds.X, Y = monitor.Bounds.Y,
            Width = monitor.Bounds.Width, Height = monitor.Bounds.Height, IsPrimary = monitor.IsPrimary,
        }).ToArray(),
    };

    private IMonitor? GetPlaybackMonitor() {
        var options = (settings.Settings.ScreenSaverDisplay ?? new()).Normalize();
        return options.Mode == ScreenSaverDisplayMode.Selected
            ? monitors.Monitors?.FirstOrDefault(monitor => monitor.DeviceId.Equals(options.MonitorDeviceId, StringComparison.OrdinalIgnoreCase)) ?? monitors.PrimaryMonitor
            : monitors.PrimaryMonitor;
    }
}
