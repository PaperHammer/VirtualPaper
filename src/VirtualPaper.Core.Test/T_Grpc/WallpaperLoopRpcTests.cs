using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.GrpcServers;
using VirtualPaper.Models.Cores;
using MockFactory = VirtualPaper.Core.Test.Infrastructure.MockFactory;

namespace VirtualPaper.Core.Test.T_Grpc;

[TestClass]
public class WallpaperLoopRpcTests {
    [TestMethod]
    [DataRow(0, 300, false)]
    [DataRow(1, 1, false)]
    [DataRow(86400, 86400, false)]
    [DataRow(30, 30, true)]
    public async Task Start_ForwardsTheSelectedTargetIntervalAndCancellation_WithoutInventingSuccess(int seconds, int expected, bool random) {
        var monitors = MockFactory.CreateMonitorManager(2);
        var target = monitors.Object.Monitors[1];
        var control = new Mock<IWallpaperControl>(MockBehavior.Strict);
        using var cancellation = new CancellationTokenSource();
        var response = new Grpc_SetWallpaperResponse { IsFinished = false };
        control.Setup(item => item.SetWallpaperAsync(new WallpaperModeRequest.Loop("group", expected, random), target, cancellation.Token)).ReturnsAsync(response);
        var server = new WallpaperControlServer(control.Object, monitors.Object, MockFactory.CreateUserSettings().Object, MockFactory.CreateWallpaperLoopStore());
        Assert.AreSame(response, await server.StartWallpaperLoop(new() { GroupId = "group", MonitorId = target.DeviceId, IntervalSeconds = seconds, Random = random },
            new TestServerCallContext(cancellation.Token)));
        control.Verify(item => item.SetWallpaperAsync(new WallpaperModeRequest.Loop("group", expected, random), target, cancellation.Token), Times.Once);
        control.VerifyNoOtherCalls();
    }

