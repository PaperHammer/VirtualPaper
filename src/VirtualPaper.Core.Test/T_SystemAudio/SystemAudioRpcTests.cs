using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using GrpcDotNetNamedPipes;
using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Core.Test.T_Grpc;
using VirtualPaper.Cores.SystemAudio;
using VirtualPaper.Grpc.Client;
using VirtualPaper.Grpc.Service.SystemAudio;
using VirtualPaper.Grpc.Service.UserSettings;
using VirtualPaper.GrpcServers;

namespace VirtualPaper.Core.Test.T_SystemAudio;

[TestClass]
[DoNotParallelize]
public class SystemAudioRpcTests {
    [TestMethod]
    public async Task DedicatedConsent_IsPersistedAndGeneralSettingsCannotEnableOrRevokeIt() {
        using var environment = new WorkflowEnvironment();
        var backend = new FakeAudioBackend();
        SystemAudioCaptureService? audio = null;
        environment.StartSettingsServer(pipe => {
            audio = new(environment.Settings, backend);
            Grpc_SystemAudioService.BindService(pipe.ServiceBinder, new SystemAudioServer(audio));
        });
        try {
            using var client = new SystemAudioClient(environment.CreateChannel());
            var general = new Grpc_UserSettingsService.Grpc_UserSettingsServiceClient(environment.CreateChannel());
            var cached = await general.GetSettingsAsync(new Empty());
            Assert.IsTrue(cached.HasSystemAudioCaptureEnabled);
            Assert.IsFalse(cached.SystemAudioCaptureEnabled);
            cached.SystemAudioCaptureEnabled = true;
            await general.SetSettingsAsync(cached);
            Assert.IsFalse(environment.Settings.Settings.SystemAudioCaptureEnabled);
            Assert.AreEqual(0, backend.Runs);

            await client.SetEnabledAsync(true);
            await backend.NextRunAsync();
            Assert.IsTrue(JsonNode.Parse(File.ReadAllText(Constants.CommonPaths.UserSettingsPath))!["SystemAudioCaptureEnabled"]!.GetValue<bool>());
            var features = new AudioFeatures(.7f, .4f, .2f, .9f, 42, true);
            backend.Emit(new(true, SystemAudioCaptureStatus.Capturing, "Speakers", .5f, .25f, Features: features));
            await WaitUntilAsync(() => client.Current.Status == SystemAudioCaptureStatus.Capturing);
            Assert.AreEqual(.25f, client.Current.Rms);
            Assert.AreEqual(features, client.Current.Features);

            cached.SystemAudioCaptureEnabled = false;
            await general.SetSettingsAsync(cached);
            cached.ClearSystemAudioCaptureEnabled();
            await general.SetSettingsAsync(cached);
            Assert.IsTrue(environment.Settings.Settings.SystemAudioCaptureEnabled);
            Assert.IsTrue((await general.GetSettingsAsync(new Empty())).SystemAudioCaptureEnabled);

            await client.SetEnabledAsync(false);
            Assert.IsFalse(client.Current.Enabled);
            Assert.AreEqual(0f, client.Current.Peak);
            Assert.IsFalse(JsonNode.Parse(File.ReadAllText(Constants.CommonPaths.UserSettingsPath))!["SystemAudioCaptureEnabled"]!.GetValue<bool>());
        }
        finally { audio?.Dispose(); }
    }

