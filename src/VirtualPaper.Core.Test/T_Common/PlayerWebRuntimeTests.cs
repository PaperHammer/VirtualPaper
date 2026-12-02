using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Utils.IPC;
using System.Text.Json;
using Moq;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.Players.Web;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_Common;

[TestClass]
public class PlayerWebRuntimeTests {
    [TestMethod]
    public void StartupArguments_IncludeConfiguredRoots_AndKeepOlderPayloadsCompatible() {
        string root = Path.Combine(Path.GetTempPath(), "vp-startup-roots");
        var settings = new Mock<ISettings>();
        settings.SetupGet(item => item.WallpaperDir).Returns(root);
        settings.SetupGet(item => item.BuiltInWallpapersDir).Returns(root + "-builtin");
        var files = new List<string>();
        try {
            var data = TestDataBuilder.CreateValidPlayerData(files).Object;
            string json = new PlayerWebSrartArgs(data, false, Settings: settings.Object).ToJson();
            var restored = JsonSerializer.Deserialize(json, StartArgsWebContext.Default.StartArgsWeb)!;
            CollectionAssert.AreEqual(new[] { root, root + "-builtin" }, restored.WallpaperRoots);
            Assert.AreEqual(data.FilePath, restored.FilePath);
            var old = JsonSerializer.Deserialize("{\"runtimeType\":\"RImage\"}", StartArgsWebContext.Default.StartArgsWeb)!;
            Assert.IsEmpty(old.WallpaperRoots);
            Assert.AreEqual(new WallpaperTransitionOptions(), old.Transition);
            settings.SetupGet(item => item.WallpaperTransition).Returns(new WallpaperTransitionOptions {
                Effect = WallpaperTransitionEffect.Zoom, DurationMs = 1400, Easing = WallpaperTransitionEasing.Linear,
            });
            var configured = JsonSerializer.Deserialize(new PlayerWebSrartArgs(data, false, Settings: settings.Object).ToJson(),
                StartArgsWebContext.Default.StartArgsWeb)!;
            Assert.AreEqual(settings.Object.WallpaperTransition, configured.Transition);
        }
        finally { TestDataBuilder.CleanupTempFiles(files); }
    }

    [TestMethod]
    public async Task ContentReceipt_RequiresTheMatchingId_AndPropagatesFailure() {
        var request = new WallpaperUpdateRequest();
        var waiting = request.WaitAsync(CancellationToken.None);
        Assert.IsFalse(request.Complete("another-id", true));
        Assert.IsFalse(waiting.IsCompleted);
        Assert.IsTrue(request.Complete(request.Id, false));
        Assert.IsFalse(await waiting);
        Assert.IsFalse(request.Complete(request.Id, true));
    }

    [TestMethod]
    public async Task CancelledReceipt_CannotCompleteTheNextRequest_AndExitReleasesItsWait() {
        var cancelled = new WallpaperUpdateRequest();
        using var cancellation = new CancellationTokenSource();
        var waiting = cancelled.WaitAsync(cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => waiting);
        var next = new WallpaperUpdateRequest();
        var nextWait = next.WaitAsync(CancellationToken.None);
        Assert.IsFalse(next.Complete(cancelled.Id, true));
        Assert.IsFalse(nextWait.IsCompleted);
        next.Fail();
        Assert.IsFalse(await nextWait);
    }

    [TestMethod]
    public void ContentReceipt_RoundTripsWithItsRequestId_AndOlderLoadedMessagesRemainReadable() {
        IpcMessage result = new VirtualPaperMessageWallpaperLoaded { RequestId = "update-id", Success = true };
        var json = JsonSerializer.Serialize(result, IpcMessageContext.Default.IpcMessage);
        var restored = (VirtualPaperMessageWallpaperLoaded)JsonSerializer.Deserialize(json, IpcMessageContext.Default.IpcMessage)!;
        Assert.AreEqual("update-id", restored.RequestId);
        Assert.IsTrue(restored.Success);
        var old = (VirtualPaperMessageWallpaperLoaded)JsonSerializer.Deserialize("{\"$type\":\"msg_wploaded\",\"Success\":true}", IpcMessageContext.Default.IpcMessage)!;
        Assert.IsNull(old.RequestId);
        Assert.IsTrue(old.Success);
        IpcMessage cancel = new VirtualPaperUpdateCmd { RequestId = "update-id", Cancel = true };
        var command = (VirtualPaperUpdateCmd)JsonSerializer.Deserialize(JsonSerializer.Serialize(cancel, IpcMessageContext.Default.IpcMessage), IpcMessageContext.Default.IpcMessage)!;
        Assert.AreEqual("update-id", command.RequestId);
        Assert.IsTrue(command.Cancel);
    }

    [TestMethod]
    public void Compatibility_CoversAllRuntimePairs_WithoutAllowingUnknownOrCrossing3DPages() {
        var regular = new[] { RuntimeType.RImage, RuntimeType.RVideo, RuntimeType.RWeb };
        foreach (var current in Enum.GetValues<RuntimeType>())
            foreach (var next in Enum.GetValues<RuntimeType>()) {
                bool expected = regular.Contains(current) && regular.Contains(next)
                    || current == RuntimeType.RImage3D && next == RuntimeType.RImage3D;
                Assert.AreEqual(expected, PlayerWebRuntime.CanReuse(current, next), $"{current} -> {next}");
            }
    }

    [TestMethod]
    public void ResourceUrls_UseActualRelativeFoldersAndEscapedNames_AndKeepLibrariesSeparate() {
        string root = Path.Combine(Path.GetTempPath(), "vp-resource-paths");
        var first = WallpaperResourcePath.Create(root, Path.Combine(root, "different-folder", "风景 #1%.png"));
        var web = WallpaperResourcePath.Create(root, Path.Combine(root, "web", "sub folder", "index.html"));
        var builtin = WallpaperResourcePath.Create(root + "-builtin", Path.Combine(root + "-builtin", "web", "index.html"));
        var casing = WallpaperResourcePath.Create(root.ToUpperInvariant() + Path.DirectorySeparatorChar,
            Path.Combine(root, "another", "movie.webm"));

        Assert.AreEqual(first.HostName, web.HostName);
        Assert.AreEqual(first.HostName, casing.HostName);
        Assert.AreNotEqual(first.HostName, builtin.HostName);
        Assert.AreEqual($"https://{first.HostName}/different-folder/{Uri.EscapeDataString("风景 #1%.png")}", first.Url);
        Assert.AreEqual($"https://{web.HostName}/web/sub%20folder/index.html", web.Url);
        Assert.AreEqual(root, first.Root);
    }

    [TestMethod]
    public void ResourceUrls_RejectReferencesOutsideTheMappedLibrary() {
        string root = Path.Combine(Path.GetTempPath(), "vp-resource-paths");
        Assert.ThrowsExactly<ArgumentException>(() => WallpaperResourcePath.Create(root, Path.Combine(root + "-other", "image.png")));
        Assert.ThrowsExactly<ArgumentException>(() => WallpaperResourcePath.Create(root, Path.Combine(root, "..", "image.png")));
    }
}
