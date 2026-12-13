using System.Reflection;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using GrpcDotNetNamedPipes;
using VirtualPaper.Grpc.Client;
using VirtualPaper.Grpc.Service.Commands;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Grpc.Service.MonitorManager;
using VirtualPaper.Grpc.Service.Update;
using VirtualPaper.Grpc.Service.WallpaperControl;

namespace VirtualPaper.Core.Test.T_Grpc;

[TestClass]
[DoNotParallelize]
public class GrpcClientLifecycleTests {
    [TestMethod]
    [DataRow("wallpaper")]
    [DataRow("monitor")]
    [DataRow("monitor-property")]
    [DataRow("commands")]
    [DataRow("updater")]
    public async Task DisposeDuringNotification_KeepsTheSemaphoreUntilItsOwnerFinishes(string kind) {
        using var fixture = new ClientFixture(kind);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.OnNotification(() => {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("The test did not release its notification handler.");
        });
        try {
            fixture.Probe.Deliver.TrySetResult();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Run(fixture.Client.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(fixture.Semaphore.Wait(0), "The handler must still own a live semaphore after client disposal.");
            Assert.IsFalse(fixture.Completion.IsCompleted, "Disposal must not pretend the blocked subscriber has already exited.");
        }
        finally {
            release.Set();
            fixture.Client.Dispose();
            await fixture.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        }
        await AssertSemaphoreDisposedAsync(fixture.Semaphore);
    }

    [TestMethod]
    [DataRow("wallpaper")]
    [DataRow("monitor")]
    [DataRow("commands")]
    [DataRow("updater")]
    public async Task ImmediateDispose_CancelsEverySubscription_WithoutFaultingItsStartup(string kind) {
        using var fixture = new ClientFixture(kind);
        fixture.Client.Dispose();
        fixture.Client.Dispose();
        await fixture.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(fixture.Completion.IsCompletedSuccessfully);
        await AssertSemaphoreDisposedAsync(fixture.Semaphore);
    }

    [TestMethod]
    [DataRow("wallpaper")]
    [DataRow("monitor")]
    [DataRow("commands")]
    [DataRow("updater")]
    public async Task DisposeWhileWaitingForMessages_EndsEveryServerSubscription(string kind) {
        using var fixture = new ClientFixture(kind);
        await fixture.Probe.AllStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Run(fixture.Client.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        // 本地退出之外，RPC Dispose 还必须通知服务端解除每一条订阅
        await fixture.Probe.AllCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(fixture.Completion.IsCompletedSuccessfully);
        await AssertSemaphoreDisposedAsync(fixture.Semaphore);
    }

    [TestMethod]
    [DataRow("wallpaper")]
    [DataRow("monitor")]
    [DataRow("monitor-property")]
    [DataRow("commands")]
    [DataRow("updater")]
    public async Task DisposeFromNotification_EndsSubscriptionsAfterTheHandlerReleasesItsSemaphore(string kind) {
        using var fixture = new ClientFixture(kind);
        await fixture.Probe.AllStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        int notifications = 0;
        fixture.OnNotification(() => {
            Interlocked.Increment(ref notifications);
            fixture.Client.Dispose();
        });
        fixture.Probe.Deliver.TrySetResult();
        await fixture.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Probe.AllCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(1, notifications);
        Assert.IsTrue(fixture.Completion.IsCompletedSuccessfully);
        await AssertSemaphoreDisposedAsync(fixture.Semaphore);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MonitorClient_WithoutPrimaryMonitor_InitializesWithNull(bool hasDisplay) {
        var monitors = new Grpc_GetMonitorsResponse();
        if (hasDisplay) monitors.Monitors.Add(new Grpc_MonitorData { DeviceId = "secondary", Bounds = new(), WorkingArea = new() });
        using var fixture = new ClientFixture("monitor", monitors);
        var client = (MonitorManagerClient)fixture.Client;

        Assert.IsNull(client.PrimaryMonitor);
        Assert.HasCount(hasDisplay ? 1 : 0, client.Monitors);
    }

    [TestMethod]
    [DataRow("monitor", false)]
    [DataRow("monitor", true)]
    [DataRow("monitor-property", false)]
    [DataRow("monitor-property", true)]
    public async Task MonitorClient_RefreshWithoutPrimary_ClearsThePreviousPrimary(string kind, bool hasDisplay) {
        using var fixture = new ClientFixture(kind);
        var client = (MonitorManagerClient)fixture.Client;
        Assert.IsNotNull(client.PrimaryMonitor);
        await fixture.Probe.AllStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (hasDisplay) fixture.MonitorResponse.Monitors[0].IsPrimary = false;
        else fixture.MonitorResponse.Monitors.Clear();
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.OnNotification(() => refreshed.TrySetResult());
        fixture.Probe.Deliver.TrySetResult();
        await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsNull(client.PrimaryMonitor, "A missing primary must not leave the disconnected display cached.");
        Assert.HasCount(hasDisplay ? 1 : 0, client.Monitors);
    }

    private static async Task AssertSemaphoreDisposedAsync(SemaphoreSlim semaphore) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true) {
            try { if (semaphore.Wait(0)) semaphore.Release(); }
            catch (ObjectDisposedException) { return; }
            await Task.Delay(10, timeout.Token);
        }
    }

    private sealed class ClientFixture : IDisposable {
        internal StreamProbe Probe { get; }
        internal Grpc_GetMonitorsResponse MonitorResponse { get; }
        internal IDisposable Client { get; }
        internal SemaphoreSlim Semaphore { get; }
        internal Task Completion { get; }
        private readonly NamedPipeServer _server;

        internal ClientFixture(string kind, Grpc_GetMonitorsResponse? monitors = null) {
            Probe = new StreamProbe(kind switch { "wallpaper" => 3, "monitor" or "monitor-property" => 2, _ => 1 });
            MonitorResponse = monitors ?? new Grpc_GetMonitorsResponse {
                Monitors = { new Grpc_MonitorData { DeviceId = "isolated-display", IsPrimary = true, Bounds = new(), WorkingArea = new() } }
            };
            string name = "VirtualPaper.ClientLifecycle." + Guid.NewGuid().ToString("N");
            _server = new NamedPipeServer(name);
            Grpc_WallpaperControlService.BindService(_server.ServiceBinder, new WallpaperServer(Probe));
            Grpc_MonitorManagerService.BindService(_server.ServiceBinder, new MonitorServer(Probe, kind == "monitor-property", MonitorResponse));
            Grpc_CommandsService.BindService(_server.ServiceBinder, new CommandsServer(Probe));
            Grpc_UpdateService.BindService(_server.ServiceBinder, new UpdateServer(Probe));
            _server.Start();
            var channel = new NamedPipeChannel(".", name);
            (IDisposable Client, string Semaphore, string[] Tasks) setup = kind switch {
                "wallpaper" => (new WallpaperControlClient(channel), "_wallpaperChangedLock", ["_wallpaperChangedTask", "_wallpaperErrorTask", "_playModeChangedTask"]),
                "monitor" or "monitor-property" => (new MonitorManagerClient(channel), "_monitorChangedLock", ["_monitorChangedTask", "_monitorPropertyChangedTask"]),
                "commands" => (new CommandsClient(channel), "_recieveCmdLock", ["_uiRecievedCmdTask"]),
                "updater" => (new AppUpdaterClient(channel), "_updateCheckedLock", ["_updateCheckedChangedTask"]),
                _ => throw new ArgumentException("Unknown client kind.", nameof(kind))
            };
            Client = setup.Client;
            Semaphore = Field<SemaphoreSlim>(setup.Semaphore);
            Completion = Task.WhenAll(setup.Tasks.Select(Field<Task>));
        }

        private T Field<T>(string name) => (T)Client.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Client)!;

        internal void OnNotification(Action action) {
            switch (Client) {
                case WallpaperControlClient wallpaper: wallpaper.WallpaperChanged += (_, _) => action(); break;
                case MonitorManagerClient monitor: monitor.MonitorChanged += (_, _) => action(); break;
                case CommandsClient commands: commands.UIRecieveCmd += (_, _) => action(); break;
                case AppUpdaterClient updater: updater.UpdateChecked += (_, _) => action(); break;
            }
        }

        public void Dispose() {
            Client.Dispose();
            _server.Dispose();
        }
    }

