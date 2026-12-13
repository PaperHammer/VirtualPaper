using System;
using System.Threading.Tasks;
using Microsoft.Win32;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using Windows.ApplicationModel;
using Windows.Security.Authorization.AppCapabilityAccess;
using static VirtualPaper.Common.Constants.I18n;

namespace VirtualPaper.AppSettingsPanel.Utils;

public interface IPrivacyStatusReader {
    string ReadLocationStatus();
    Task<string> ReadStartupStatusAsync();
}

/// <summary>只读取授权或注册状态，不请求权限、不定位，也不启用启动项</summary>
public sealed class PrivacyStatusReader : IPrivacyStatusReader {
    public string ReadLocationStatus() {
        // EXE 的 UI 与壁纸播放器不是同一应用身份，不能用 UI 自身的授权冒充播放器授权
        if (!Constants.ApplicationType.IsMSIX) return Settings_Privacy_CheckWindows;
        try { return GetLocationStatusKey(AppCapability.Create("location").CheckAccess()); }
        catch (Exception ex) {
            ArcLog.GetLogger<PrivacyStatusReader>().Warn($"Could not read location permission: {ex}");
            return Settings_Privacy_Unknown;
        }
    }

    public async Task<string> ReadStartupStatusAsync() {
        try {
            if (Constants.ApplicationType.IsMSIX) {
                var task = await StartupTask.GetAsync("AppStartup");
                return GetStartupStatusKey(task.State);
            }
            // 只确认 Core 的 Run 注册项；Windows 是否禁用此项仍由系统设置确认
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run");
            return key?.GetValue("VirtualPaper") is string value && !string.IsNullOrWhiteSpace(value)
                ? Settings_Privacy_Registered : Settings_Privacy_NotRegistered;
        }
        catch (Exception ex) {
            ArcLog.GetLogger<PrivacyStatusReader>().Warn($"Could not read startup status: {ex}");
            return Settings_Privacy_Unknown;
        }
    }

    internal static string GetLocationStatusKey(AppCapabilityAccessStatus status) => status switch {
        AppCapabilityAccessStatus.Allowed => Settings_Privacy_Allowed,
        AppCapabilityAccessStatus.DeniedByUser => Settings_Privacy_DeniedByUser,
        AppCapabilityAccessStatus.DeniedBySystem => Settings_Privacy_DeniedBySystem,
        AppCapabilityAccessStatus.UserPromptRequired => Settings_Privacy_NotRequested,
        AppCapabilityAccessStatus.NotDeclaredByApp => Settings_Privacy_NotDeclared,
        _ => Settings_Privacy_Unknown
    };

    internal static string GetStartupStatusKey(StartupTaskState state) => state switch {
        StartupTaskState.Enabled => Text_On,
        StartupTaskState.Disabled => Text_Off,
        StartupTaskState.DisabledByUser => Settings_Privacy_DeniedByUser,
        StartupTaskState.DisabledByPolicy => Settings_Privacy_DeniedBySystem,
        StartupTaskState.EnabledByPolicy => Settings_Privacy_EnabledByPolicy,
        _ => Settings_Privacy_Unknown
    };
}
