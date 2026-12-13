using System.Runtime.InteropServices;
using Microsoft.Win32;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.PInvoke;

namespace VirtualPaper.Cores.ScreenSaver;

public sealed partial class ScreenSaverEnvironment {
    // 交互应用使用当前会话的显示状态，不使用仅表示控制台的显示通知
    internal static readonly Guid SessionDisplayStatus = new("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");

    public void RegisterNotifications(nint window) {
        if (_disposed || _window != 0) return;
        _window = window;
        _powerNotification = RegisterPowerSettingNotification(window, SessionDisplayStatus, 0); // 订阅当前会话的亮屏、调暗和熄屏通知，消息发给 window 对应的窗口
        if (_powerNotification == 0) LogRegistrationFailure("display power");
        _sessionRegistered = WTSRegisterSessionNotification(window, 0); // NOTIFY_FOR_THIS_SESSION, 订阅当前会话的锁定、解锁、连接和断开通知
        if (!_sessionRegistered) LogRegistrationFailure("session");
        ReadCurrentSession(); // 主动读取当前会话状态，处理“应用启动时就已经锁定或断开”的情况
    }

    /*
    Windows 通知
        → 隐藏窗口收到消息
        → OnWndProc 解析
        → 更新屏保环境状态
        → AvailabilityChanged
        → ScrControl 决定退出屏保或重新计时
    */
    public void OnWndProc(int message, nint wParam, nint lParam) {
        if (_disposed) return;
        if (message == (int)Native.WM.POWERBROADCAST) {
            // 如果是 PowerSettingChange，具体变化记录在 lParam 指向的 PowerSettingHeader 结构中，DataLength 为 sizeof(int)
            var powerEvent = (Native.PowerBroadcastEvent)(int)wParam;
            if (powerEvent == Native.PowerBroadcastEvent.PowerSettingChange && lParam != 0) {
                var setting = Marshal.PtrToStructure<PowerSettingHeader>(lParam);
                if (setting.PowerSetting == SessionDisplayStatus && setting.DataLength == sizeof(int))
                    OnDisplayStateChanged((Native.MonitorDisplayState)Marshal.ReadInt32(lParam, Marshal.SizeOf<PowerSettingHeader>()));
            }
            else OnPowerStateChanged(powerEvent); // 休眠、唤醒等事件
        }
        else if (message == (int)Native.WM.WTSSESSION_CHANGE) {
            OnSessionChanged((SessionSwitchReason)(int)wParam);
        }
    }

    private void ReadCurrentSession() {
        // WTS_CURRENT_SESSION + WTSSessionInfoEx，启动时已锁定或断开的会话不能开始计时
        if (!WTSQuerySessionInformationW(0, -1, 25, out var buffer, out int size)) {
            LogRegistrationFailure("initial session state");
            return;
        }
        try { ReadSessionState(buffer, size); }
        finally { WTSFreeMemory(buffer); }
    }

    internal void ReadSessionState(nint buffer, int size) {
        if (buffer == 0 || size < Marshal.SizeOf<SessionInfoHeader>()) return;
        var state = Marshal.PtrToStructure<SessionInfoHeader>(buffer);
        if (state.Level != 1) return;
        UpdateState(() => { _connected = state.ConnectionState == 0; _locked = state.SessionFlags == 0; });
    }

    private void UnregisterNotifications() {
        if (_powerNotification != 0) {
            UnregisterPowerSettingNotification(_powerNotification);
            _powerNotification = 0;
        }
        if (_sessionRegistered) {
            WTSUnRegisterSessionNotification(_window);
            _sessionRegistered = false;
        }
        _window = 0;
    }

    private static void LogRegistrationFailure(string source) =>
        ArcLog.GetLogger<ScreenSaverEnvironment>().Warn($"ScreenSaver {source} notification/query failed: {Marshal.GetLastWin32Error()}");

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerSettingHeader {
        public Guid PowerSetting;
        public int DataLength;
    }

    // 仅映射 WTSINFOEXW 的开头，Level 后的联合体按 8 字节对齐
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct SessionInfoHeader {
        [FieldOffset(0)] public int Level;
        [FieldOffset(12)] public int ConnectionState;
        [FieldOffset(16)] public int SessionFlags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint RegisterPowerSettingNotification(nint recipient, in Guid setting, int flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterPowerSettingNotification(nint handle);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSRegisterSessionNotification(nint window, int flags);
    [DllImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSUnRegisterSessionNotification(nint window);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformationW(nint server, int session, int infoClass, out nint buffer, out int size);
    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(nint buffer);

    private nint _window;
    private nint _powerNotification;
    private bool _sessionRegistered;
}
