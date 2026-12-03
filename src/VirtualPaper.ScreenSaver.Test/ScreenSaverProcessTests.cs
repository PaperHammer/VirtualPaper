using System.Diagnostics;
using System.Text.Json;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.ScreenSaver.Runtime;

namespace VirtualPaper.ScreenSaver.Test;

[TestClass]
public class ScreenSaverProcessTests {
    [TestMethod]
    [DataRow("arguments")]
    [DataRow("layout")]
    [DataRow("playback")]
    public async Task InvalidStartup_ReportsOneFailureAndExitsWithoutShowingAScreenSaver(string failure) {
        string executable = Path.ChangeExtension(typeof(ScreenSaverHost).Assembly.Location, ".exe");
        Assert.IsTrue(File.Exists(executable), "The solution build must provide the actual screen saver executable.");
        var info = new ProcessStartInfo(executable) {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        // 所有输入均在光标、浏览器和窗口初始化之前失败，不发送真实屏保启动请求
        string[] arguments = failure switch {
            "arguments" => ["--unknown-option"],
            "layout" => ScreenSaverHostTests.Arguments("null"),
            _ => ScreenSaverHostTests.Arguments("{\"Displays\":[{\"DeviceId\":\"test\",\"Width\":1920,\"Height\":1080}]}", "null"),
        };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info);
        Assert.IsNotNull(process);
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        try {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            string output = await stdout;
            string errors = await stderr;
            Assert.AreEqual(1, process.ExitCode, output + errors);
            var messages = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(line => JsonSerializer.Deserialize(line, IpcMessageContext.Default.IpcMessage)).ToArray();
            var receipt = messages.OfType<VirtualPaperMessageWallpaperLoaded>().Single();
            Assert.IsFalse(receipt.Success);
            Assert.IsNull(receipt.RequestId);
            Assert.IsTrue(messages.OfType<VirtualPaperMessageConsole>().Any(message => message.MsgType == ConsoleMessageType.Error && !string.IsNullOrWhiteSpace(message.Message)));
        }
        finally {
            if (!process.HasExited) {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
            await Task.WhenAll(stdout, stderr);
        }
    }
}
