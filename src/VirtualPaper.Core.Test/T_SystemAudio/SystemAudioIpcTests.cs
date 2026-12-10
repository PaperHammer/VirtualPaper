using System.Text.Json;
using System.Threading.Channels;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Cores.SystemAudio;

namespace VirtualPaper.Core.Test.T_SystemAudio;

[TestClass]
public class SystemAudioIpcTests {
    [TestMethod]
    public void Receiver_MultipleWindowsShareOneSubscription_AndLastWindowClearsIt() {
        var sent = new List<IpcMessage>();
        using var receiver = new IpcSystemAudioSource(sent.Add);
        EventHandler first = (_, _) => { }, second = (_, _) => { };
        Assert.IsEmpty(sent);
        receiver.StateChanged += first;
        receiver.StateChanged += second;
        var subscribe = sent.OfType<VirtualPaperAudioSubscription>().Single();
        Assert.IsTrue(subscribe.Enabled);
        receiver.StateChanged -= first;
        Assert.HasCount(1, sent);
        receiver.StateChanged -= second;
        var unsubscribe = sent.OfType<VirtualPaperAudioSubscription>().Last();
        Assert.IsFalse(unsubscribe.Enabled);
        Assert.AreEqual(subscribe.SubscriptionId, unsubscribe.SubscriptionId);
        Assert.IsFalse(receiver.Current.Enabled);
        Assert.AreEqual(0f, receiver.Current.Peak);
    }

    [TestMethod]
    public void Receiver_RejectsOldSubscriptionPackets_AndAcknowledgesEvenIgnoredFrames() {
        var sent = new List<IpcMessage>();
        using var receiver = new IpcSystemAudioSource(sent.Add);
        EventHandler handler = (_, _) => { };
        receiver.StateChanged += handler;
        string oldId = sent.OfType<VirtualPaperAudioSubscription>().Last().SubscriptionId;
        receiver.StateChanged -= handler;
        receiver.StateChanged += handler;
        string currentId = sent.OfType<VirtualPaperAudioSubscription>().Last().SubscriptionId;
        Assert.AreNotEqual(oldId, currentId);
        receiver.Accept(Frame(oldId, "old", .9f));
        Assert.IsFalse(receiver.Current.Enabled);
        receiver.Accept(Frame(currentId, "current", .5f));
        Assert.AreEqual(.5f, receiver.Current.Peak);
        receiver.Dispose();
        receiver.Accept(Frame(currentId, "late", 1));
        Assert.IsFalse(receiver.Current.Enabled);
        CollectionAssert.AreEqual(new[] { "old", "current", "late" }, sent.OfType<VirtualPaperAudioAcknowledgement>().Select(value => value.RequestId).ToArray());
    }

    [TestMethod]
    public void Receiver_ThrowingConsumerDoesNotBlockOtherWindowsOrAcknowledgement() {
        var sent = new List<IpcMessage>();
        using var receiver = new IpcSystemAudioSource(sent.Add);
        int notifications = 0;
        receiver.StateChanged += (_, _) => throw new InvalidOperationException("Consumer failed");
        receiver.StateChanged += (_, _) => notifications++;
        string id = sent.OfType<VirtualPaperAudioSubscription>().Single().SubscriptionId;
        receiver.Accept(Frame(id, "frame", .5f));
        Assert.AreEqual(1, notifications);
        Assert.AreEqual("frame", sent.OfType<VirtualPaperAudioAcknowledgement>().Single().RequestId);
    }

    [TestMethod]
    public async Task Publisher_WaitsForMatchingAck_AndCoalescesIntermediateStates() {
        var source = new AudioSource();
        var frames = Channel.CreateUnbounded<VirtualPaperAudioState>();
        using var publisher = new SystemAudioIpcPublisher(source, message => frames.Writer.TryWrite((VirtualPaperAudioState)message));
        publisher.Handle(new VirtualPaperAudioSubscription { SubscriptionId = "group", Enabled = true });
        var first = await NextAsync(frames);
        for (int i = 0; i < 1000; i++) source.Emit(i / 1000f);
        var features = new AudioFeatures(.6f, .4f, .2f, .8f, 15, true);
        source.Emit(.75f, features);
        var next = NextAsync(frames);
        publisher.Handle(new VirtualPaperAudioAcknowledgement { SubscriptionId = "wrong", RequestId = first.RequestId });
        publisher.Handle(new VirtualPaperAudioAcknowledgement { SubscriptionId = "group", RequestId = "wrong" });
        Assert.AreNotSame(next, await Task.WhenAny(next, Task.Delay(100)), "An unrelated ack released the pending frame");
        publisher.Handle(Ack(first));
        var latest = await next;
        Assert.AreEqual(.75f, latest.State.Peak);
        Assert.AreEqual(features, latest.State.Features);
        Assert.AreNotEqual(first.RequestId, latest.RequestId);
        Assert.IsFalse(frames.Reader.TryRead(out _));
        publisher.Handle(new VirtualPaperAudioSubscription { SubscriptionId = "group", Enabled = false });
        Assert.AreEqual(0, source.Subscribers);
    }

