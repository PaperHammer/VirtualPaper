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

    private static async Task AssertSemaphoreDisposedAsync(SemaphoreSlim semaphore) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true) {
            try { if (semaphore.Wait(0)) semaphore.Release(); }
            catch (ObjectDisposedException) { return; }
            await Task.Delay(10, timeout.Token);
        }
    }

    private sealed class ClientFixture : IDisposable {
        internal StreamProbe Probe { get; } = new();
        internal IDisposable Client { get; }
        internal SemaphoreSlim Semaphore { get; }
        internal Task Completion { get; }
        private readonly NamedPipeServer _server;

        internal ClientFixture(string kind) {
            string name = "VirtualPaper.ClientLifecycle." + Guid.NewGuid().ToString("N");
            _server = new NamedPipeServer(name);
            Grpc_WallpaperControlService.BindService(_server.ServiceBinder, new WallpaperServer(Probe));
            Grpc_MonitorManagerService.BindService(_server.ServiceBinder, new MonitorServer(Probe, kind == "monitor-property"));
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

    private sealed class StreamProbe {
        internal TaskCompletionSource Deliver { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal async Task SendAsync<T>(IServerStreamWriter<T> writer, T message, CancellationToken token) {
            try {
                await Deliver.Task.WaitAsync(token);
                await writer.WriteAsync(message);
                await WaitForCancellationAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
    }

    private static async Task WaitForCancellationAsync(CancellationToken token) {
        try { await Task.Delay(Timeout.Infinite, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private sealed class WallpaperServer(StreamProbe probe) : Grpc_WallpaperControlService.Grpc_WallpaperControlServiceBase {
        public override Task<Grpc_GetCoreStatsResponse> GetCoreStats(Empty request, ServerCallContext context) =>
            Task.FromResult(new Grpc_GetCoreStatsResponse { AssemblyVersion = "1.0.0.0", BaseDirectory = AppContext.BaseDirectory });
        public override Task SubscribeWallpaperChanged(Empty request, IServerStreamWriter<Empty> writer, ServerCallContext context) =>
            probe.SendAsync(writer, new Empty(), context.CancellationToken);
        public override Task SubscribeWallpaperError(Empty request, IServerStreamWriter<Grpc_WallpaperErrorResponse> writer, ServerCallContext context) =>
            WaitForCancellationAsync(context.CancellationToken);
        public override Task SubscribePlayModeChanged(Empty request, IServerStreamWriter<Empty> writer, ServerCallContext context) =>
            WaitForCancellationAsync(context.CancellationToken);
    }

    private sealed class MonitorServer(StreamProbe probe, bool property) : Grpc_MonitorManagerService.Grpc_MonitorManagerServiceBase {
        public override Task<Grpc_GetMonitorsResponse> GetMonitors(Empty request, ServerCallContext context) {
            var response = new Grpc_GetMonitorsResponse();
            response.Monitors.Add(new Grpc_MonitorData { DeviceId = "isolated-display", IsPrimary = true, Bounds = new(), WorkingArea = new() });
            return Task.FromResult(response);
        }
        public override Task<Grpc_Rectangle> GetVirtualScreenBounds(Empty request, ServerCallContext context) => Task.FromResult(new Grpc_Rectangle());
        public override Task SubscribeMonitorChanged(Empty request, IServerStreamWriter<Empty> writer, ServerCallContext context) =>
            property ? WaitForCancellationAsync(context.CancellationToken) : probe.SendAsync(writer, new Empty(), context.CancellationToken);
        public override Task SubscribeMonitorPropertyChanged(Empty request, IServerStreamWriter<Empty> writer, ServerCallContext context) =>
            property ? probe.SendAsync(writer, new Empty(), context.CancellationToken) : WaitForCancellationAsync(context.CancellationToken);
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
