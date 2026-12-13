using System.Reflection;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Cores.Players.Web;
using VirtualPaper.Models.Cores;

namespace VirtualPaper.Core.Test.T_Common;

[TestClass]
public class WpPlayerWebLifetimeTests {
    [TestMethod]
    public async Task DisposeBeforeStart_CompletesPendingWaits_AndRejectsRestart() {
        var data = new WpPlayerData {
            RType = RuntimeType.RImage, FilePath = "wallpaper.png",
            WpEffectFilePathUsing = "using.json", WpEffectFilePathTemplate = "template.json"
        };
        var player = new WpPlayerWeb(data, null, isPreview: false);
        var process = player.Proc;
        var startup = Field<TaskCompletionSource<Exception?>>(player, "_tcsProcessWait");
        var initial = Field<TaskCompletionSource<bool>>(player, "_initialContentReady");
        var request = new WallpaperUpdateRequest();
        var update = request.WaitAsync(CancellationToken.None);
        var capture = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        SetField(player, "_updateRequest", request);
        SetField(player, "_captureCompletion", capture);
        try {
            player.Dispose();
            player.Dispose();
            Assert.IsTrue(startup.Task.IsCompletedSuccessfully, "Disposal must release the window-handle wait.");
            Assert.IsInstanceOfType<ObjectDisposedException>(startup.Task.Result);
            Assert.IsTrue(initial.Task.IsCompletedSuccessfully);
            Assert.IsFalse(initial.Task.Result);
            Assert.IsFalse(await update.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.IsTrue(capture.Task.IsCompletedSuccessfully, "Disposal must release a pending screenshot wait.");
            Assert.IsFalse(capture.Task.Result);
            Assert.IsFalse(request.Complete(request.Id, true), "A late receipt must not revive the disposed request.");
            Assert.IsFalse(player.CanUpdate(data));
            Assert.IsFalse(await player.ShowAsync(CancellationToken.None), "A disposed player must not launch a process.");
            Assert.AreSame(data, player.Data);
            Assert.AreSame(process, player.Proc);
        }
        finally { request.Fail(); process.Dispose(); }
    }

    private static T Field<T>(WpPlayerWeb player, string name) =>
        (T)typeof(WpPlayerWeb).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(player)!;

    private static void SetField(WpPlayerWeb player, string name, object value) =>
        typeof(WpPlayerWeb).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(player, value);
}
