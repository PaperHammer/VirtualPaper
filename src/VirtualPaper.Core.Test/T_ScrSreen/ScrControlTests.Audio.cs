using System.Text.Json;
using System.Threading.Channels;
using Moq;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Utils.Interfcaes;

namespace VirtualPaper.Core.Test.T_ScrSreen;

public partial class ScrControlTests {
    [TestMethod]
    public async Task AudioSubscription_ForwardsVolumeAndRevocation_AndStopsWithTheSession() {
        var source = new Mock<ISystemAudioSource>();
        var snapshot = new SystemAudioSnapshot(true, SystemAudioCaptureStatus.Capturing, Peak: .5f, Rms: .25f);
        source.SetupGet(item => item.Current).Returns(() => snapshot);
        _sut.Dispose();
        _sut = BuildSut(systemAudio: source.Object);
        var frames = Channel.CreateUnbounded<VirtualPaperAudioState>();
        _launcher.Setup(item => item.WriteStdin(It.IsAny<string>())).Callback<string>(json => {
            if (JsonSerializer.Deserialize(json, IpcMessageContext.Default.IpcMessage) is VirtualPaperAudioState audio)
                frames.Writer.TryWrite(audio);
        });
        void Receive(IpcMessage message) => _launcher.Raise(item => item.OutputDataReceived += null,
            new ProcessOutputEventArgs(JsonSerializer.Serialize(message, IpcMessageContext.Default.IpcMessage)));

        await _sut.StartAsync();
        FireTick();
        SimulateWpLoaded();
        Assert.IsTrue(_sut.IsRunning);
        Receive(new VirtualPaperAudioSubscription { SubscriptionId = "screen-saver", Enabled = true });
        var first = await frames.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(.5f, first.State.Peak);
        snapshot = new(false, SystemAudioCaptureStatus.Disabled, Peak: 1, Rms: 1);
        source.Raise(item => item.StateChanged += null, EventArgs.Empty);
        Receive(new VirtualPaperAudioAcknowledgement { SubscriptionId = first.SubscriptionId, RequestId = first.RequestId });
        var revoked = await frames.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(revoked.State.Enabled);
        Assert.AreEqual(0f, revoked.State.Peak);

        _sut.Stop();
        source.VerifyRemove(item => item.StateChanged -= It.IsAny<EventHandler>(), Times.Once);
        Receive(new VirtualPaperAudioSubscription { SubscriptionId = "late", Enabled = true });
        source.VerifyAdd(item => item.StateChanged += It.IsAny<EventHandler>(), Times.Once);
    }
}
