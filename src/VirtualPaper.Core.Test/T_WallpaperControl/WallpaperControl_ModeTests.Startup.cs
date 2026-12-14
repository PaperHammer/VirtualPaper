using Moq;
using VirtualPaper.Common;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Utils;
using System.Text.Json;
using VirtualPaper.Models.Cores;

namespace VirtualPaper.Core.Test.T_WallpaperControl;

public partial class WallpaperControl_ModeTests {
    [TestMethod]
    [DataRow(WallpaperArrangement.Per, true)]
    [DataRow(WallpaperArrangement.Duplicate, true)]
    [DataRow(WallpaperArrangement.Duplicate, false)]
    public async Task ParallelStartup_StartsAllDisplaysBeforeWaiting_AndWritesOnlyChangedLayouts(WallpaperArrangement arrangement, bool reset) {
        _arrangement = arrangement;
        if (reset) {
            await ApplyAsync("first", 0);
            if (arrangement == WallpaperArrangement.Per) await ApplyAsync("second", 1);
        }
        string before = CaptureSavedLayout();
        _settings.Invocations.Clear();
        int changed = 0;
        _sut.WallpaperChanged += (_, _) => changed++;
        var pending = BlockNextStarts();
        Task operation = reset ? _sut.ResetWallpaperAsync() : _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(Data("new-duplicate")), Display(0));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try {
            // The second display must start while the first display is still blocked.
            await pending.AllStarted.Task.WaitAsync(timeout.Token);
            Assert.IsEmpty(_sut.Wallpapers);
            _settings.Verify(service => service.Save<List<IWallpaperLayout>>(), Times.Never);
            Assert.AreEqual(0, changed);

            pending.Completions[0].SetResult(true);
            Assert.IsFalse(operation.IsCompleted);
            pending.Completions[1].SetResult(true);
            await operation.WaitAsync(timeout.Token);

            Assert.HasCount(2, _sut.Wallpapers);
            _settings.Verify(service => service.Save<List<IWallpaperLayout>>(), reset ? Times.Never() : Times.Once());
            if (reset) Assert.AreEqual(before, CaptureSavedLayout(), "Rebuilding the same players must retain the complete committed layout.");
            Assert.AreEqual(1, changed);
            CollectionAssert.AreEqual(new[] { Display(0).DeviceId, Display(1).DeviceId },
                _settings.Object.WallpaperLayouts.Select(layout => layout.MonitorDeviceId).ToArray());
            Assert.HasCount(arrangement == WallpaperArrangement.Per ? 2 : 1, Modes());
            foreach (var player in pending.Players) player.Verify(item => item.Close(), Times.Never);
        }
        finally {
            foreach (var completion in pending.Completions) completion.TrySetResult(true);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await operation.WaitAsync(cleanup.Token);
        }
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per, 0, false)]
    [DataRow(WallpaperArrangement.Per, 1, false)]
    [DataRow(WallpaperArrangement.Per, 0, true)]
    [DataRow(WallpaperArrangement.Per, 1, true)]
    [DataRow(WallpaperArrangement.Duplicate, 0, false)]
    [DataRow(WallpaperArrangement.Duplicate, 1, false)]
    [DataRow(WallpaperArrangement.Duplicate, 0, true)]
    [DataRow(WallpaperArrangement.Duplicate, 1, true)]
    public async Task ParallelReset_OneDisplayFails_OtherDisplayIsRegisteredAndSaved(
        WallpaperArrangement arrangement, int failedIndex, bool throws) {
        _arrangement = arrangement;
        await ApplyAsync("first", 0);
        if (arrangement == WallpaperArrangement.Per) await ApplyAsync("second", 1);
        _settings.Invocations.Clear();
        var pending = BlockNextStarts();
        var resetting = _sut.ResetWallpaperAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try {
            await pending.AllStarted.Task.WaitAsync(timeout.Token);
            if (throws) pending.Completions[failedIndex].SetException(new IOException("Display startup failed"));
            else pending.Completions[failedIndex].SetResult(false);
            pending.Completions[1 - failedIndex].SetResult(true);
            await resetting.WaitAsync(timeout.Token);

            Assert.AreSame(pending.Players[1 - failedIndex].Object, _sut.Wallpapers.Single());
            pending.Players[failedIndex].Verify(player => player.Close(), Times.Once);
            pending.Players[1 - failedIndex].Verify(player => player.Close(), Times.Never);
            _settings.Verify(service => service.Save<List<IWallpaperLayout>>(), Times.Once);
            Assert.AreEqual(Display(1 - failedIndex).DeviceId, _settings.Object.WallpaperLayouts.Single().MonitorDeviceId);
            Assert.HasCount(1, Modes());
            Assert.AreEqual(arrangement == WallpaperArrangement.Per ? null : PlaybackMode.Normal,
                _sut.GetPlayMode(Display(failedIndex)));
        }
        finally {
            foreach (var completion in pending.Completions) completion.TrySetResult(true);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await resetting.WaitAsync(cleanup.Token);
        }
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per, false)]
    [DataRow(WallpaperArrangement.Duplicate, false)]
    [DataRow(WallpaperArrangement.Per, true)]
    [DataRow(WallpaperArrangement.Duplicate, true)]
    public async Task ParallelReset_CloseWhileStarting_DoesNotRegisterCancelledTargets(WallpaperArrangement arrangement, bool closeAll) {
        _arrangement = arrangement;
        await ApplyAsync("first", 0);
        if (arrangement == WallpaperArrangement.Per) await ApplyAsync("second", 1);
        var pending = BlockNextStarts();
        var resetting = _sut.ResetWallpaperAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try {
            await pending.AllStarted.Task.WaitAsync(timeout.Token);
            if (closeAll) _sut.CloseAllWallpapers(); else _sut.CloseWallpaper(Display(0));
            foreach (var completion in pending.Completions) completion.SetResult(true);
            await resetting.WaitAsync(timeout.Token);

            bool keepSecond = !closeAll && arrangement == WallpaperArrangement.Per;
            Assert.HasCount(keepSecond ? 1 : 0, _sut.Wallpapers);
            Assert.HasCount(keepSecond ? 1 : 0, Modes());
            Assert.IsNull(_sut.GetPlayMode(Display(0)));
            if (keepSecond) Assert.AreSame(pending.Players[1].Object, _sut.Wallpapers.Single());
            pending.Players[0].Verify(player => player.Close(), Times.Once);
            pending.Players[1].Verify(player => player.Close(), keepSecond ? Times.Never : Times.Once);
        }
        finally {
            foreach (var completion in pending.Completions) completion.TrySetResult(true);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await resetting.WaitAsync(cleanup.Token);
        }
    }

    [TestMethod]
    public async Task ParallelReset_PlayerExitsBeforeCommit_IsClosedWithoutRegistration() {
        await ApplyAsync("first", 0);
        await ApplyAsync("second", 1);
        var pending = BlockNextStarts();
        var resetting = _sut.ResetWallpaperAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try {
            await pending.AllStarted.Task.WaitAsync(timeout.Token);
            pending.Players[0].SetupGet(player => player.IsExited).Returns(true);
            foreach (var completion in pending.Completions) completion.SetResult(true);
            await resetting.WaitAsync(timeout.Token);

            Assert.AreSame(pending.Players[1].Object, _sut.Wallpapers.Single());
            Assert.IsNull(pending.Players[0].Object.Closing);
            pending.Players[0].Verify(player => player.Close(), Times.Once);
            Assert.IsNull(_sut.GetPlayMode(Display(0)));
            Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(1)));
        }
        finally {
            foreach (var completion in pending.Completions) completion.TrySetResult(true);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await resetting.WaitAsync(cleanup.Token);
        }
    }

    [TestMethod]
    public async Task ParallelReset_ThumbnailUpdateThrows_StillRegistersAndPreservesBothLayouts() {
        await ApplyAsync("first", 0);
        await ApplyAsync("second", 1);
        string before = CaptureSavedLayout();
        _settings.Invocations.Clear();
        _monitors.Setup(manager => manager.UpdateTargetMonitorThu(0, It.IsAny<string>()))
            .Throws(new IOException("Thumbnail notification failed"));
        Exception? error = null;
        _sut.WallpaperError += (_, exception) => error = exception;
        var pending = BlockNextStarts();
        var resetting = _sut.ResetWallpaperAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try {
            await pending.AllStarted.Task.WaitAsync(timeout.Token);
            foreach (var completion in pending.Completions) completion.SetResult(true);
            await resetting.WaitAsync(timeout.Token);

            Assert.IsInstanceOfType<IOException>(error);
            CollectionAssert.AreEqual(pending.Players.Select(player => player.Object).ToArray(), _sut.Wallpapers.ToArray());
            Assert.HasCount(2, Modes());
            Assert.HasCount(2, _settings.Object.WallpaperLayouts);
            _settings.Verify(service => service.Save<List<IWallpaperLayout>>(), Times.Never);
            Assert.AreEqual(before, CaptureSavedLayout());
            foreach (var player in pending.Players) player.Verify(item => item.Close(), Times.Never);
        }
        finally {
            foreach (var completion in pending.Completions) completion.TrySetResult(true);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await resetting.WaitAsync(cleanup.Token);
        }
    }

    [TestMethod]
    [DataRow("validation")]
    [DataRow("arrangement")]
    public async Task Reset_PreparationThrows_ReportsOnceAndStillRestoresOtherDisplay(string phase) {
        await ApplyAsync("first", 0);
        await ApplyAsync("second", 1);
        var first = _players[0].Object.Data;
        var second = _players[1].Object.Data;
        var failure = Mock.Get(first);
        if (phase == "validation") failure.SetupGet(data => data.RType).Returns(RuntimeType.RUnknown);
        else failure.SetupSet(data => data.Arrangement = WallpaperArrangement.Per).Throws(new IOException("Layout assignment failed"));
        _settings.Invocations.Clear();
        _factory.Invocations.Clear();
        var errors = new List<Exception>();
        _sut.WallpaperError += (_, error) => errors.Add(error);

        await _sut.ResetWallpaperAsync();

        Assert.HasCount(1, errors);
        Assert.AreEqual(phase == "validation" ? "rtype error" : "Layout assignment failed", errors[0].Message);
        _factory.Verify(factory => factory.CreatePlayer(first, It.IsAny<IMonitor>(), false), Times.Never);
        _factory.Verify(factory => factory.CreatePlayer(second, Display(1), false), Times.Once);
        Assert.AreSame(second, _sut.Wallpapers.Single().Data);
        Assert.HasCount(1, Modes());
        Assert.IsNull(_sut.GetPlayMode(Display(0)));
        Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(Display(1)));
        Assert.AreEqual(Display(1).DeviceId, _settings.Object.WallpaperLayouts.Single().MonitorDeviceId);
        _settings.Verify(service => service.Save<List<IWallpaperLayout>>(), Times.Once);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per, false)]
    [DataRow(WallpaperArrangement.Per, true)]
    [DataRow(WallpaperArrangement.Duplicate, false)]
    [DataRow(WallpaperArrangement.Duplicate, true)]
    [DataRow(WallpaperArrangement.Expand, false)]
    [DataRow(WallpaperArrangement.Expand, true)]
    public async Task CloseDuringJobRegistration_DoesNotPublishALatePlayer(WallpaperArrangement arrangement, bool closeAll) {
        _arrangement = arrangement;
        if (arrangement == WallpaperArrangement.Per && !closeAll) await ApplyAsync("unaffected", 1);
        var unaffected = _sut.Wallpapers.ToArray();
        int previousPlayers = _players.Count;
        _jobs.Setup(jobs => jobs.AddProcess(It.IsAny<int>(), PluginName.PlayerWeb)).Callback(() => {
            if (closeAll) _sut.CloseAllWallpapers();
            else _sut.CloseWallpaper(Display(0));
        }).Returns(true);

        var response = await _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(Data("cancelled")), Display(0));

        Assert.IsFalse(response.IsFinished);
        CollectionAssert.AreEqual(unaffected, _sut.Wallpapers.ToArray());
        Assert.IsNull(_sut.GetPlayMode(Display(0)));
        foreach (var player in _players.Skip(previousPlayers)) player.Verify(item => item.Close(), Times.Once);
        foreach (var player in unaffected) Mock.Get(player).Verify(item => item.Close(), Times.Never);
        _jobs.Verify(jobs => jobs.StopPlugin(It.IsAny<int>()), Times.Once);
        Assert.IsFalse(_settings.Object.WallpaperLayouts.Any(layout => layout.MonitorDeviceId == Display(0).DeviceId));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CloseAfterRegistrationCancellationCheck_WaitsForPublicationBeforeClosing(bool closeAll) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var release = new ManualResetEventSlim();
        var publishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int registeredWithJob = 0, blocked = 0;
        _factory.Setup(factory => factory.CreatePlayer(It.IsAny<IWpPlayerData>(), It.IsAny<IMonitor>(), false))
            .Returns((IWpPlayerData data, IMonitor monitor, bool _) => {
                var player = TestDataBuilder.CreateWpPlayer(data, monitor);
                player.SetupGet(item => item.IsExited).Returns(() => {
                    if (Volatile.Read(ref registeredWithJob) != 0 && Interlocked.Exchange(ref blocked, 1) == 0) {
                        // 暂停在锁内的取消检查之后，让关闭操作先撤销模式
                        publishing.TrySetResult();
                        release.Wait(timeout.Token);
                    }
                    return false;
                });
                _players.Add(player);
                return player.Object;
            });
        _jobs.Setup(jobs => jobs.AddProcess(It.IsAny<int>(), PluginName.PlayerWeb))
            .Callback(() => Volatile.Write(ref registeredWithJob, 1)).Returns(true);
        var applying = Task.Run(() => _sut.SetWallpaperAsync(new WallpaperModeRequest.Normal(Data("late")), Display(0)));
        Task? closing = null;
        bool returnedBeforePublication = false;
        try {
            await publishing.Task.WaitAsync(timeout.Token);
            using var registration = Modes().Single().StoppingToken.Register(() => cancelled.TrySetResult());
            closing = Task.Run(() => {
                if (closeAll) _sut.CloseAllWallpapers();
                else _sut.CloseWallpaper(Display(0));
            });
            await cancelled.Task.WaitAsync(timeout.Token);
            // 旧实现会直接返回并漏掉稍后发布的播放器；新实现应等待登记临界区退出
            returnedBeforePublication = await Task.WhenAny(closing, Task.Delay(200, timeout.Token)) == closing;
        }
        finally {
            release.Set();
            await applying.WaitAsync(timeout.Token);
            if (closing != null) await closing.WaitAsync(timeout.Token);
        }
        Assert.IsFalse(returnedBeforePublication);
        Assert.IsEmpty(_sut.Wallpapers);
        Assert.IsNull(_sut.GetPlayMode(Display(0)));
        Assert.IsEmpty(_settings.Object.WallpaperLayouts);
        _players.Single().Verify(player => player.Close(), Times.Once);
        _jobs.Verify(jobs => jobs.StopPlugin(It.IsAny<int>()), Times.Once);
    }

    [TestMethod]
    public async Task PlayerSnapshots_AreStableAndOnlyPublishedWhenMembershipChanges() {
        await ApplyAsync("first", 0);
        var snapshot = _sut.Wallpapers;
        Assert.AreSame(snapshot, _sut.Wallpapers);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IWpPlayer>)snapshot).Clear());

        _sut.CloseAllWallpapers();

        Assert.HasCount(1, snapshot);
        Assert.IsEmpty(_sut.Wallpapers);
        Assert.AreNotSame(snapshot, _sut.Wallpapers);
    }

    private string CaptureSavedLayout() => JsonSerializer.Serialize(_settings.Object.WallpaperLayouts,
        WallpaperLayoutContext.Default.ListIWallpaperLayout);

    [TestMethod]
    [DataRow(WallpaperArrangement.Per, 0)]
    [DataRow(WallpaperArrangement.Per, 1)]
    [DataRow(WallpaperArrangement.Duplicate, 0)]
    [DataRow(WallpaperArrangement.Duplicate, 1)]
    public async Task ParallelReset_RegistrationThrows_ClosesFailedPlayerAndSavesHealthyDisplay(
        WallpaperArrangement arrangement, int failedIndex) {
        _arrangement = arrangement;
        await ApplyAsync("first", 0);
        if (arrangement == WallpaperArrangement.Per) await ApplyAsync("second", 1);
        _settings.Invocations.Clear();
        int registration = 0;
        _jobs.Setup(jobs => jobs.AddProcess(It.IsAny<int>(), PluginName.PlayerWeb)).Callback(() => {
            if (registration++ == failedIndex) throw new IOException("Job registration failed");
        });
        var replacements = new List<Mock<IWpPlayer>>();
        _factory.Setup(factory => factory.CreatePlayer(It.IsAny<IWpPlayerData>(), It.IsAny<IMonitor>(), false))
            .Returns((IWpPlayerData data, IMonitor monitor, bool _) => {
                var player = TestDataBuilder.CreateWpPlayer(data, monitor);
                replacements.Add(player);
                _players.Add(player);
                return player.Object;
            });
        var errors = new List<Exception>();
        _sut.WallpaperError += (_, error) => errors.Add(error);

        await _sut.ResetWallpaperAsync();

        Assert.HasCount(1, errors);
        Assert.AreEqual("Job registration failed", errors[0].Message);
        Assert.AreSame(replacements[1 - failedIndex].Object, _sut.Wallpapers.Single());
        Assert.IsNull(replacements[failedIndex].Object.Closing);
        replacements[failedIndex].Verify(player => player.Close(), Times.Once);
        replacements[1 - failedIndex].Verify(player => player.Close(), Times.Never);
        Assert.HasCount(1, Modes());
        Assert.AreEqual(Display(1 - failedIndex).DeviceId, _settings.Object.WallpaperLayouts.Single().MonitorDeviceId);
        _settings.Verify(service => service.Save<List<IWallpaperLayout>>(), Times.Once);
    }

    [TestMethod]
    [DataRow(WallpaperArrangement.Per)]
    [DataRow(WallpaperArrangement.Duplicate)]
    public async Task ParallelReset_DisplayRemovedWhileStarting_DoesNotRegisterItsLatePlayer(WallpaperArrangement arrangement) {
        _arrangement = arrangement;
        await ApplyAsync("first", 0);
        if (arrangement == WallpaperArrangement.Per) await ApplyAsync("second", 1);
        var removed = Display(0);
        var remaining = Display(1);
        var pending = BlockNextStarts();
        var resetting = _sut.ResetWallpaperAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try {
            await pending.AllStarted.Task.WaitAsync(timeout.Token);
            _monitors.Object.Monitors.RemoveAt(0);
            foreach (var completion in pending.Completions) completion.SetResult(true);
            await resetting.WaitAsync(timeout.Token);

            Assert.AreSame(pending.Players[1].Object, _sut.Wallpapers.Single());
            pending.Players[0].Verify(player => player.Close(), Times.Once);
            pending.Players[1].Verify(player => player.Close(), Times.Never);
            Assert.IsNull(_sut.GetPlayMode(removed));
            Assert.AreEqual(PlaybackMode.Normal, _sut.GetPlayMode(remaining));
            Assert.HasCount(1, Modes());
            if (arrangement == WallpaperArrangement.Per) {
                // 断开的屏幕不登记播放器，但需保留其普通模式记录供重连恢复
                Assert.HasCount(2, _settings.Object.WallpaperLayouts);
                Assert.IsTrue(_settings.Object.WallpaperLayouts.Any(layout => layout.MonitorDeviceId == removed.DeviceId));
            }
            else Assert.HasCount(1, _settings.Object.WallpaperLayouts);
            Assert.IsTrue(_settings.Object.WallpaperLayouts.Any(layout => layout.MonitorDeviceId == remaining.DeviceId));
        }
        finally {
            foreach (var completion in pending.Completions) completion.TrySetResult(true);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await resetting.WaitAsync(cleanup.Token);
        }
    }

    private (TaskCompletionSource AllStarted, TaskCompletionSource<bool>[] Completions, List<Mock<IWpPlayer>> Players) BlockNextStarts() {
        var allStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completions = Enumerable.Range(0, 2)
            .Select(_ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var players = new List<Mock<IWpPlayer>>();
        int started = 0;
        _factory.Setup(factory => factory.CreatePlayer(It.IsAny<IWpPlayerData>(), It.IsAny<IMonitor>(), false))
            .Returns((IWpPlayerData data, IMonitor monitor, bool _) => {
                int index = _monitors.Object.Monitors.FindIndex(display => display.DeviceId == monitor.DeviceId);
                var player = TestDataBuilder.CreateWpPlayer(data, monitor);
                player.Setup(item => item.ShowAsync(It.IsAny<CancellationToken>())).Returns(() => {
                    if (Interlocked.Increment(ref started) == completions.Length) allStarted.TrySetResult();
                    return completions[index].Task;
                });
                players.Add(player);
                _players.Add(player);
                return player.Object;
            });
        return (allStarted, completions, players);
    }
}
