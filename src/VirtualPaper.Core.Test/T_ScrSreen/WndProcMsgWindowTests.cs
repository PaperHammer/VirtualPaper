using System.Reflection;
using System.Windows.Interop;
using Moq;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Cores.ScreenSaver;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Views.WindowsMsg;

namespace VirtualPaper.Core.Test.T_ScrSreen;

[TestClass]
[DoNotParallelize] // 未显示的窗口仍共用 WPF 资源包，不能从多个 STA 并发加载
public class WndProcMsgWindowTests {
    [STATestMethod]
    [DataRow((int)Native.WM.POWERBROADCAST, true)]
    [DataRow((int)Native.WM.WTSSESSION_CHANGE, false)]
    [DataRow((int)Native.WM.DISPLAYCHANGE, false)]
    public void Messages_ReachEnvironmentAndMonitors_BeforeReturningWithoutCreatingNativeWindow(int message, bool powerMessage) {
        var calls = new List<string>();
        var environment = new Mock<IScreenSaverEnvironment>();
        var monitors = new Mock<IMonitorManager>();
        var wallpapers = new Mock<IWallpaperControl>();
        nint eventCode = 4;
        environment.Setup(item => item.OnWndProc(message, eventCode, 0)).Callback(() => calls.Add("environment"));
        monitors.Setup(item => item.OnWndProc(0, (uint)message, eventCode, 0))
            .Callback(() => calls.Add("monitors")).Returns(nint.Zero);
        var window = new WndProcMsgWindow(monitors.Object, wallpapers.Object, environment.Object);
        try {
            // 只构造托管窗口并调用消息入口，不 Show、不创建 HWND、不订阅真实系统通知
            Assert.AreEqual(nint.Zero, new WindowInteropHelper(window).Handle);
            var method = typeof(WndProcMsgWindow).GetMethod("WndProc", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.IsNotNull(method);
            object[] arguments = [nint.Zero, message, eventCode, nint.Zero, false];

            var result = (nint)method.Invoke(window, arguments)!;

            CollectionAssert.AreEqual(new[] { "environment", "monitors" }, calls);
            Assert.AreEqual(powerMessage ? (nint)1 : nint.Zero, result);
            Assert.AreEqual(powerMessage, (bool)arguments[4]);
            Assert.AreEqual(nint.Zero, new WindowInteropHelper(window).Handle);
            environment.Verify(item => item.RegisterNotifications(It.IsAny<nint>()), Times.Never);
        }
        finally { window.Close(); }
        environment.Verify(item => item.Dispose(), Times.Once);
        wallpapers.VerifyNoOtherCalls();
    }
}
