using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.ScreenSaver.Runtime;

namespace VirtualPaper.ScreenSaver.Test;

[TestClass]
[DoNotParallelize]
public class ScreenSaverHostTests {
    [STATestMethod]
    public async Task DisposedHost_RejectsStartupBeforeParsingOrCreatingWindows() {
        using var host = new ScreenSaverHost();
        host.Dispose();
        host.Dispose();
        Assert.IsTrue(host.IsStopping);
        // 无效参数也必须先受生命周期保护，旧实现会先解析并抛 ArgumentException
        await Assert.ThrowsAsync<OperationCanceledException>(() => TraceStartupAsync(host, ["--unknown-option"]));
    }

    [STATestMethod]
    [DataRow("{")]
    [DataRow("null")]
    public async Task InvalidDisplayLayout_FailsBeforeAnyWindowIsCreated(string layout) {
        using var host = new ScreenSaverHost();
        var arguments = Arguments(layout);
        if (layout == "null") await Assert.ThrowsExactlyAsync<InvalidDataException>(() => TraceStartupAsync(host, arguments));
        else await Assert.ThrowsExactlyAsync<JsonException>(() => TraceStartupAsync(host, arguments));
        host.Dispose();
        Assert.IsTrue(host.IsStopping);
    }

    [STATestMethod]
    [DataRow("{\"Displays\":[]}")]
    [DataRow("{\"Displays\":null}")]
    [DataRow("{\"Displays\":[{\"DeviceId\":\"test\",\"Width\":0,\"Height\":1080}]}")]
    public async Task NoUsableDisplay_FailsBeforeStartingTheBrowser(string layout) {
        using var host = new ScreenSaverHost();
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => TraceStartupAsync(host, Arguments(layout)));
        Assert.AreEqual("No connected screen saver display is available.", error.Message);
    }

    [STATestMethod]
    [DataRow("{")]
    [DataRow("null")]
    public async Task InvalidPlaybackData_FailsBeforeStartingTheBrowser(string startup) {
        using var host = new ScreenSaverHost();
        var arguments = Arguments("{\"Displays\":[{\"DeviceId\":\"test\",\"Width\":1920,\"Height\":1080}]}", startup);
        if (startup == "null") await Assert.ThrowsExactlyAsync<InvalidDataException>(() => TraceStartupAsync(host, arguments));
        else await Assert.ThrowsExactlyAsync<JsonException>(() => TraceStartupAsync(host, arguments));
    }

    [STATestMethod]
    public void DisposedWindowPlacement_DetachesFromALiveWindowWithoutCreatingItsHandle() {
        var window = new Window();
        try {
            Assert.AreEqual(nint.Zero, new WindowInteropHelper(window).Handle);
            var reference = CreateDisposedPlacement(window);
            for (int attempt = 0; attempt < 10 && reference.IsAlive; attempt++) {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
            Assert.IsFalse(reference.IsAlive, "The live window must not retain the disposed placement through event handlers.");
            Assert.AreEqual(nint.Zero, new WindowInteropHelper(window).Handle);
            Assert.IsFalse(window.IsVisible);
            GC.KeepAlive(window);
        }
        finally { window.Close(); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateDisposedPlacement(Window window) {
        var placement = new ScreenSaverWindowPlacement(window, new ScreenSaverDisplay { DeviceId = "test", Width = 1920, Height = 1080 });
        placement.Update(new ScreenSaverDisplay { DeviceId = "test", X = -1920, Width = 1920, Height = 1080 });
        placement.Dispose();
        placement.Dispose();
        return new WeakReference(placement);
    }

    private static async Task TraceStartupAsync(ScreenSaverHost host, string[] arguments) {
        try { await host.StartAsync(arguments); }
        catch (Exception ex) { Console.WriteLine(ex); throw; }
    }

    internal static string[] Arguments(string layout, string? startup = null) {
        var arguments = new List<string> { "--file-path", "unused.jpg", "--wallpaper-type", "RImage", "--effect", "none", "--preview", "--displays", layout };
        if (startup != null) arguments.AddRange(["--startup-data", startup]);
        return arguments.ToArray();
    }
}
