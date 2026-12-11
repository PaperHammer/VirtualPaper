using System.Reflection;
using System.Windows.Interop;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Cores;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services.Interfaces;
using VirtualPaper.Views.WindowsMsg;

namespace VirtualPaper.Core.Test.T_Input;

[TestClass]
[DoNotParallelize] // 未显示的窗口仍共用 WPF 资源包，不能从多个 STA 并发加载
public class RawInputActivityTests {
    [STATestMethod]
    public void Jitter_StillPublishesEveryRawMove_ButOnlyMeaningfulUserActivity_WhenForwardingIsOff() {
        var settings = CreateSettings();
        var monitors = new Mock<IMonitorManager>();
        var window = new RawInputMsgWindow(settings.Object, Mock.Of<IWallpaperControl>(), monitors.Object);
        try {
            int raw = 0, activity = 0;
            window.MouseMoveRaw += (_, _) => raw++;
            window.UserActivity += (_, _) => activity++;
            Invoke(window, "RawInput_MouseMoveRaw", 0, 0);
            Assert.AreEqual(1, activity);
            raw = activity = 0;
            for (int i = 0; i < 1000; i++) Invoke(window, "RawInput_MouseMoveRaw", i % 3 - 1, i % 5 - 2);
            Assert.AreEqual(1000, raw);
            Assert.AreEqual(0, activity);
            Invoke(window, "RawInput_MouseMoveRaw", 4, 0);
            Assert.AreEqual(1001, raw);
            Assert.AreEqual(1, activity);
            monitors.VerifyNoOtherCalls();
        }
        finally { CloseManagedWindow(window); }
    }

    [STATestMethod]
    [DataRow("keyboard", InputForwardMode.off)]
    [DataRow("keyboard", InputForwardMode.mouse)]
    [DataRow("down", InputForwardMode.off)]
    [DataRow("up", InputForwardMode.off)]
    public void KeyboardAndClicks_PublishActivityWithoutMovement_RegardlessOfWallpaperForwarding(string input, InputForwardMode forward) {
        var settings = CreateSettings(forward);
        var window = new RawInputMsgWindow(settings.Object, Mock.Of<IWallpaperControl>(), Mock.Of<IMonitorManager>());
        try {
            int activity = 0;
            window.UserActivity += (_, _) => activity++;
            Invoke(window, "RawInput_MouseMoveRaw", 0, 0);
            activity = 0;
            if (input == "keyboard") Invoke(window, "RawInput_KeyboardClickRaw", 0, nint.Zero, 32, true);
            else Invoke(window, input == "down" ? "RawInput_MouseDownRaw" : "RawInput_MouseUpRaw", 0, 0, RawInputMouseBtn.Left);
            Assert.AreEqual(1, activity);
        }
        finally { CloseManagedWindow(window); }
    }

    [STATestMethod]
    public void MouseMove_PlayerWithoutMonitor_DoesNotInterruptEnterLeaveOrLaterForwarding() {
        var settings = CreateSettings(InputForwardMode.mouse);
        var player = new Mock<IWpPlayer>();
        player.SetupGet(item => item.Monitor).Returns((IMonitor?)null);
        player.SetupGet(item => item.Data).Returns(new WpPlayerData { RType = RuntimeType.RImage });
        var wallpapers = new Mock<IWallpaperControl>();
        wallpapers.SetupGet(item => item.Wallpapers).Returns(new List<IWpPlayer> { player.Object }.AsReadOnly());
        var left = new VirtualPaper.Models.Cores.Monitor { DeviceId = "left", Bounds = new System.Drawing.Rectangle(0, 0, 1920, 1080) };
        var right = new VirtualPaper.Models.Cores.Monitor { DeviceId = "right", Bounds = new System.Drawing.Rectangle(1920, 0, 1920, 1080) };
        var monitors = new Mock<IMonitorManager>();
        monitors.SetupSequence(item => item.GetMonitorByPoint(It.IsAny<System.Drawing.Point>()))
            .Returns(left).Returns(left).Returns(right).Returns(right);
        var window = new RawInputMsgWindow(settings.Object, wallpapers.Object, monitors.Object);
        try {
            Invoke(window, "RawInput_MouseMoveRaw", 10, 20);
            Invoke(window, "RawInput_MouseMoveRaw", 1930, 20);

            // 每次移动都必须继续进入转发入口；若判空遗漏后异常被捕获，只会查询一次显示器
            monitors.Verify(item => item.GetMonitorByPoint(It.IsAny<System.Drawing.Point>()), Times.Exactly(4));
            player.VerifyGet(item => item.ProcWindowHandle, Times.Never);
            player.VerifyGet(item => item.RealPlayerWindowHandle, Times.Never);
        }
        finally { CloseManagedWindow(window); }
    }

