using System.Reflection;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Models.Cores;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

[TestClass]
[TestCategory("Backend")]
public partial class LoopModeRuntimeTests {
    [TestInitialize]
    public void Initialize() {
        _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-loop-runtime-" + Guid.NewGuid().ToString("N"))).FullName;
        _items = new[] { "first", "second", "third" }.Select(uid => {
            string path = Path.Combine(_root, uid + ".png");
            File.WriteAllBytes(path, [1]);
            return new WpPlayerData { WallpaperUid = uid, RType = RuntimeType.RImage, FilePath = path };
        }).ToArray();
        _resolve = (uid, _) => Task.FromResult<IWpPlayerData?>(_items.Single(item => item.WallpaperUid == uid));
        _loop = new(new() { Id = "group", WallpaperUids = _items.Select(item => item.WallpaperUid).ToArray() },
            (uid, token) => _resolve(uid, token), _clock);
        _loop.SetInterval(10);
        UseSuccessfulApply();
    }

    [TestCleanup]
    public async Task Cleanup() {
        _loop.Dispose();
        if (_running != null) await _running.WaitAsync(TimeSpan.FromSeconds(5));
        Directory.Delete(_root, true);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UninitializedOrDisposedMode_CannotDispatchCommandsOrBecomeActive(bool disposed) {
        if (disposed) _loop.Dispose();
        Assert.IsFalse(await _loop.NextAsync());
        Assert.IsFalse(await _loop.StopLoopAsync());
        Assert.IsFalse(_loop.SetPaused(true));
        Assert.IsFalse(_loop.State.IsActive);
        _context.VerifyNoOtherCalls();
        if (disposed) {
            _loop.Initialize(_context.Object, new(true, "first"));
            Assert.IsFalse(_loop.State.IsActive);
        }
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(86400)]
    public async Task SupportedIntervalBoundaries_ScheduleExactlyOneTimer(int seconds) {
        _loop.SetInterval(seconds);
        await StartAsync();
        Assert.AreEqual(seconds, _loop.State.IntervalSeconds);
        Assert.AreEqual(_clock.GetUtcNow().AddSeconds(seconds), _clock.NextDue);
        Assert.AreEqual(1, _clock.ActiveTimers);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(0)]
    [DataRow(86401)]
    public async Task InvalidInterval_DoesNotChangeTheLiveSchedule(int seconds) {
        await StartAsync();
        var due = _clock.NextDue;
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _loop.SetInterval(seconds));
        Assert.AreEqual(10, _loop.State.IntervalSeconds);
        Assert.AreEqual(due, _clock.NextDue);
        Assert.AreEqual(1, _clock.ActiveTimers);
    }

    [TestMethod]
    public async Task ScheduleVersionWraparound_RejectsTheOldTick_AndAllowsTheNewDeadline() {
        var versionField = typeof(LoopMode).GetField("_scheduleVersion", BindingFlags.Instance | BindingFlags.NonPublic)!;
        versionField.SetValue(_loop, long.MaxValue - 1);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var staleRequest = new TaskCompletionSource<WallpaperPlayRequest?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int applies = 0;
        _context.Setup(host => host.ApplyAsync(It.IsAny<Func<CancellationToken, Task<WallpaperPlayRequest?>>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Func<CancellationToken, Task<WallpaperPlayRequest?>> prepare, CancellationToken token) => {
                bool first = Interlocked.Increment(ref applies) == 1;
                if (first) { entered.TrySetResult(); await release.Task.WaitAsync(token); }
                var request = await prepare(token);
                if (first) staleRequest.TrySetResult(request);
                return request.HasValue ? new WallpaperModeApplyResult(true, request.Value.Data.WallpaperUid) : (WallpaperModeApplyResult?)null;
            });
        await StartAsync();
        Assert.AreEqual(long.MaxValue, (long)versionField.GetValue(_loop)!);
        _clock.Advance(TimeSpan.FromSeconds(10));
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            _loop.SetInterval(10);
            Assert.AreEqual(long.MinValue, (long)versionField.GetValue(_loop)!);
            release.SetResult();
            Assert.IsNull(await staleRequest.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            var due = _clock.GetUtcNow().AddSeconds(10);
            await UntilAsync(() => _clock.ActiveTimers == 1 && _clock.NextDue == due);
            Assert.AreEqual("first", _loop.State.WallpaperUid);
            Assert.IsFalse(_loop.State.HasError);
            _clock.Advance(TimeSpan.FromSeconds(10));
            await UntilAsync(() => _loop.State.WallpaperUid == "second" && _clock.ActiveTimers == 1);
            Assert.AreEqual(2, applies);
        }
        finally { release.TrySetResult(); }
    }