    [TestMethod]
    [DataRow(SystemAudioCaptureStatus.NoDevice)]
    [DataRow(SystemAudioCaptureStatus.Blocked)]
    [DataRow(SystemAudioCaptureStatus.Unavailable)]
    public async Task SimulatedDeviceFailure_PropagatesAcrossRpc_ClearsRendering_AndRecoversInOneSession(SystemAudioCaptureStatus failure) {
        // 只替换设备后端：服务、命名管道、客户端和渲染桥接均使用正式实现，不访问真实设备
        using var environment = new WorkflowEnvironment();
        var backend = new FakeAudioBackend();
        SystemAudioCaptureService? audio = null;
        environment.StartSettingsServer(pipe => {
            audio = new(environment.Settings, backend);
            Grpc_SystemAudioService.BindService(pipe.ServiceBinder, new SystemAudioServer(audio));
        });
        try {
            using var client = new SystemAudioClient(environment.CreateChannel());
            var frames = System.Threading.Channels.Channel.CreateUnbounded<SystemAudioSnapshot>();
            SystemAudioPlaybackBridge? bridge = null;
            using (bridge = new(client, token => {
                frames.Writer.TryWrite(bridge!.CurrentSnapshot);
                return Task.CompletedTask;
            })) {
                bridge.SetEnabled(true);
                await client.SetEnabledAsync(true);
                await backend.NextRunAsync();
                string savedConsent = File.ReadAllText(Constants.CommonPaths.UserSettingsPath);

                async Task<SystemAudioSnapshot> ReadRenderedAsync(ulong revision) {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    SystemAudioSnapshot frame;
                    do { frame = await frames.Reader.ReadAsync(timeout.Token); }
                    while (frame.Revision < revision);
                    Assert.AreEqual(revision, frame.Revision);
                    return frame;
                }

                async Task<SystemAudioSnapshot> EmitAsync(SystemAudioSnapshot state) {
                    backend.Emit(state);
                    ulong revision = audio!.Current.Revision;
                    await WaitUntilAsync(() => client.Current.Revision == revision);
                    Assert.AreEqual(state.Status, client.Current.Status);
                    Assert.AreEqual(state.DeviceName, client.Current.DeviceName);
                    return await ReadRenderedAsync(revision);
                }

                var original = new AudioFeatures(.8f, .6f, .4f, 1, 42, true,
                    Enumerable.Repeat(.9f, AudioFeatures.SpectrumBandCount).ToArray());
                var frame = await EmitAsync(new(true, SystemAudioCaptureStatus.Capturing, "Speakers", .8f, .5f, Features: original));
                Assert.AreEqual(.8f, frame.Peak);
                Assert.IsTrue(frame.Features.IsAvailable);
                CollectionAssert.AreEqual(original.Spectrum!.ToArray(), frame.Features.Spectrum!.ToArray());

                // 故障快照故意保留旧样本，验证即使上游未清干净，播放器仍停止音量/频谱响应
                frame = await EmitAsync(new(true, failure, "Speakers", .8f, .5f, Features: original));
                Assert.IsTrue(frame.Enabled, "A temporary device failure must not revoke user consent");
                Assert.AreEqual(0f, frame.Peak);
                Assert.AreEqual(0f, frame.Rms);
                Assert.AreEqual(default, frame.Features);
                audio!.Initialize();
                await client.SetEnabledAsync(true);
                Assert.AreEqual(1, backend.Runs);
                Assert.AreEqual(1, backend.Subscribers);

                var recovered = new AudioFeatures(.1f, .3f, .7f, .4f, 1, true,
                    Enumerable.Repeat(.2f, AudioFeatures.SpectrumBandCount).ToArray());
                frame = await EmitAsync(new(true, SystemAudioCaptureStatus.Capturing, "Headphones", .4f, .2f, Features: recovered));
                Assert.AreEqual(.4f, frame.Peak);
                Assert.AreEqual(1u, frame.Features.OnsetSequence, "The recovered endpoint must replace the former endpoint's features");
                CollectionAssert.AreEqual(recovered.Spectrum!.ToArray(), frame.Features.Spectrum!.ToArray());
                Assert.AreEqual(savedConsent, File.ReadAllText(Constants.CommonPaths.UserSettingsPath));

                // 故障期间撤权，旧后端仍在释放时到达的恢复样本不能重新启用采集
                await EmitAsync(new(true, failure));
                backend.HoldStop = true;
                var stopping = client.SetEnabledAsync(false);
                await backend.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.IsFalse(stopping.IsCompleted);
                ulong disabledRevision = audio.Current.Revision;
                backend.Emit(new(true, SystemAudioCaptureStatus.Capturing, "Late device", 1, 1, Features: original));
                await WaitUntilAsync(() => client.Current.Revision == disabledRevision);
                frame = await ReadRenderedAsync(disabledRevision);
                Assert.AreEqual(SystemAudioCaptureStatus.Disabled, frame.Status);
                Assert.IsFalse(frame.Enabled);
                Assert.AreEqual(0f, frame.Peak);
                Assert.AreEqual(default, frame.Features);
                backend.ReleaseStop.TrySetResult();
                await stopping;
                Assert.AreEqual(0, backend.Subscribers);
                Assert.AreEqual(1, backend.Runs);
                Assert.IsFalse(environment.Settings.Settings.SystemAudioCaptureEnabled);
            }
            await bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { backend.ReleaseStop.TrySetResult(); audio?.Dispose(); }
    }

    [TestMethod]
    public async Task SlowSubscription_DropsIntermediateValues_AndUnsubscribesOnCancellation() {
        var source = new StubAudioService();
        var server = new SystemAudioServer(source);
        using var cancellation = new CancellationTokenSource();
        var firstWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messages = new ConcurrentQueue<Grpc_SystemAudioState>();
        int count = 0;
        var writer = new Mock<IServerStreamWriter<Grpc_SystemAudioState>>();
        writer.Setup(value => value.WriteAsync(It.IsAny<Grpc_SystemAudioState>())).Returns((Grpc_SystemAudioState message) => {
            messages.Enqueue(message);
            if (Interlocked.Increment(ref count) == 1) { firstWrite.TrySetResult(); return releaseWrite.Task; }
            secondWrite.TrySetResult(); return Task.CompletedTask;
        });
        var subscription = server.SubscribeState(new(), writer.Object, new TestServerCallContext(cancellation.Token));
        try {
            await firstWrite.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (int i = 0; i < 1000; i++) source.Emit(new(true, SystemAudioCaptureStatus.Capturing, Peak: 1, Revision: (ulong)i + 2));
            source.Emit(new(false, SystemAudioCaptureStatus.Disabled, Revision: 1002));
            Assert.AreEqual(1, count);
            releaseWrite.TrySetResult();
            await secondWrite.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(2, count);
            Assert.IsFalse(messages.Last().Enabled);
            Assert.AreEqual(0f, messages.Last().Peak);
        }
        finally {
            releaseWrite.TrySetResult(); cancellation.Cancel();
            try { await subscription.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) { }
        }
        Assert.AreEqual(0, source.Subscribers);
    }

    [TestMethod]
    public async Task OlderStreamPacket_CannotUndoTheDisableReply() {
        string pipeName = $"VirtualPaper.Audio.{Guid.NewGuid():N}";
        using var pipe = new NamedPipeServer(pipeName);
        var source = new DelayedAudioServer();
        Grpc_SystemAudioService.BindService(pipe.ServiceBinder, source);
        pipe.Start();
        using var client = new SystemAudioClient(new NamedPipeChannel(".", pipeName));
        var incorrectlyEnabled = new ConcurrentQueue<SystemAudioSnapshot>();
        client.StateChanged += (_, _) => { if (client.Current.Enabled) incorrectlyEnabled.Enqueue(client.Current); };
        try {
            await source.Subscribed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await client.SetEnabledAsync(false);
            source.Release.TrySetResult();
            await source.Sent.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitUntilAsync(() => client.Current.Revision == 5);
            Assert.HasCount(0, incorrectlyEnabled);
            Assert.IsFalse(client.Current.Enabled);
            Assert.AreEqual(0f, client.Current.Peak);
        }
        finally { source.Release.TrySetResult(); client.Dispose(); pipe.Kill(); }
    }

    [TestMethod]
    public async Task ThrowingClientObserver_DoesNotInterruptRepliesOrOtherObservers() {
        string pipeName = $"VirtualPaper.Audio.{Guid.NewGuid():N}";
        using var pipe = new NamedPipeServer(pipeName);
        var source = new StubAudioService();
        Grpc_SystemAudioService.BindService(pipe.ServiceBinder, new SystemAudioServer(source));
        pipe.Start();
        using var client = new SystemAudioClient(new NamedPipeChannel(".", pipeName));
        var observed = new ConcurrentQueue<SystemAudioSnapshot>();
        client.StateChanged += (_, _) => throw new InvalidOperationException("Observer failed");
        client.StateChanged += (_, _) => observed.Enqueue(client.Current);
        try {
            source.Emit(new(true, SystemAudioCaptureStatus.Capturing, "Speakers", .5f, .25f, 2));
            var capturing = await client.GetStateAsync();
            Assert.AreEqual(.25f, capturing.Rms);
            await WaitUntilAsync(() => observed.Any(value => value.Revision == 2));

            source.Emit(new(false, SystemAudioCaptureStatus.Disabled, Revision: 3));
            var disabled = await client.GetStateAsync();
            Assert.IsFalse(disabled.Enabled);
            Assert.AreEqual(0f, disabled.Peak);
            await WaitUntilAsync(() => observed.Any(value => value.Revision == 3 && !value.Enabled));
        }
        finally { client.Dispose(); pipe.Kill(); }
    }

    private static async Task WaitUntilAsync(Func<bool> condition) {
        for (int i = 0; i < 250; i++) { if (condition()) return; await Task.Delay(20); }
        Assert.Fail("System audio state did not reach the expected value.");
    }

    private sealed class StubAudioService : ISystemAudioCaptureService {
        private EventHandler? _changed;
        public event EventHandler? StateChanged { add => _changed += value; remove => _changed -= value; }
        public SystemAudioSnapshot Current { get; private set; } = new(false, SystemAudioCaptureStatus.Disabled, Revision: 1);
        public int Subscribers => _changed?.GetInvocationList().Length ?? 0;
        public void Emit(SystemAudioSnapshot state) { Current = state; _changed?.Invoke(this, EventArgs.Empty); }
        public void Initialize() { }
        public Task<SystemAudioSnapshot> SetEnabledAsync(bool enabled, CancellationToken token = default) => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class DelayedAudioServer : Grpc_SystemAudioService.Grpc_SystemAudioServiceBase {
        public TaskCompletionSource Subscribed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Sent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override Task<Grpc_SystemAudioState> SetEnabled(Grpc_SystemAudioEnabled request, ServerCallContext context) =>
            Task.FromResult(new Grpc_SystemAudioState { Enabled = false, Status = 0, Revision = 4 });
        public override async Task SubscribeState(Empty request, IServerStreamWriter<Grpc_SystemAudioState> stream, ServerCallContext context) {
            Subscribed.TrySetResult();
            await Release.Task.WaitAsync(context.CancellationToken);
            await stream.WriteAsync(new Grpc_SystemAudioState { Enabled = true, Status = 2, Peak = 1, Revision = 2 });
            await stream.WriteAsync(new Grpc_SystemAudioState { Enabled = false, Status = 0, Revision = 5 });
            Sent.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, context.CancellationToken); }
            catch (OperationCanceledException) { }
        }
    }
}
