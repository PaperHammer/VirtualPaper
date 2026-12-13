using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;
using VirtualPaper.Core.Test.Infrastructure;
using System.Collections.Concurrent;
using Moq;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class LoopModeRuntimeTests {
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task FailedAdvance_PublishesOneFinalState_WithAtMostOneError(bool scheduled, bool throws) {
        var failure = new IOException("Player update failed");
        var notifications = new ConcurrentQueue<(Exception? Error, WallpaperLoopState State)>();
        var notified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Setup(host => host.NotifyChanged(It.IsAny<Exception?>())).Callback<Exception?>(error => {
            notifications.Enqueue((error, _loop.State));
            notified.TrySetResult();
        });
        _context.Setup(host => host.ApplyNextCandidateAsync(It.IsAny<IWallpaperSelection>(), It.IsAny<CancellationToken>()))
            .Returns(async (IWallpaperSelection selection, CancellationToken token) => {
                if (await selection.PrepareAsync(token) == null) return null;
                if (throws) throw failure;
                return new WallpaperModeApplyResult(false, "surviving-player");
            });
        await StartAsync();
        if (scheduled) {
            _clock.Advance(TimeSpan.FromSeconds(10));
            await notified.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // 等待后台循环退出，确保失败分支的 finally 已经完成，避免漏算迟到通知
            _loop.Stop();
            await _running!.WaitAsync(TimeSpan.FromSeconds(5));
        }
        else Assert.IsFalse(await _loop.NextAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.HasCount(1, notifications);
        var notification = notifications.Single();
        Assert.IsTrue(notification.State.IsPaused);
        Assert.IsTrue(notification.State.HasError);
        Assert.AreEqual(throws ? "first" : "surviving-player", notification.State.WallpaperUid);
        if (throws) Assert.AreSame(failure, notification.Error);
        else Assert.IsNull(notification.Error);
        _context.Verify(host => host.NotifyChanged(It.IsAny<Exception?>()), Times.Once);
    }

    [TestMethod]
    public async Task FailureOutsideAdvance_StillPublishesOnePausedStateAndError() {
        var failure = new InvalidOperationException("Timer unavailable");
        using var loop = MockFactory.CreateLoopMode(new() { WallpaperUids = ["first"] },
            (_, _) => Task.FromResult<IWpPlayerData?>(_items[0]), new FailingTimerProvider(failure));
        var initial = await loop.GetWallpaperAsync();
        loop.Initialize(_context.Object, new(true, initial.Data.WallpaperUid));

        await loop.RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsTrue(loop.State.IsPaused);
        Assert.IsTrue(loop.State.HasError);
        Assert.AreEqual("first", loop.State.WallpaperUid);
        _context.Verify(host => host.NotifyChanged(failure), Times.Once);
        _context.Verify(host => host.NotifyChanged(It.IsAny<Exception?>()), Times.Once);
    }

    private sealed class FailingTimerProvider(Exception failure) : TimeProvider {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => throw failure;
    }
}
