using System.Threading.Channels;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Common.Runtime.PlayerWeb;

namespace VirtualPaper.Core.Test.T_SystemAudio;

[TestClass]
public class SystemAudioPlaybackBridgeTests {
    [TestMethod]
    public async Task OptIn_SubscriptionIsUnique_AndNeverRequestsCaptureConsent() {
        using var fixture = new Fixture();
        Assert.AreEqual(0, fixture.Audio.Subscribers);
        Assert.IsFalse(fixture.Scripts.Reader.TryRead(out _));
        fixture.Audio.Emit(new(true, SystemAudioCaptureStatus.Capturing, Peak: .5f, Rms: .25f));
        fixture.Bridge.SetEnabled(true);
        Assert.AreEqual("window.systemAudioChanged?.(0.5,0.25);", await fixture.NextAsync());
        fixture.Bridge.SetEnabled(true); // 页面重载时补发相同音量
        Assert.AreEqual("window.systemAudioChanged?.(0.5,0.25);", await fixture.NextAsync());
        Assert.AreEqual(1, fixture.Audio.Subscribers);
        fixture.Bridge.SetEnabled(false);
        Assert.AreEqual("window.systemAudioChanged?.(0,0);", await fixture.NextAsync());
        Assert.AreEqual(0, fixture.Audio.Subscribers);
    }

    [TestMethod]
    [DataRow(false, SystemAudioCaptureStatus.Capturing)]
    [DataRow(true, SystemAudioCaptureStatus.Disabled)]
    [DataRow(true, SystemAudioCaptureStatus.Starting)]
    [DataRow(true, SystemAudioCaptureStatus.Silent)]
    [DataRow(true, SystemAudioCaptureStatus.NoDevice)]
    [DataRow(true, SystemAudioCaptureStatus.Blocked)]
    [DataRow(true, SystemAudioCaptureStatus.Unavailable)]
    public async Task InactiveCapture_ClearsLevelsEvenIfSnapshotContainsOldSamples(bool enabled, SystemAudioCaptureStatus status) {
        using var fixture = new Fixture();
        // 设备故障通知也可能携带旧频段，渲染端必须同时清除音量、起音和完整频谱
        fixture.Audio.Emit(new(enabled, status, Peak: 1, Rms: 1,
            Features: new(.8f, .6f, .4f, 1, 42, true, Enumerable.Repeat(.9f, AudioFeatures.SpectrumBandCount).ToArray())));
        fixture.Bridge.SetEnabled(true);
        Assert.AreEqual("window.systemAudioChanged?.(0,0);", await fixture.NextAsync());
        Assert.AreEqual(default, fixture.Bridge.CurrentSnapshot.Features);
    }

    [TestMethod]
    public async Task ActiveCapture_SanitizesInvalidLevelsBeforeSerializingScripts() {
        using var fixture = new Fixture();
        fixture.Audio.Emit(new(true, SystemAudioCaptureStatus.Capturing, Peak: float.NaN, Rms: float.PositiveInfinity));
        fixture.Bridge.SetEnabled(true);
        Assert.AreEqual("window.systemAudioChanged?.(0,0);", await fixture.NextAsync());
        fixture.Audio.Emit(new(true, SystemAudioCaptureStatus.Capturing, Peak: 2, Rms: -.5f));
        Assert.AreEqual("window.systemAudioChanged?.(1,0);", await fixture.NextAsync());
    }

    [TestMethod]
    public async Task BusyPlayer_MergesUpdates_AndReadsLatestLevelsWhenItCanRender() {
        using var fixture = new Fixture();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Block = release.Task;
        fixture.Bridge.SetEnabled(true);
        try {
            await fixture.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (int i = 0; i < 1000; i++) fixture.Audio.Emit(new(true, SystemAudioCaptureStatus.Capturing, Peak: i / 1000f));
            fixture.Audio.Emit(new(true, SystemAudioCaptureStatus.Capturing, Peak: .75f, Rms: .25f));
            Assert.IsFalse(fixture.Scripts.Reader.TryRead(out _));
        }
        finally { release.TrySetResult(); }
        Assert.AreEqual("window.systemAudioChanged?.(0.75,0.25);", await fixture.NextAsync());
        Assert.AreEqual("window.systemAudioChanged?.(0.75,0.25);", await fixture.NextAsync());
        Assert.IsFalse(fixture.Scripts.Reader.TryRead(out _));
    }

    [TestMethod]
    public async Task DisableWhilePlayerIsBusy_PreventsQueuedSamplesFromReappearing() {
        using var fixture = new Fixture();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Block = release.Task;
        fixture.Audio.Emit(new(true, SystemAudioCaptureStatus.Capturing, Peak: 1, Rms: .5f));
        fixture.Bridge.SetEnabled(true);
        try {
            await fixture.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Bridge.SetEnabled(false);
            fixture.Audio.Emit(new(true, SystemAudioCaptureStatus.Capturing, Peak: 1, Rms: 1));
            Assert.AreEqual(0, fixture.Audio.Subscribers);
        }
        finally { release.TrySetResult(); }
        Assert.AreEqual("window.systemAudioChanged?.(0,0);", await fixture.NextAsync());
        Assert.AreEqual("window.systemAudioChanged?.(0,0);", await fixture.NextAsync());
    }

