using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;
using VirtualPaper.Core.Test.Infrastructure;
using System.Runtime.CompilerServices;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class LoopModeTests {
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FirstAvailableSelection_DoesNotAllocateACompleteGroupPerSwitch(bool random) {
        string path = Data("allocation-probe").FilePath;
        int reads = 0;
        LoopMode CreateMode(int count) => MockFactory.CreateLoopMode(new() {
            WallpaperUids = Enumerable.Range(0, count).Select(index => "member-" + index).ToArray()
        }, (uid, _) => {
            reads++;
            return Task.FromResult<IWpPlayerData?>(new WpPlayerData {
                WallpaperUid = uid, FilePath = path, RType = RuntimeType.RImage
            });
        });
        using var small = CreateMode(8);
        using var large = CreateMode(50_000);
        await small.SetRandomAsync(random);
        await large.SetRandomAsync(random);

        long smallBytes = await MeasureSelectionAllocationsAsync(small);
        long largeBytes = await MeasureSelectionAllocationsAsync(large);

        TestContext.WriteLine($"Ten selections: small={smallBytes} bytes, large={largeBytes} bytes; random={random}");
        Assert.AreEqual(30, reads, "Every warmup/selection must resolve exactly one available member.");
        // 留出运行时开销余量，但不能为每次切换分配与五万项规模相关的数组
        Assert.IsLessThan(smallBytes + 32_768, largeBytes,
            "Selecting an available item must not allocate a complete group-sized candidate list.");
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(7)]
    [DataRow(257)]
    public async Task RandomExhaustion_ResolvesEveryEnabledMemberExactlyOnce(int count) {
        string[] uids = Enumerable.Range(0, count).Select(index => "member-" + index).ToArray();
        var resolved = new List<string>();
        using var mode = MockFactory.CreateLoopMode(new() {
            WallpaperUids = [.. uids, "disabled"], DisabledWallpaperUids = ["disabled"]
        }, (uid, _) => {
            resolved.Add(uid);
            return Task.FromResult<IWpPlayerData?>(null);
        });
        await mode.SetRandomAsync(true);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => mode.GetWallpaperAsync());

        Assert.HasCount(count, resolved);
        CollectionAssert.AreEquivalent(uids, resolved);
    }

    [TestMethod]
    public async Task CancelledRandomFallback_DoesNotRetainUnavailableCandidatesForTheNextSelection() {
        string path = Data("recovered").FilePath;
        using var caller = new CancellationTokenSource();
        var resolved = new List<string>();
        bool recovering = false;
        using var mode = MockFactory.CreateLoopMode(new() { WallpaperUids = ["first", "second", "third"] }, (uid, _) => {
            resolved.Add(uid);
            if (recovering) return Task.FromResult<IWpPlayerData?>(new WpPlayerData {
                WallpaperUid = uid, FilePath = path, RType = RuntimeType.RImage
            });
            if (resolved.Count == 2) caller.Cancel();
            return Task.FromResult<IWpPlayerData?>(null);
        });
        await mode.SetRandomAsync(true);

        await Assert.ThrowsAsync<OperationCanceledException>(() => mode.GetWallpaperAsync(caller.Token));
        Assert.HasCount(2, resolved);
        Assert.AreNotEqual(resolved[0], resolved[1]);
        Assert.IsFalse(mode.StoppingToken.IsCancellationRequested);
        recovering = true;
        resolved.Clear();

        var request = await mode.GetWallpaperAsync();
        Assert.HasCount(1, resolved);
        Assert.AreEqual(resolved[0], request.Data.WallpaperUid);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CompletedSelections_UnsubscribeAndDoNotKeepDisposedModesAlive(bool random) {
        var context = new Mock<IWallpaperPlayModeContext>();
        var reference = CreateReleasedMode(Data("collectible").FilePath, random, context.Object);
        context.VerifyAdd(host => host.PlayerRestoreCompleted += It.IsAny<EventHandler>(), Times.Once);
        context.VerifyRemove(host => host.PlayerRestoreCompleted -= It.IsAny<EventHandler>(), Times.Once);
        context.VerifyAdd(host => host.PlaybackStateChanged += It.IsAny<EventHandler>(), Times.Once);
        context.VerifyRemove(host => host.PlaybackStateChanged -= It.IsAny<EventHandler>(), Times.Once);
        // Moq 的调用记录会保留事件委托，清理记录后只验证发布者的实际订阅引用
        context.Invocations.Clear();

        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        // 发布者保持存活，确保能发现忘记解除恢复事件订阅造成的引用保留
        GC.KeepAlive(context.Object);

        Assert.IsFalse(reference.IsAlive, "Completed work and a live event publisher must not retain a disposed mode.");
    }

    private static async Task<long> MeasureSelectionAllocationsAsync(LoopMode mode) {
        // 解析器返回已完成任务，不切换线程；构造分组和预热均不计入测量
        for (int index = 0; index < 5; index++) await mode.GetWallpaperAsync();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < 10; index++) await mode.GetWallpaperAsync();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateReleasedMode(string path, bool random, IWallpaperPlayModeContext context) {
        using var mode = MockFactory.CreateLoopMode(new() { WallpaperUids = ["first", "second"] },
            (uid, _) => Task.FromResult<IWpPlayerData?>(new WpPlayerData {
                WallpaperUid = uid, FilePath = path, RType = RuntimeType.RImage
            }));
        mode.SetRandomAsync(random).GetAwaiter().GetResult();
        var initial = mode.GetWallpaperAsync().GetAwaiter().GetResult();
        mode.Initialize(context, new(true, initial.Data.WallpaperUid));
        for (int index = 0; index < 40; index++) mode.GetWallpaperAsync().GetAwaiter().GetResult();
        return new WeakReference(mode);
    }
}