    [TestMethod]
    public async Task Publisher_NewSubscriptionReleasesOldWait_AndDoesNotReuseItsIdentity() {
        var source = new AudioSource();
        var frames = Channel.CreateUnbounded<VirtualPaperAudioState>();
        using var publisher = new SystemAudioIpcPublisher(source, message => frames.Writer.TryWrite((VirtualPaperAudioState)message));
        publisher.Handle(new VirtualPaperAudioSubscription { SubscriptionId = "old", Enabled = true });
        var old = await NextAsync(frames);
        publisher.Handle(new VirtualPaperAudioSubscription { SubscriptionId = "old", Enabled = false });
        source.Emit(.5f);
        publisher.Handle(new VirtualPaperAudioSubscription { SubscriptionId = "new", Enabled = true });
        var current = await NextAsync(frames);
        Assert.AreEqual("new", current.SubscriptionId);
        Assert.AreEqual(.5f, current.State.Peak);
        publisher.Handle(new VirtualPaperAudioSubscription { SubscriptionId = "old", Enabled = false });
        Assert.AreEqual(1, source.Subscribers, "An old unsubscribe stopped the new subscription");
        publisher.Dispose();
        Assert.AreEqual(0, source.Subscribers);
        publisher.Handle(new VirtualPaperAudioSubscription { SubscriptionId = "late", Enabled = true });
        Assert.AreEqual(0, source.Subscribers);
    }

    [TestMethod]
    public async Task SerializedIpc_DeliversVolumeAndRevocation_WithoutAClientConnection() {
        var source = new AudioSource();
        IpcSystemAudioSource? receiver = null;
        SystemAudioIpcPublisher? publisher = null;
        IpcMessage RoundTrip(IpcMessage value) => JsonSerializer.Deserialize(
            JsonSerializer.Serialize(value, IpcMessageContext.Default.IpcMessage), IpcMessageContext.Default.IpcMessage)!;
        using (receiver = new IpcSystemAudioSource(message => publisher!.Handle(RoundTrip(message))))
        using (publisher = new SystemAudioIpcPublisher(source, message => receiver.Accept((VirtualPaperAudioState)RoundTrip(message)))) {
            var rendered = Channel.CreateUnbounded<string>();
            SystemAudioPlaybackBridge? bridge = null;
            using (bridge = new SystemAudioPlaybackBridge(receiver, token => {
                rendered.Writer.TryWrite(bridge!.CurrentScript);
                return Task.CompletedTask;
            })) {
                source.Emit(.5f);
                bridge.SetEnabled(true);
                string script;
                do { script = await rendered.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)); }
                while (script != "window.systemAudioChanged?.(0.5,0.25);");
                source.Revoke();
                do { script = await rendered.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)); }
                while (script != "window.systemAudioChanged?.(0,0);");
                Assert.IsFalse(receiver.Current.Enabled);
            }
            Assert.AreEqual(0, source.Subscribers);
        }
    }

    private static VirtualPaperAudioState Frame(string subscription, string request, float peak) => new() {
        SubscriptionId = subscription, RequestId = request,
        State = new(true, SystemAudioCaptureStatus.Capturing, Peak: peak),
    };
    private static VirtualPaperAudioAcknowledgement Ack(VirtualPaperAudioState frame) => new() {
        SubscriptionId = frame.SubscriptionId, RequestId = frame.RequestId,
    };
    private static async Task<VirtualPaperAudioState> NextAsync(Channel<VirtualPaperAudioState> channel) =>
        await channel.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

    private sealed class AudioSource : ISystemAudioSource {
        public SystemAudioSnapshot Current { get; private set; } = new(false, SystemAudioCaptureStatus.Disabled);
        public event EventHandler? StateChanged;
        public int Subscribers => StateChanged?.GetInvocationList().Length ?? 0;
        public void Emit(float peak, AudioFeatures features = default) {
            Current = new(true, SystemAudioCaptureStatus.Capturing, "Device not needed by players", peak, .25f, Features: features);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        public void Revoke() {
            Current = new(false, SystemAudioCaptureStatus.Disabled, Peak: 1, Rms: 1);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        public void Dispose() { }
    }
}