    [TestMethod]
    public async Task Dispose_CancelsPendingRender_Unsubscribes_AndCannotRestart() {
        using var fixture = new Fixture();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Block = release.Task;
        fixture.Bridge.SetEnabled(true);
        await fixture.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Bridge.Dispose();
        await fixture.Bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Bridge.Dispose();
        fixture.Bridge.SetEnabled(true);
        fixture.Audio.Emit(new(true, SystemAudioCaptureStatus.Capturing, Peak: 1, Rms: 1));
        Assert.AreEqual(0, fixture.Audio.Subscribers);
        Assert.IsFalse(fixture.Scripts.Reader.TryRead(out _));
    }

    [TestMethod]
    public async Task Spectrum_SanitizesFeatureValues_AndRevocationClearsThem() {
        using var fixture = new Fixture();
        fixture.Audio.Emit(new(true, SystemAudioCaptureStatus.Capturing, Peak: .5f, Rms: .25f,
            Features: new(float.NaN, 2, -1, float.PositiveInfinity, uint.MaxValue, true)));
        fixture.Bridge.SetEnabled(true);
        string script = await fixture.NextAsync();
        using var json = System.Text.Json.JsonDocument.Parse(script[script.IndexOf('{')..(script.LastIndexOf('}') + 1)]);
        Assert.AreEqual(0f, json.RootElement.GetProperty("bass").GetSingle());
        Assert.AreEqual(1f, json.RootElement.GetProperty("mid").GetSingle());
        Assert.AreEqual(0f, json.RootElement.GetProperty("onset").GetSingle());
        Assert.AreEqual(uint.MaxValue, json.RootElement.GetProperty("onsetSequence").GetUInt32());
        fixture.Bridge.SetEnabled(false);
        Assert.AreEqual("window.systemAudioChanged?.(0,0);", await fixture.NextAsync());
        Assert.AreEqual(default, fixture.Bridge.CurrentSnapshot.Features);
    }

    [TestMethod]
    [DataRow(31)]
    [DataRow(32)]
    [DataRow(128)]
    public async Task DetailedSpectrum_IsBoundedSanitizedAndClearedOnRevocation(int count) {
        using var fixture = new Fixture();
        float[] bands = Enumerable.Repeat(.2f, count).ToArray();
        bands[0] = float.NaN; bands[1] = 2; bands[2] = -1;
        fixture.Audio.Emit(new(true, SystemAudioCaptureStatus.Capturing, Features: new(IsAvailable: true, Spectrum: bands)));
        fixture.Bridge.SetEnabled(true);
        await fixture.NextAsync();
        var snapshot = fixture.Bridge.CurrentSnapshot;
        if (count == 32) {
            var snapshotBands = snapshot.Features.Spectrum!;
            CollectionAssert.AreEqual(new[] { 0f, 1f, 0f }, snapshotBands.Take(3).ToArray());
            bands[1] = 0;
            Assert.AreEqual(1f, snapshotBands[1], "Published buffers must not be shared with the producer");
        }
        else Assert.IsNull(snapshot.Features.Spectrum);
        fixture.Bridge.SetEnabled(false);
        Assert.IsNull(fixture.Bridge.CurrentSnapshot.Features.Spectrum);
    }

    [TestMethod]
    public async Task RepeatedLifetimes_DrainWorkersAndSubscriptions_AndKeepOnlyTheLatestPendingState() {
        var audio = new FakeAudioSource();
        for (int cycle = 0; cycle < 1000; cycle++) {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var rendered = new TaskCompletionSource<SystemAudioSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            int renders = 0;
            SystemAudioPlaybackBridge? bridge = null;
            bridge = new(audio, async token => {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
                Interlocked.Increment(ref renders);
                rendered.TrySetResult(bridge!.CurrentSnapshot);
            });
            using (bridge) {
                bridge.SetEnabled(true);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                for (int change = 0; change < 100; change++)
                    audio.Emit(new(true, SystemAudioCaptureStatus.Capturing, Peak: change / 100f, Revision: (ulong)change));
                bridge.SetEnabled(false);
                Assert.AreEqual(0, audio.Subscribers);
                release.SetResult();
                Assert.IsFalse((await rendered.Task.WaitAsync(TimeSpan.FromSeconds(5))).Enabled,
                    "A late render must see the disabled state before disposal");
                bridge.Dispose();
                await bridge.Completion.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.IsLessThanOrEqualTo(2, renders, "A busy lifetime must not queue one task per packet");
                bridge.SetEnabled(true);
                Assert.IsFalse(bridge.CurrentSnapshot.Enabled);
                Assert.IsNull(bridge.CurrentSnapshot.Features.Spectrum);
            }
        }
        Assert.AreEqual(0, audio.Subscribers);
    }

    private sealed class Fixture : IDisposable {
        public Fixture() => Bridge = new SystemAudioPlaybackBridge(Audio, RefreshAsync);
        public FakeAudioSource Audio { get; } = new();
        public SystemAudioPlaybackBridge Bridge { get; }
        public Channel<string> Scripts { get; } = Channel.CreateUnbounded<string>();
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task? Block;
        private async Task RefreshAsync(CancellationToken token) {
            Entered.TrySetResult();
            if (Block != null) await Block.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            Scripts.Writer.TryWrite(Bridge.CurrentScript);
        }
        public async Task<string> NextAsync() => await Scripts.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        public void Dispose() => Bridge.Dispose();
    }

    private sealed class FakeAudioSource : ISystemAudioSource {
        public SystemAudioSnapshot Current { get; private set; } = new(false, SystemAudioCaptureStatus.Disabled);
        public event EventHandler? StateChanged;
        public int Subscribers => StateChanged?.GetInvocationList().Length ?? 0;
        public void Emit(SystemAudioSnapshot value) { Current = value; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void Dispose() { }
    }
}
