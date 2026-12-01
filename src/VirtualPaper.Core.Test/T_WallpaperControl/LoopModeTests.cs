using System.Text.Json;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

[TestClass]
[TestCategory("Backend")]
public partial class LoopModeTests {
    [TestCleanup]
    public void Cleanup() => TestDataBuilder.CleanupTempFiles(_files);

    [TestMethod]
    public async Task Sequential_WrapsInGroupOrder_AndNeverResolvesDisabledMembers() {
        var first = Data("first");
        var last = Data("last");
        var resolved = new List<string>();
        using var mode = MockFactory.CreateLoopMode(new() {
            WallpaperUids = ["first", "disabled", "last"], DisabledWallpaperUids = ["DISABLED"]
        }, (uid, _) => {
            resolved.Add(uid);
            return Task.FromResult<IWpPlayerData?>(uid == "first" ? first : last);
        });

        Assert.AreEqual(PlaybackMode.Loop, mode.Mode);
        Assert.AreSame(first, (await mode.GetWallpaperAsync()).Data);
        Assert.AreSame(last, (await mode.GetWallpaperAsync()).Data);
        Assert.AreSame(first, (await mode.GetWallpaperAsync()).Data);
        CollectionAssert.AreEqual(new[] { "first", "last", "first" }, resolved);
    }

    [TestMethod]
    public async Task GroupEdits_DoNotChangeTheRunningSelectionSnapshot() {
        var group = new WallpaperLoopGroup { WallpaperUids = ["first", "second"], DisabledWallpaperUids = ["second"] };
        var resolved = new List<string>();
        var data = Data("first");
        using var mode = MockFactory.CreateLoopMode(group, (uid, _) => {
            resolved.Add(uid);
            return Task.FromResult<IWpPlayerData?>(data);
        });
        group.WallpaperUids[0] = "replacement";
        group.DisabledWallpaperUids[0] = "first";

        Assert.AreSame(data, (await mode.GetWallpaperAsync()).Data);
        Assert.AreSame(data, (await mode.GetWallpaperAsync()).Data);
        CollectionAssert.AreEqual(new[] { "first", "first" }, resolved);
    }

    [TestMethod]
    [DataRow("unresolved")]
    [DataRow("missing")]
    [DataRow("unknown-runtime")]
    [DataRow("io")]
    [DataRow("metadata")]
    [DataRow("access")]
    [DataRow("json")]
    public async Task UnavailableMember_IsSkipped_AndTheNextValidMemberIsReturned(string failure) {
        var invalid = Data("invalid");
        if (failure == "missing") File.Delete(invalid.FilePath);
        if (failure == "unknown-runtime") invalid.RType = RuntimeType.RUnknown;
        var valid = Data("valid");
        var resolved = new List<string>();
        using var mode = MockFactory.CreateLoopMode(new() { WallpaperUids = ["invalid", "valid"] }, (uid, _) => {
            resolved.Add(uid);
            if (uid == "valid") return Task.FromResult<IWpPlayerData?>(valid);
            return failure switch {
                "io" => Task.FromException<IWpPlayerData?>(new IOException("Metadata could not be read")),
                "metadata" => Task.FromException<IWpPlayerData?>(new InvalidDataException("Unsupported metadata")),
                "access" => Task.FromException<IWpPlayerData?>(new UnauthorizedAccessException("Access denied")),
                "json" => Task.FromException<IWpPlayerData?>(new JsonException("Malformed metadata")),
                _ => Task.FromResult<IWpPlayerData?>(failure == "unresolved" ? null : invalid)
            };
        });

        Assert.AreSame(valid, (await mode.GetWallpaperAsync()).Data);
        CollectionAssert.AreEqual(new[] { "invalid", "valid" }, resolved);
        Assert.IsFalse(mode.StoppingToken.IsCancellationRequested);
    }

