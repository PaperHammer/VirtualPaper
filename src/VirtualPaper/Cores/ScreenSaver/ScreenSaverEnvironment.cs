using Microsoft.Win32;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.PInvoke;

namespace VirtualPaper.Cores.ScreenSaver;

/// <summary>汇总当前会话的可见性与电源状态，不修改用户的屏保设置</summary>
public sealed partial class ScreenSaverEnvironment : IScreenSaverEnvironment {
    public bool IsAvailable { get { lock (_stateLock) return IsAvailableUnsafe; } }
    public event EventHandler? AvailabilityChanged;

    // 熄屏、休眠、锁定和断开分别记录，单个恢复通知不能解除其他限制
    private bool IsAvailableUnsafe => !_disposed && _displayOn && !_suspended && _connected && !_locked;

    internal void OnDisplayStateChanged(Native.MonitorDisplayState state) {
        if (state is not (Native.MonitorDisplayState.Off or Native.MonitorDisplayState.On or Native.MonitorDisplayState.Dim)) return;
        UpdateState(() => _displayOn = state != Native.MonitorDisplayState.Off); // 调暗仍可显示；只有熄屏停止屏保
    }

    internal void OnPowerStateChanged(Native.PowerBroadcastEvent state) {
        switch (state) {
            case Native.PowerBroadcastEvent.Suspend:
                UpdateState(() => { _suspended = true; _displayOn = false; });
                break;
            case Native.PowerBroadcastEvent.ResumeAutomatic: // 后台唤醒不代表屏幕已亮
                UpdateState(() => _suspended = false);
                break;
            case Native.PowerBroadcastEvent.ResumeSuspend: // 用户触发唤醒
                UpdateState(() => { _suspended = false; _displayOn = true; });
                break;
        }
    }

    internal void OnSessionChanged(SessionSwitchReason reason) {
        switch (reason) {
            case SessionSwitchReason.ConsoleDisconnect:
            case SessionSwitchReason.RemoteDisconnect:
            case SessionSwitchReason.SessionLogoff:
                UpdateState(() => _connected = false);
                break;
            case SessionSwitchReason.ConsoleConnect:
            case SessionSwitchReason.RemoteConnect:
            case SessionSwitchReason.SessionLogon:
                UpdateState(() => _connected = true);
                break;
            case SessionSwitchReason.SessionLock:
                UpdateState(() => _locked = true);
                break;
            case SessionSwitchReason.SessionUnlock:
                UpdateState(() => _locked = false);
                break;
        }
    }

    private void UpdateState(Action update) {
        lock (_stateLock) {
            if (_disposed) return;
            bool wasAvailable = IsAvailableUnsafe;
            update();
            if (wasAvailable == IsAvailableUnsafe) return;
        }
        // 不在状态锁内调用屏保，避免与屏保生命周期锁互相等待
        var handlers = AvailabilityChanged;
        if (handlers == null) return;
        foreach (EventHandler handler in handlers.GetInvocationList()) {
            try { handler(this, EventArgs.Empty); }
            catch (Exception ex) { ArcLog.GetLogger<ScreenSaverEnvironment>().Error(ex); }
        }
    }

    public void Dispose() {
        lock (_stateLock) {
            if (_disposed) return;
            _disposed = true;
        }
        UnregisterNotifications();
        AvailabilityChanged = null;
    }

    private readonly object _stateLock = new();
    private bool _displayOn = true;
    private bool _connected = true;
    private bool _locked;
    private bool _suspended;
    private bool _disposed;
}
