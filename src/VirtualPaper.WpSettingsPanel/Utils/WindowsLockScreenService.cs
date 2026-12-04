using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VirtualPaper.Common.Logging;
using VirtualPaper.WpSettingsPanel.Utils.Interfaces;
using Windows.Storage;
using Windows.System;
using Windows.System.UserProfile;

namespace VirtualPaper.WpSettingsPanel.Utils;

public sealed class WindowsLockScreenService(LockScreenRecentStore recents) : ILockScreenService {
    public Task<Stream> OpenCurrentImageAsync(CancellationToken token = default) =>
        Task.Run(() => LockScreenImageReader.OpenCurrentAsync(token), token);

    public async Task SetImageAsync(string path, CancellationToken token = default) {
        await _changes.WaitAsync(token);
        try {
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask(token);
            token.ThrowIfCancellationRequested();
            // 系统调用发出后等待实际结果，避免把已生效的更改报告为取消
            await LockScreen.SetImageFileAsync(file);
            // 系统设置已生效；历史记录失败只写日志，不能把成功的系统操作报告为失败
            try { await Task.Run(() => recents.RememberAsync(path)); }
            catch (Exception ex) { ArcLog.GetLogger<WindowsLockScreenService>().Warn($"Could not record the lock screen image: {ex.Message}"); }
        }
        finally { _changes.Release(); }
    }

    // 打开系统页面不代表已恢复来源；由 Windows 让用户选择聚焦或幻灯片
    public Task<bool> OpenWindowsSettingsAsync() => Launcher.LaunchUriAsync(new Uri("ms-settings:lockscreen")).AsTask();

    private readonly SemaphoreSlim _changes = new(1, 1);
}

internal static class LockScreenImageFormats {
    internal static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".bmp", ".gif"];
    internal static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
}
