using System.Runtime.InteropServices;
using Microsoft.Win32;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Cores.ScreenSaver;

namespace VirtualPaper.Core.Test.T_ScrSreen;

[TestClass]
public class ScreenSaverEnvironmentTests {
    [TestMethod]
    public void CombinedRestrictions_ResumeOnlyWhenEveryRestrictionClears() {
        using var environment = new ScreenSaverEnvironment();
        var changes = new List<bool>();
        environment.AvailabilityChanged += (_, _) => changes.Add(environment.IsAvailable);

        environment.OnDisplayStateChanged(Native.MonitorDisplayState.Off);
        environment.OnPowerStateChanged(Native.PowerBroadcastEvent.Suspend);
        environment.OnSessionChanged(SessionSwitchReason.SessionLock);
        environment.OnSessionChanged(SessionSwitchReason.RemoteDisconnect);
        environment.OnPowerStateChanged(Native.PowerBroadcastEvent.ResumeAutomatic);
        environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        environment.OnSessionChanged(SessionSwitchReason.SessionUnlock);
        Assert.IsFalse(environment.IsAvailable, "Unlocking must not restore a disconnected session.");
        environment.OnSessionChanged(SessionSwitchReason.RemoteConnect);

        Assert.IsTrue(environment.IsAvailable);
        CollectionAssert.AreEqual(new[] { false, true }, changes);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Suspend_AutomaticResumeWaitsForDisplayOrInteractiveResume(bool interactive) {
        using var environment = new ScreenSaverEnvironment();
        environment.OnPowerStateChanged(Native.PowerBroadcastEvent.Suspend);
        environment.OnPowerStateChanged(Native.PowerBroadcastEvent.ResumeAutomatic);
        Assert.IsFalse(environment.IsAvailable);

        if (interactive) environment.OnPowerStateChanged(Native.PowerBroadcastEvent.ResumeSuspend);
        else environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        Assert.IsTrue(environment.IsAvailable);
    }

    [TestMethod]
    public void Resume_DisplayNotificationBeforeAutomaticResume_IsNotLost() {
        using var environment = new ScreenSaverEnvironment();
        environment.OnPowerStateChanged(Native.PowerBroadcastEvent.Suspend);
        environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        Assert.IsFalse(environment.IsAvailable);
        environment.OnPowerStateChanged(Native.PowerBroadcastEvent.ResumeAutomatic);
        Assert.IsTrue(environment.IsAvailable);
    }

    [TestMethod]
    [DataRow(SessionSwitchReason.ConsoleDisconnect, SessionSwitchReason.ConsoleConnect)]
    [DataRow(SessionSwitchReason.RemoteDisconnect, SessionSwitchReason.RemoteConnect)]
    [DataRow(SessionSwitchReason.SessionLogoff, SessionSwitchReason.SessionLogon)]
    [DataRow(SessionSwitchReason.SessionLock, SessionSwitchReason.SessionUnlock)]
    public void SessionNotifications_DeduplicateTransitions(SessionSwitchReason stop, SessionSwitchReason resume) {
        using var environment = new ScreenSaverEnvironment();
        var changes = new List<bool>();
        environment.AvailabilityChanged += (_, _) => changes.Add(environment.IsAvailable);
        environment.OnSessionChanged(stop);
        environment.OnSessionChanged(stop);
        Assert.IsFalse(environment.IsAvailable);
        environment.OnSessionChanged(resume);
        environment.OnSessionChanged(resume);
        Assert.IsTrue(environment.IsAvailable);
        CollectionAssert.AreEqual(new[] { false, true }, changes);
    }

    [TestMethod]
    public void DimmedDisplayAndUnrelatedNotifications_DoNotInterruptAvailability() {
        using var environment = new ScreenSaverEnvironment();
        int changes = 0;
        environment.AvailabilityChanged += (_, _) => changes++;
        environment.OnDisplayStateChanged(Native.MonitorDisplayState.Dim);
        Assert.IsTrue(environment.IsAvailable);
        Assert.AreEqual(0, changes);
        environment.OnDisplayStateChanged(Native.MonitorDisplayState.Off);
        environment.OnDisplayStateChanged((Native.MonitorDisplayState)(-1));
        environment.OnDisplayStateChanged((Native.MonitorDisplayState)3);
        environment.OnSessionChanged(SessionSwitchReason.SessionRemoteControl);
        environment.OnPowerStateChanged(Native.PowerBroadcastEvent.PowerStatusChange);
        Assert.IsFalse(environment.IsAvailable);
        Assert.AreEqual(1, changes);
        environment.OnDisplayStateChanged(Native.MonitorDisplayState.Dim);
        Assert.IsTrue(environment.IsAvailable);
        Assert.AreEqual(2, changes);
    }

    [TestMethod]
    [DataRow(7)]
    [DataRow(18)]
    public void NativeResumeMessage_AfterDisplayOn_ClearsSuspend(int resumeEvent) {
        using var environment = new ScreenSaverEnvironment();
        // 原始消息夹具保留 Windows 数值，独立验证枚举与系统通知的映射
        environment.OnWndProc((int)Native.WM.POWERBROADCAST, 4, 0);
        environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        Assert.IsFalse(environment.IsAvailable);

        environment.OnWndProc((int)Native.WM.POWERBROADCAST, resumeEvent, 0);
        Assert.IsTrue(environment.IsAvailable);
    }

    [TestMethod]
    [DataRow(false, 4, 0, false)]
    [DataRow(false, 4, 1, true)]
    [DataRow(false, 4, 2, true)]
    [DataRow(false, 4, 9, true)]
    [DataRow(false, 0, 0, true)]
    [DataRow(true, 4, 0, true)]
    public void PowerPayload_UsesOnlyValidSessionDisplayState(bool unrelated, int length, int state, bool expected) {
        using var environment = new ScreenSaverEnvironment();
        var setting = new DisplayPowerSetting {
            PowerSetting = unrelated ? Guid.Empty : ScreenSaverEnvironment.SessionDisplayStatus,
            DataLength = length, State = state,
        };
        nint buffer = Marshal.AllocHGlobal(Marshal.SizeOf<DisplayPowerSetting>());
        try {
            Marshal.StructureToPtr(setting, buffer, false);
            environment.OnWndProc((int)Native.WM.POWERBROADCAST, 0x8013, buffer);
            Assert.AreEqual(expected, environment.IsAvailable);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [TestMethod]
    public void WindowMessages_RoutePowerAndSessionWithoutNativeSystemChanges() {
        using IScreenSaverEnvironment environment = new ScreenSaverEnvironment();
        environment.OnWndProc((int)Native.WM.POWERBROADCAST, 4, 0);
        environment.OnWndProc((int)Native.WM.WTSSESSION_CHANGE, (int)SessionSwitchReason.SessionLock, 0);
        environment.OnWndProc((int)Native.WM.POWERBROADCAST, 7, 0);
        Assert.IsFalse(environment.IsAvailable);
        environment.OnWndProc((int)Native.WM.WTSSESSION_CHANGE, (int)SessionSwitchReason.SessionUnlock, 0);
        Assert.IsTrue(environment.IsAvailable);
        environment.OnWndProc((int)Native.WM.POWERBROADCAST, 0x8013, 0);
        environment.OnWndProc(0, 4, 0);
        Assert.IsTrue(environment.IsAvailable);
    }

    [TestMethod]
    [DataRow(1, 0, 0, 24, false)]
    [DataRow(1, 4, 1, 24, false)]
    [DataRow(1, 0, 1, 24, true)]
    [DataRow(2, 4, 0, 24, true)]
    [DataRow(1, 4, 0, 12, true)]
    public void InitialSessionSnapshot_HonorsLockAndConnection_AndRejectsInvalidHeaders(int level, int connection, int flags, int size, bool expected) {
        using var environment = new ScreenSaverEnvironment();
        nint buffer = Marshal.AllocHGlobal(24);
        try {
            Marshal.WriteInt32(buffer, 0, level);
            Marshal.WriteInt32(buffer, 12, connection);
            Marshal.WriteInt32(buffer, 16, flags);
            environment.ReadSessionState(buffer, size);
            Assert.AreEqual(expected, environment.IsAvailable);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [TestMethod]
    public void ObserverFailure_DoesNotBlockOtherObservers_AndDisposeStopsNotifications() {
        using var environment = new ScreenSaverEnvironment();
        int changes = 0;
        environment.AvailabilityChanged += (_, _) => throw new InvalidOperationException("Observer failed.");
        environment.AvailabilityChanged += (_, _) => changes++;
        environment.OnDisplayStateChanged(Native.MonitorDisplayState.Off);
        Assert.AreEqual(1, changes);
        environment.Dispose();
        environment.OnDisplayStateChanged(Native.MonitorDisplayState.On);
        environment.OnSessionChanged(SessionSwitchReason.SessionUnlock);
        environment.OnPowerStateChanged(Native.PowerBroadcastEvent.ResumeSuspend);
        Assert.IsFalse(environment.IsAvailable);
        Assert.AreEqual(1, changes);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayPowerSetting {
        public Guid PowerSetting;
        public int DataLength;
        public int State;
    }
}