    [TestMethod]
    public async Task ChangingInterval_CancelsTheOldDeadline_AndUsesTheNewFullInterval() {
        await StartAsync();
        _clock.Advance(TimeSpan.FromSeconds(9));
        _loop.SetInterval(20);
        var due = _clock.GetUtcNow().AddSeconds(20);
        await UntilAsync(() => _clock.ActiveTimers == 1 && _clock.NextDue == due);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        _clock.Advance(TimeSpan.FromSeconds(19));
        await UntilAsync(() => _loop.State.WallpaperUid == "second");
        _context.Verify(host => host.ApplyAsync(It.IsAny<Func<CancellationToken, Task<WallpaperPlayRequest?>>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task InitialPartialFailure_PausesWithoutATimer_AndNextRecoversWithoutResuming() {
        await StartAsync(initialSuccess: false);
        Assert.IsTrue(_loop.State.HasError);
        Assert.IsTrue(_loop.State.IsPaused);
        Assert.AreEqual(0, _clock.ActiveTimers);
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.IsTrue(await _loop.NextAsync());
        Assert.AreEqual("second", _loop.State.WallpaperUid);
        Assert.IsFalse(_loop.State.HasError);
        Assert.IsTrue(_loop.State.IsPaused);
        Assert.AreEqual(0, _clock.ActiveTimers);
        Assert.IsTrue(_loop.SetPaused(false));
        await UntilAsync(() => _clock.ActiveTimers == 1);
        _clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => _loop.State.WallpaperUid == "third");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedScheduledApply_PausesWithoutRetrying_AndManualRecoveryRetainsPause(bool throws) {
        int attempts = 0;
        _context.Setup(host => host.ApplyAsync(It.IsAny<Func<CancellationToken, Task<WallpaperPlayRequest?>>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Func<CancellationToken, Task<WallpaperPlayRequest?>> prepare, CancellationToken token) => {
                var request = await prepare(token);
                if (++attempts == 1) {
                    if (throws) throw new IOException("Player update failed");
                    return new WallpaperModeApplyResult(false, "surviving-player");
                }
                return new WallpaperModeApplyResult(true, request!.Value.Data.WallpaperUid);
            });
        await StartAsync();
        _clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => _loop.State.HasError && _clock.ActiveTimers == 0);
        Assert.IsTrue(_loop.State.IsPaused);
        Assert.AreEqual(throws ? "first" : "surviving-player", _loop.State.WallpaperUid);
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.AreEqual(1, attempts);
        Assert.IsTrue(await _loop.NextAsync());
        Assert.AreEqual("third", _loop.State.WallpaperUid);
        Assert.IsTrue(_loop.State.IsPaused);
        Assert.IsFalse(_loop.State.HasError);
        _context.Verify(host => host.NotifyChanged(It.Is<Exception>(error => error != null)), throws ? Times.Once() : Times.Never());
    }

    [TestMethod]
    public async Task CancellingAQueuedNext_DoesNotConsumeAnItemOrCancelTheActiveNext() {
        await StartAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Setup(host => host.ApplyAsync(It.IsAny<Func<CancellationToken, Task<WallpaperPlayRequest?>>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Func<CancellationToken, Task<WallpaperPlayRequest?>> prepare, CancellationToken token) => {
                var request = await prepare(token);
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
                return new WallpaperModeApplyResult(true, request!.Value.Data.WallpaperUid);
            });
        var first = _loop.NextAsync();
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var cancellation = new CancellationTokenSource();
            var queued = _loop.NextAsync(cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => queued.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreEqual("first", _loop.State.WallpaperUid);
            Assert.IsFalse(_loop.State.HasError);
            release.SetResult();
            Assert.IsTrue(await first.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreEqual("second", _loop.State.WallpaperUid);
            UseSuccessfulApply();
            Assert.IsTrue(await _loop.NextAsync());
            Assert.AreEqual("third", _loop.State.WallpaperUid);
        }
        finally { release.TrySetResult(); await first.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    public async Task CancelledResolution_DoesNotPauseOrAdvance_AndIgnoresItsLateResult() {
        await StartAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new TaskCompletionSource<IWpPlayerData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _resolve = (uid, _) => { Assert.AreEqual("second", uid); entered.TrySetResult(); return delayed.Task; };
        using var cancellation = new CancellationTokenSource();
        var next = _loop.NextAsync(cancellation.Token);
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => next.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreEqual("first", _loop.State.WallpaperUid);
            Assert.IsFalse(_loop.State.HasError);
            Assert.IsFalse(_loop.State.IsPaused);
            delayed.SetResult(_items[1]);
            Assert.IsTrue(await _loop.NextAsync());
            Assert.AreEqual("second", _loop.State.WallpaperUid);
        }
        finally { delayed.TrySetResult(_items[1]); }
    }

    [TestMethod]
    public async Task PauseDuringApply_IsPreservedAfterSuccess_AndNoNewTimerStarts() {
        await StartAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Setup(host => host.ApplyAsync(It.IsAny<Func<CancellationToken, Task<WallpaperPlayRequest?>>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Func<CancellationToken, Task<WallpaperPlayRequest?>> prepare, CancellationToken token) => {
                var request = await prepare(token);
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
                return new WallpaperModeApplyResult(true, request!.Value.Data.WallpaperUid);
            });
        var next = _loop.NextAsync();
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(_loop.SetPaused(true));
            release.SetResult();
            Assert.IsTrue(await next.WaitAsync(TimeSpan.FromSeconds(5)));
            await UntilAsync(() => _clock.ActiveTimers == 0);
            Assert.IsTrue(_loop.State.IsPaused);
            Assert.AreEqual("second", _loop.State.WallpaperUid);
        }
        finally { release.TrySetResult(); await next.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    public async Task DisposeDuringAnUncooperativeApply_DoesNotPublishItsLateSuccess() {
        await StartAsync();
        var late = new TaskCompletionSource<WallpaperModeApplyResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Setup(host => host.ApplyAsync(It.IsAny<Func<CancellationToken, Task<WallpaperPlayRequest?>>>(), It.IsAny<CancellationToken>())).Returns(late.Task);
        var next = _loop.NextAsync();
        _loop.Dispose();
        late.SetResult(new(true, "too-late"));
        Assert.IsFalse(await next.WaitAsync(TimeSpan.FromSeconds(5)));
        await _running!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(_loop.State.IsActive);
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        Assert.AreEqual(0, _clock.ActiveTimers);
        Assert.IsFalse(_loop.SetPaused(false));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task StopOrDispose_EndsRunningAndPausedBackgroundTasks(bool paused, bool dispose) {
        await StartAsync();
        if (paused) Assert.IsTrue(_loop.SetPaused(true));
        if (dispose) _loop.Dispose(); else _loop.Stop();
        await _running!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(0, _clock.ActiveTimers);
        Assert.IsFalse(_loop.State.IsActive);
        Assert.IsFalse(_loop.SetPaused(false));
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.AreEqual("first", _loop.State.WallpaperUid);
        _context.Verify(host => host.ApplyAsync(It.IsAny<Func<CancellationToken, Task<WallpaperPlayRequest?>>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private async Task StartAsync(bool initialSuccess = true) {
        var first = await _loop.GetWallpaperAsync();
        _loop.Initialize(_context.Object, new(initialSuccess, first.Data.WallpaperUid));
        _running = _loop.RunAsync();
        if (initialSuccess) await UntilAsync(() => _clock.ActiveTimers == 1);
    }

    private void UseSuccessfulApply() => _context.Setup(host => host.ApplyAsync(
        It.IsAny<Func<CancellationToken, Task<WallpaperPlayRequest?>>>(), It.IsAny<CancellationToken>()))
        .Returns(async (Func<CancellationToken, Task<WallpaperPlayRequest?>> prepare, CancellationToken token) => {
            var request = await prepare(token);
            return request.HasValue ? new WallpaperModeApplyResult(true, request.Value.Data.WallpaperUid) : (WallpaperModeApplyResult?)null;
        });

    private static async Task UntilAsync(Func<bool> condition) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(5, timeout.Token);
    }

    private readonly ManualTimeProvider _clock = new();
    private readonly Mock<IWallpaperPlayModeContext> _context = new();
    private Func<string, CancellationToken, Task<IWpPlayerData?>> _resolve = null!;
    private WpPlayerData[] _items = [];
    private LoopMode _loop = null!;
    private Task? _running;
    private string _root = string.Empty;
}
