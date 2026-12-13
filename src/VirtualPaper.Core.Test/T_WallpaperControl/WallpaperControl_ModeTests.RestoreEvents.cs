using System.Collections;
using System.Reflection;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Factories.Interfaces;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_ModeTests {
    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    [DataRow(WallpaperArrangement.Expand)]
    public async Task PlayerRestoreEvent_IsPublishedOncePerCurrentSession_IncludingSharedLayouts(WallpaperArrangement arrangement) {
        _arrangement = arrangement;
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        var context = ContextOf(loop);
        int notifications = 0;
        context.PlayerRestoreCompleted += (_, _) => notifications++;
        clock.Advance(TimeSpan.FromSeconds(4));
        await _sut.ResetWallpaperAsync();
        Assert.AreEqual(1, notifications, "复制布局的多个播放器属于同一个模式会话");
        var due = clock.GetUtcNow().AddSeconds(10);
        await UntilAsync(() => clock.ActiveTimers == 1 && clock.NextDue == due);
        Assert.AreEqual("first", loop.State.WallpaperUid);
        clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => loop.State.WallpaperUid == "second");
    }

    [TestMethod]
    public async Task PlayerRestoreEvent_RunsOutsideTheModeLock_AndOneFailingObserverDoesNotBlockOthers() {
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        var context = ContextOf(loop);
        var observed = new TaskCompletionSource<IWallpaperLoopMode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        context.PlayerRestoreCompleted += (_, _) => throw new InvalidOperationException("Observer failed");
        context.PlayerRestoreCompleted += (_, _) => {
            try {
                var lookup = Task.Run(() => _sut.GetPlayMode<IWallpaperLoopMode>(Display(0)));
                observed.TrySetResult(lookup.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
            }
            catch (Exception ex) { observed.TrySetException(ex); }
        };
        await _sut.ResetWallpaperAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreSame(loop, await observed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        var due = clock.GetUtcNow().AddSeconds(10);
        await UntilAsync(() => clock.ActiveTimers == 1 && clock.NextDue == due);
        clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(() => loop.State.WallpaperUid == "second");
    }

    [TestMethod]
    public async Task SessionClosedDuringRestore_DoesNotReceiveTheCompletionEvent() {
        var clock = new ManualTimeProvider();
        using var loop = await StartScheduledLoopAsync(clock);
        var context = ContextOf(loop);
        int notifications = 0;
        context.PlayerRestoreCompleted += (_, _) => notifications++;
        var data = _sut.Wallpapers.Single().Data;
        var player = TestDataBuilder.CreateWpPlayer(data, Display(0));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.Setup(item => item.ShowAsync(It.IsAny<CancellationToken>())).Returns(() => { entered.TrySetResult(); return release.Task; });
        _factory.Setup(factory => factory.CreatePlayer(data, Display(0), false)).Returns(player.Object);
        var restore = _sut.ResetWallpaperAsync();
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            _sut.CloseWallpaper(Display(0));
            release.SetResult(true);
            await restore.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(0, notifications);
            Assert.IsTrue(loop.StoppingToken.IsCancellationRequested);
            Assert.IsEmpty(_sut.Wallpapers);
            await UntilAsync(() => clock.ActiveTimers == 0);
        }
        finally { release.TrySetResult(true); await restore.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    private IWallpaperPlayModeContext ContextOf(IWallpaperPlayMode mode) {
        var sessions = (IEnumerable)typeof(WallpaperControl).GetField("_playModes", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_sut)!;
        var session = sessions.Cast<object>().Single(item => ReferenceEquals(mode,
            item.GetType().GetProperty("Mode", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(item)));
        return (IWallpaperPlayModeContext)session.GetType().GetProperty("Context", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
    }
}
