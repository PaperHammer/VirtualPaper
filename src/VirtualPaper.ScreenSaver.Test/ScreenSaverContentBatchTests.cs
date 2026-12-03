using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.ScreenSaver.Runtime;

namespace VirtualPaper.ScreenSaver.Test;

[TestClass]
public class ScreenSaverContentBatchTests {
    [TestMethod]
    public async Task EmptyBatch_CannotPrepareOrStartPlayback() {
        var batch = new ScreenSaverContentBatch([], new());
        Assert.IsFalse(await batch.PrepareAsync(default));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => batch.ResumeAsync(default));
    }

    [TestMethod]
    public async Task LoadFailure_WaitsForOtherLoadsAndNeverStartsAPartialBatch() {
        var failed = new TestView();
        var healthy = new TestView();
        var batch = new ScreenSaverContentBatch([failed, healthy], new());
        var preparing = batch.PrepareAsync(default);
        var error = new IOException("Load failed.");
        failed.Load.SetException(error);
        Assert.AreEqual(1, failed.LoadCount);
        Assert.AreEqual(1, healthy.LoadCount);
        Assert.IsFalse(preparing.IsCompleted, "All started loads must settle before reporting a load failure.");
        healthy.Load.SetResult(true);
        Assert.AreSame(error, await Assert.ThrowsExactlyAsync<IOException>(() => preparing));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => batch.ResumeAsync(default));
        Assert.IsEmpty(failed.ResumePositions);
        Assert.IsEmpty(healthy.ResumePositions);
    }

    [TestMethod]
    public async Task PositionFailure_DoesNotResumeTheNewScreenOrReloadTheExistingScreen() {
        var data = new StartArgsWeb();
        var error = new IOException("Position unavailable.");
        var existing = new TestView { DisplayedData = data, IsPlaybackStarted = true, Position = Task.FromException<double>(error) };
        var added = new TestView();
        added.Load.SetResult(true);
        var batch = new ScreenSaverContentBatch([existing, added], data);
        Assert.IsTrue(await batch.PrepareAsync(default));
        Assert.AreSame(error, await Assert.ThrowsExactlyAsync<IOException>(() => batch.ResumeAsync(default)));
        Assert.AreEqual(0, existing.LoadCount);
        Assert.IsEmpty(existing.ResumePositions);
        Assert.IsEmpty(added.ResumePositions);
    }

    [TestMethod]
    public async Task ResumeFailure_WaitsForEveryStartedScreenBeforeReportingFailure() {
        var error = new IOException("Resume failed.");
        var failed = new TestView { Resume = Task.FromException(error) };
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthy = new TestView { Resume = completion.Task };
        failed.Load.SetResult(true);
        healthy.Load.SetResult(true);
        var batch = new ScreenSaverContentBatch([failed, healthy], new());
        Assert.IsTrue(await batch.PrepareAsync(default));
        var resuming = batch.ResumeAsync(default);
        try {
            Assert.HasCount(1, failed.ResumePositions);
            Assert.HasCount(1, healthy.ResumePositions);
            Assert.IsFalse(resuming.IsCompleted);
        }
        finally { completion.TrySetResult(); }
        Assert.AreSame(error, await Assert.ThrowsExactlyAsync<IOException>(() => resuming));
        Assert.IsTrue(healthy.IsPlaybackStarted);
    }

    [TestMethod]
    [DataRow("load")]
    [DataRow("position")]
    [DataRow("resume")]
    public async Task Cancellation_DoesNotWaitForAnUnresponsiveView(string stage) {
        var data = new StartArgsWeb();
        var existing = new TestView { DisplayedData = data, IsPlaybackStarted = true };
        var pending = new TestView { IgnoreLoadCancellation = true };
        var position = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (stage != "load") pending.Load.SetResult(true);
        if (stage == "position") existing.Position = position.Task;
        if (stage == "resume") pending.Resume = resume.Task;
        var batch = new ScreenSaverContentBatch([existing, pending], data);
        using var cancellation = new CancellationTokenSource();
        Task operation;
        if (stage == "load") operation = batch.PrepareAsync(cancellation.Token);
        else {
            Assert.IsTrue(await batch.PrepareAsync(cancellation.Token));
            operation = batch.ResumeAsync(cancellation.Token);
        }
        try {
            Assert.IsFalse(operation.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => operation.WaitAsync(TimeSpan.FromSeconds(5)));
            if (stage != "resume") Assert.IsEmpty(pending.ResumePositions);
        }
        finally {
            // 宿主已退出等待，模拟底层组件稍后才结束；不能留下本测试拥有的挂起任务
            pending.Load.TrySetResult(false);
            position.TrySetResult(0);
            resume.TrySetResult();
        }
    }

    private sealed class TestView : IScreenSaverContentView {
        public StartArgsWeb? DisplayedData { get; set; }
        public bool IsPlaybackStarted { get; set; }
        internal TaskCompletionSource<bool> Load { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool IgnoreLoadCancellation { get; init; }
        internal int LoadCount { get; private set; }
        internal Task<double> Position { get; set; } = Task.FromResult(0d);
        internal Task Resume { get; set; } = Task.CompletedTask;
        internal List<double> ResumePositions { get; } = [];

        public async Task<bool> ShowContentAsync(StartArgsWeb data, CancellationToken token) {
            LoadCount++;
            bool ready = await (IgnoreLoadCancellation ? Load.Task : Load.Task.WaitAsync(token));
            if (ready) DisplayedData = data;
            return ready;
        }
        public Task<double> GetVideoPositionAsync() => Position;
        public async Task ResumeAsync(double position) {
            ResumePositions.Add(position);
            await Resume;
            IsPlaybackStarted = true;
        }
    }
}