    private sealed class StreamProbe(int expectedSubscriptions) {
        private int _started, _cancelled;
        internal TaskCompletionSource Deliver { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource AllStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource AllCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal async Task SendAsync<T>(IServerStreamWriter<T> writer, T message, CancellationToken token, bool deliver = true) {
            if (Interlocked.Increment(ref _started) == expectedSubscriptions) AllStarted.TrySetResult();
            try {
                if (deliver) {
                    await Deliver.Task.WaitAsync(token);
                    await writer.WriteAsync(message);
                }
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally {
                if (token.IsCancellationRequested && Interlocked.Increment(ref _cancelled) == expectedSubscriptions)
                    AllCancelled.TrySetResult();
            }
        }
    }

    private sealed class WallpaperServer(StreamProbe probe) : Grpc_WallpaperControlService.Grpc_WallpaperControlServiceBase {
        public override Task<Grpc_GetCoreStatsResponse> GetCoreStats(Empty request, ServerCallContext context) =>
            Task.FromResult(new Grpc_GetCoreStatsResponse { AssemblyVersion = "1.0.0.0", BaseDirectory = AppContext.BaseDirectory });
        public override Task SubscribeWallpaperChanged(Empty request, IServerStreamWriter<Empty> writer, ServerCallContext context) =>
            probe.SendAsync(writer, new Empty(), context.CancellationToken);
        public override Task SubscribeWallpaperError(Empty request, IServerStreamWriter<Grpc_WallpaperErrorResponse> writer, ServerCallContext context) =>
            probe.SendAsync(writer, new Grpc_WallpaperErrorResponse(), context.CancellationToken, deliver: false);
        public override Task SubscribePlayModeChanged(Empty request, IServerStreamWriter<Empty> writer, ServerCallContext context) =>
            probe.SendAsync(writer, new Empty(), context.CancellationToken, deliver: false);
    }

    private sealed class MonitorServer(StreamProbe probe, bool property, Grpc_GetMonitorsResponse monitors) : Grpc_MonitorManagerService.Grpc_MonitorManagerServiceBase {
        public override Task<Grpc_GetMonitorsResponse> GetMonitors(Empty request, ServerCallContext context) => Task.FromResult(monitors);
        public override Task<Grpc_Rectangle> GetVirtualScreenBounds(Empty request, ServerCallContext context) => Task.FromResult(new Grpc_Rectangle());
        public override Task SubscribeMonitorChanged(Empty request, IServerStreamWriter<Empty> writer, ServerCallContext context) =>
            probe.SendAsync(writer, new Empty(), context.CancellationToken, deliver: !property);
        public override Task SubscribeMonitorPropertyChanged(Empty request, IServerStreamWriter<Empty> writer, ServerCallContext context) =>
            probe.SendAsync(writer, new Empty(), context.CancellationToken, deliver: property);
    }

    private sealed class CommandsServer(StreamProbe probe) : Grpc_CommandsService.Grpc_CommandsServiceBase {
        public override Task SubscribeUIRecievedCmd(Empty request, IServerStreamWriter<Grpc_UIRecievedCmd> writer, ServerCallContext context) =>
            probe.SendAsync(writer, new Grpc_UIRecievedCmd { IpcMsg = 1 }, context.CancellationToken);
    }

    private sealed class UpdateServer(StreamProbe probe) : Grpc_UpdateService.Grpc_UpdateServiceBase {
        public override Task<Grpc_UpdateResponse> GetUpdateStatus(Empty request, ServerCallContext context) =>
            Task.FromResult(new Grpc_UpdateResponse { CheckedTime = Timestamp.FromDateTime(DateTime.UtcNow) });
        public override Task SubscribeUpdateChecked(Empty request, IServerStreamWriter<Empty> writer, ServerCallContext context) =>
            probe.SendAsync(writer, new Empty(), context.CancellationToken);
    }
}