    [TestMethod]
    [DataRow("", 10)]
    [DataRow(" ", 10)]
    [DataRow("group", -1)]
    [DataRow("group", 86401)]
    public async Task InvalidStart_DoesNotReachTheModeFactory(string group, int seconds) {
        var control = new Mock<IWallpaperControl>(MockBehavior.Strict);
        var server = new WallpaperControlServer(control.Object, MockFactory.CreateMonitorManager().Object, MockFactory.CreateUserSettings().Object, MockFactory.CreateWallpaperLoopStore());
        var error = await Assert.ThrowsExactlyAsync<RpcException>(() => server.StartWallpaperLoop(new() {
            GroupId = group, MonitorId = "unused", IntervalSeconds = seconds
        }, new TestServerCallContext(CancellationToken.None)));
        Assert.AreEqual(StatusCode.InvalidArgument, error.StatusCode);
        control.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task ActiveCommands_AreOwnedByTheCurrentMode_AndStatePreservesEveryField() {
        var monitors = MockFactory.CreateMonitorManager();
        var target = monitors.Object.PrimaryMonitor;
        var loop = new Mock<IWallpaperLoopMode>(MockBehavior.Strict);
        var state = new WallpaperLoopState { IsActive = true, GroupId = "group", IsPaused = true,
            HasError = true, IntervalSeconds = 86400, WallpaperUid = "current", IsRandom = true, CanGoPrevious = true, IsPolicyPaused = true };
        loop.SetupGet(mode => mode.State).Returns(state);
        using var cancellation = new CancellationTokenSource();
        loop.Setup(mode => mode.NextAsync(cancellation.Token)).ReturnsAsync(true);
        loop.Setup(mode => mode.PreviousAsync(cancellation.Token)).ReturnsAsync(true);
        loop.Setup(mode => mode.SetRandomAsync(false, cancellation.Token)).ReturnsAsync(true);
        loop.Setup(mode => mode.StopLoopAsync(cancellation.Token)).ReturnsAsync(false);
        loop.Setup(mode => mode.SetPaused(false)).Returns(true);
        var control = new Mock<IWallpaperControl>(MockBehavior.Strict);
        control.Setup(item => item.GetPlayMode<IWallpaperLoopMode>(target)).Returns(loop.Object);
        var server = new WallpaperControlServer(control.Object, monitors.Object, MockFactory.CreateUserSettings().Object, MockFactory.CreateWallpaperLoopStore());
        var context = new TestServerCallContext(cancellation.Token);

        Assert.IsTrue((await server.NextWallpaperLoop(new() { MonitorId = target.DeviceId }, context)).IsFinished);
        Assert.IsTrue((await server.PreviousWallpaperLoop(new() { MonitorId = target.DeviceId }, context)).IsFinished);
        Assert.IsTrue((await server.SetWallpaperLoopRandom(new() { MonitorId = target.DeviceId, Enabled = false }, context)).IsFinished);
        Assert.IsFalse((await server.StopWallpaperLoop(new() { MonitorId = target.DeviceId }, context)).IsFinished);
        Assert.IsTrue((await server.SetWallpaperLoopPaused(new() { MonitorId = target.DeviceId, Paused = false }, context)).IsFinished);
        var actual = await server.GetWallpaperLoopState(new() { MonitorId = target.DeviceId }, context);
        Assert.AreEqual(state, DataAssistor.DataAssist.GrpcToLoopState(actual));
        loop.VerifyGet(mode => mode.State, Times.Once);
        loop.Verify(mode => mode.NextAsync(cancellation.Token), Times.Once);
        loop.Verify(mode => mode.PreviousAsync(cancellation.Token), Times.Once);
        loop.Verify(mode => mode.SetRandomAsync(false, cancellation.Token), Times.Once);
        loop.Verify(mode => mode.StopLoopAsync(cancellation.Token), Times.Once);
        loop.Verify(mode => mode.SetPaused(false), Times.Once);
        loop.VerifyNoOtherCalls();
        control.Verify(item => item.GetPlayMode<IWallpaperLoopMode>(target), Times.Exactly(6));
        control.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task InactiveTarget_ReturnsInactiveAndRejectsCommands_WithoutStartingPlayback() {
        var monitors = MockFactory.CreateMonitorManager();
        var target = monitors.Object.PrimaryMonitor;
        var control = new Mock<IWallpaperControl>(MockBehavior.Strict);
        control.Setup(item => item.GetPlayMode<IWallpaperLoopMode>(target)).Returns((IWallpaperLoopMode?)null);
        var server = new WallpaperControlServer(control.Object, monitors.Object, MockFactory.CreateUserSettings().Object, MockFactory.CreateWallpaperLoopStore());
        var context = new TestServerCallContext(CancellationToken.None);
        Assert.IsFalse((await server.NextWallpaperLoop(new() { MonitorId = target.DeviceId }, context)).IsFinished);
        Assert.IsFalse((await server.PreviousWallpaperLoop(new() { MonitorId = target.DeviceId }, context)).IsFinished);
        Assert.IsFalse((await server.SetWallpaperLoopRandom(new() { MonitorId = target.DeviceId, Enabled = true }, context)).IsFinished);
        Assert.IsFalse((await server.StopWallpaperLoop(new() { MonitorId = target.DeviceId }, context)).IsFinished);
        Assert.IsFalse((await server.SetWallpaperLoopPaused(new() { MonitorId = target.DeviceId, Paused = true }, context)).IsFinished);
        var state = await server.GetWallpaperLoopState(new() { MonitorId = target.DeviceId }, context);
        Assert.AreEqual(new WallpaperLoopState(), DataAssistor.DataAssist.GrpcToLoopState(state));
        control.Verify(item => item.GetPlayMode<IWallpaperLoopMode>(target), Times.Exactly(6));
        control.VerifyNoOtherCalls();
    }

    [TestMethod]
    [DataRow("next")]
    [DataRow("previous")]
    [DataRow("random")]
    [DataRow("pause")]
    [DataRow("stop")]
    [DataRow("state")]
    public async Task MissingTarget_IsNotRedirectedToThePrimaryDisplay(string command) {
        var control = new Mock<IWallpaperControl>(MockBehavior.Strict);
        var server = new WallpaperControlServer(control.Object, MockFactory.CreateMonitorManager().Object, MockFactory.CreateUserSettings().Object, MockFactory.CreateWallpaperLoopStore());
        var context = new TestServerCallContext(CancellationToken.None);
        var error = await Assert.ThrowsExactlyAsync<RpcException>(async () => {
            switch (command) {
                case "next": await server.NextWallpaperLoop(new() { MonitorId = "missing" }, context); break;
                case "previous": await server.PreviousWallpaperLoop(new() { MonitorId = "missing" }, context); break;
                case "random": await server.SetWallpaperLoopRandom(new() { MonitorId = "missing", Enabled = true }, context); break;
                case "pause": await server.SetWallpaperLoopPaused(new() { MonitorId = "missing", Paused = true }, context); break;
                case "stop": await server.StopWallpaperLoop(new() { MonitorId = "missing" }, context); break;
                case "state": await server.GetWallpaperLoopState(new() { MonitorId = "missing" }, context); break;
            }
        });
        Assert.AreEqual(StatusCode.NotFound, error.StatusCode);
        control.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task FailedStreamWrite_UnsubscribesTheHandler_AndDoesNotRetainTheClient() {
        var control = new Mock<IWallpaperControl>();
        var server = new WallpaperControlServer(control.Object, MockFactory.CreateMonitorManager().Object, MockFactory.CreateUserSettings().Object, MockFactory.CreateWallpaperLoopStore());
        var writer = new FailingStreamWriter<Empty>(0);
        await Assert.ThrowsExactlyAsync<IOException>(() => server.SubscribePlayModeChanged(new(), writer, new TestServerCallContext(CancellationToken.None)));
        control.VerifyRemove(item => item.PlayModeChanged -= It.IsAny<EventHandler>(), Times.Once);
        control.Raise(item => item.PlayModeChanged += null, EventArgs.Empty);
        Assert.AreEqual(1, writer.WriteAttempts);
    }

    [TestMethod]
    public async Task SlowSubscriber_CoalescesStateInvalidations_WithoutBlockingTheProducer() {
        var control = new Mock<IWallpaperControl>();
        var server = new WallpaperControlServer(control.Object, MockFactory.CreateMonitorManager().Object, MockFactory.CreateUserSettings().Object, MockFactory.CreateWallpaperLoopStore());
        using var cancellation = new CancellationTokenSource();
        var writer = new BlockedFirstWriter();
        var subscribed = server.SubscribePlayModeChanged(new(), writer, new TestServerCallContext(cancellation.Token));
        try {
            await writer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (int i = 0; i < 1000; i++) control.Raise(item => item.PlayModeChanged += null, EventArgs.Empty);
            Assert.AreEqual(1, writer.Writes);
            writer.Release.TrySetResult();
            await writer.Second.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(2, writer.Writes, "状态通知只需保留一次最新失效信号，不应排队回放每个事件");
        }
        finally { writer.Release.TrySetResult(); cancellation.Cancel(); await subscribed.WaitAsync(TimeSpan.FromSeconds(5)); }
        control.VerifyRemove(item => item.PlayModeChanged -= It.IsAny<EventHandler>(), Times.Once);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task GroupNotificationOrUiConnection_RefreshesTheSharedStoreWithoutChangingPlayback(bool connecting, bool corrupt) {
        string root = Path.Combine(Path.GetTempPath(), "VirtualPaper.LoopNotify", Guid.NewGuid().ToString("N"));
        try {
            string path = Path.Combine(root, "groups.json");
            var store = new WallpaperLoopStore(path);
            var original = new WallpaperLoopGroup { Name = "Original", WallpaperUids = ["first"] };
            await store.SaveAsync([original]);
            var cached = await store.GetGroupAsync(original.Id);
            await new WallpaperLoopStore(path).SaveAsync([original with { Name = "Changed", WallpaperUids = ["second"] }]);
            Assert.AreSame(cached, await store.GetGroupAsync(original.Id));
            string valid = await File.ReadAllTextAsync(path);
            if (corrupt) await File.WriteAllTextAsync(path, "{");
            var control = new Mock<IWallpaperControl>();
            var server = new WallpaperControlServer(control.Object, MockFactory.CreateMonitorManager().Object,
                MockFactory.CreateUserSettings().Object, store);
            if (connecting) {
                using var cancellation = new CancellationTokenSource();
                var writer = new BlockedFirstWriter();
                var subscription = server.SubscribePlayModeChanged(new(), writer, new TestServerCallContext(cancellation.Token));
                try {
                    await writer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    if (corrupt) {
                        await File.WriteAllTextAsync(path, valid);
                        await server.RefreshWallpaperLoopGroups(new(), new TestServerCallContext(CancellationToken.None));
                    }
                }
                finally {
                    writer.Release.TrySetResult(); cancellation.Cancel();
                    await subscription.WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
            else await server.RefreshWallpaperLoopGroups(new(), new TestServerCallContext(CancellationToken.None));
            var updated = await store.GetGroupAsync(original.Id);
            Assert.AreNotSame(cached, updated);
            Assert.AreEqual("Changed", updated!.Name);
            CollectionAssert.AreEqual(new[] { "second" }, updated.WallpaperUids);
            if (connecting) {
                control.VerifyAdd(item => item.PlayModeChanged += It.IsAny<EventHandler>(), Times.Once);
                control.VerifyRemove(item => item.PlayModeChanged -= It.IsAny<EventHandler>(), Times.Once);
            }
            control.VerifyNoOtherCalls();
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private sealed class BlockedFirstWriter : IServerStreamWriter<Empty> {
        public WriteOptions? WriteOptions { get; set; }
        public int Writes;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Second { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task WriteAsync(Empty message) {
            if (Interlocked.Increment(ref Writes) == 1) { Entered.TrySetResult(); return Release.Task; }
            Second.TrySetResult();
            return Task.CompletedTask;
        }
    }
}