    [TestMethod]
    [DataRow("empty", 0)]
    [DataRow("disabled", 0)]
    [DataRow("missing", 2)]
    public async Task NoAvailableMembers_FailsAfterAtMostOnePass(string scenario, int expectedReads) {
        var group = new WallpaperLoopGroup {
            WallpaperUids = scenario == "empty" ? [] : ["first", "second"],
            DisabledWallpaperUids = scenario == "disabled" ? ["first", "second"] : []
        };
        int reads = 0;
        using var mode = MockFactory.CreateLoopMode(group, (_, _) => {
            reads++;
            return Task.FromResult<IWpPlayerData?>(null);
        });

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => mode.GetWallpaperAsync());
        Assert.AreEqual(expectedReads, reads);
        Assert.IsFalse(mode.StoppingToken.IsCancellationRequested);
    }

    [TestMethod]
    public async Task FailedSelection_DoesNotLosePosition_AndCanReadRecoveredMembers() {
        var first = Data("first");
        var second = Data("second");
        bool available = true;
        using var mode = MockFactory.CreateLoopMode(new() { WallpaperUids = ["first", "second"] },
            (uid, _) => Task.FromResult<IWpPlayerData?>(available ? uid == "first" ? first : second : null));
        Assert.AreSame(first, (await mode.GetWallpaperAsync()).Data);
        available = false;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => mode.GetWallpaperAsync());
        available = true;

        Assert.AreSame(second, (await mode.GetWallpaperAsync()).Data);
    }

    [TestMethod]
    public async Task UnexpectedResolverFailure_IsReportedWithoutSkippingToAnotherMember() {
        var error = new InvalidOperationException("Unexpected resolver failure");
        int reads = 0;
        using var mode = MockFactory.CreateLoopMode(new() { WallpaperUids = ["first", "second"] }, (_, _) => {
            reads++;
            return Task.FromException<IWpPlayerData?>(error);
        });

        var actual = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => mode.GetWallpaperAsync());
        Assert.AreSame(error, actual);
        Assert.AreEqual(1, reads);
    }

    [TestMethod]
    public async Task CallerCancellation_DoesNotStopModeOrAdvancePastTheCancelledMember() {
        var data = Data("first");
        var pending = new TaskCompletionSource<IWpPlayerData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolved = new List<string>();
        using var mode = MockFactory.CreateLoopMode(new() { WallpaperUids = ["first", "second"] }, (uid, _) => {
            resolved.Add(uid);
            return resolved.Count == 1 ? pending.Task : Task.FromResult<IWpPlayerData?>(data);
        });
        using var caller = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var selecting = mode.GetWallpaperAsync(caller.Token);
        try {
            caller.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => selecting.WaitAsync(timeout.Token));
            Assert.IsFalse(mode.StoppingToken.IsCancellationRequested);
            Assert.AreSame(data, (await mode.GetWallpaperAsync(timeout.Token)).Data);
            CollectionAssert.AreEqual(new[] { "first", "first" }, resolved);
        }
        finally { pending.TrySetResult(data); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StopOrDispose_CancelsPendingResolution_AndCannotBeRestarted(bool dispose) {
        var pending = new TaskCompletionSource<IWpPlayerData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken received = default;
        using var mode = MockFactory.CreateLoopMode(new() { WallpaperUids = ["first"] }, (_, token) => {
            received = token;
            return pending.Task;
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var selecting = mode.GetWallpaperAsync();
        try {
            if (dispose) mode.Dispose(); else mode.Stop();
            await Assert.ThrowsAsync<OperationCanceledException>(() => selecting.WaitAsync(timeout.Token));
            Assert.IsTrue(received.IsCancellationRequested);
            mode.Stop();
            mode.Dispose();
            await Assert.ThrowsAsync<OperationCanceledException>(() => mode.GetWallpaperAsync(timeout.Token));
        }
        finally { pending.TrySetResult(null); }
    }

    [TestMethod]
    public async Task CancelledQueuedSelection_DoesNotInterruptTheActiveSelectionOrConsumeAnItem() {
        var first = Data("first");
        var second = Data("second");
        var pending = new TaskCompletionSource<IWpPlayerData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolved = new List<string>();
        using var mode = MockFactory.CreateLoopMode(new() { WallpaperUids = ["first", "second"] }, (uid, _) => {
            resolved.Add(uid);
            return uid == "first" ? pending.Task : Task.FromResult<IWpPlayerData?>(second);
        });
        var active = mode.GetWallpaperAsync();
        using var caller = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var queued = mode.GetWallpaperAsync(caller.Token);
        try {
            caller.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => queued.WaitAsync(timeout.Token));
            CollectionAssert.AreEqual(new[] { "first" }, resolved);
            Assert.IsFalse(active.IsCompleted);
            pending.SetResult(first);
            Assert.AreSame(first, (await active.WaitAsync(timeout.Token)).Data);
            Assert.AreSame(second, (await mode.GetWallpaperAsync(timeout.Token)).Data);
            CollectionAssert.AreEqual(new[] { "first", "second" }, resolved);
        }
        finally {
            pending.TrySetResult(first);
            await active.WaitAsync(timeout.Token);
        }
    }

    private WpPlayerData Data(string uid) {
        string path = Path.GetTempFileName();
        _files.Add(path);
        return new() { WallpaperUid = uid, FilePath = path, RType = RuntimeType.RImage };
    }

    private readonly List<string> _files = [];
}