    [STATestMethod]
    [DataRow(WallpaperArrangement.Per, RuntimeType.RImage, 0)]
    [DataRow(WallpaperArrangement.Duplicate, RuntimeType.RImage, 0)]
    [DataRow(WallpaperArrangement.Expand, RuntimeType.RImage, 1)]
    [DataRow(WallpaperArrangement.Expand, RuntimeType.RVideo, 0)]
    public void Forwarding_PlayerWithoutMonitor_PreservesLayoutAndRuntimeRules(WallpaperArrangement arrangement, RuntimeType type, int expected) {
        var settings = CreateSettings(arrangement: arrangement);
        var player = new Mock<IWpPlayer>();
        player.SetupGet(item => item.Monitor).Returns((IMonitor?)null);
        player.SetupGet(item => item.Data).Returns(new WpPlayerData { RType = type });
        player.SetupGet(item => item.RealPlayerWindowHandle).Returns((nint)1234);
        var wallpapers = new Mock<IWallpaperControl>();
        wallpapers.SetupGet(item => item.Wallpapers).Returns(new List<IWpPlayer> { player.Object }.AsReadOnly());
        var display = new VirtualPaper.Models.Cores.Monitor { DeviceId = "right", Bounds = new System.Drawing.Rectangle(1920, 0, 1920, 1080) };
        var monitors = new Mock<IMonitorManager>();
        monitors.Setup(item => item.GetMonitorByPoint(It.IsAny<System.Drawing.Point>())).Returns(display);
        monitors.SetupGet(item => item.VirtualScreenBounds).Returns(new System.Drawing.Rectangle(0, 0, 3840, 1080));
        var window = new RawInputMsgWindow(settings.Object, wallpapers.Object, monitors.Object);
        var forwarded = new List<(nint Handle, int X, int Y)>();
        Action<nint, int, int> forward = (handle, x, y) => forwarded.Add((handle, x, y));
        try {
            // 用记录回调替代原生输入发送，只验证实际转发选择及坐标
            Invoke(window, "ForwardMouseToWallpapers", 1930, 20, forward);
            Assert.HasCount(expected, forwarded);
            if (expected != 0) Assert.AreEqual(((nint)1234, 1930, 20), forwarded[0]);
        }
        finally { CloseManagedWindow(window); }
    }

    private static Mock<IUserSettingsService> CreateSettings(
        InputForwardMode forward = InputForwardMode.off, WallpaperArrangement arrangement = WallpaperArrangement.Per) {
        var service = new Mock<IUserSettingsService>();
        service.SetupGet(item => item.Settings).Returns(new Settings {
            InputForward = forward, MouseInputMovAlways = true, WallpaperArrangement = arrangement
        });
        return service;
    }

    private static void Invoke(RawInputMsgWindow window, string name, params object[] arguments) {
        Assert.AreEqual(nint.Zero, new WindowInteropHelper(window).Handle);
        var method = typeof(RawInputMsgWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.IsNotNull(method);
        method.Invoke(window, arguments);
        Assert.AreEqual(nint.Zero, new WindowInteropHelper(window).Handle);
    }

    private static void CloseManagedWindow(RawInputMsgWindow window) {
        // 未显示窗口、创建 HWND 或注册输入设备，关闭时不执行原生设备注销
        typeof(RawInputMsgWindow).GetProperty(nameof(RawInputMsgWindow.InputMode))!.SetValue(window, InputForwardMode.off);
        window.Close();
    }
}
