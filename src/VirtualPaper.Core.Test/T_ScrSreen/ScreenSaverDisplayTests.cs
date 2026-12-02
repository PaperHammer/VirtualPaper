using Google.Protobuf;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Runtime.ScreenSaver;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.DataAssistor;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Models.Cores;
using VirtualPaper.ScreenSaver.Runtime;
using System.Text.Json;

namespace VirtualPaper.Core.Test.T_ScrSreen;

[TestClass]
public class ScreenSaverDisplayTests {
    [TestMethod]
    public void AllDisplays_PreservePhysicalBoundsIncludingNegativeCoordinates() {
        var targets = Layout().GetTargets();
        Assert.HasCount(2, targets);
        Assert.IsTrue(targets.All(target => target.PlayContent));
        Assert.AreEqual((-2560, -300, 2560, 1440), (targets[1].Display.X, targets[1].Display.Y, targets[1].Display.Width, targets[1].Display.Height));
    }

    [TestMethod]
    public void SelectedDisplay_DisconnectFallsBackWithoutChangingChoice_AndReconnectRestoresIt() {
        var options = new ScreenSaverDisplayOptions { Mode = ScreenSaverDisplayMode.Selected, MonitorDeviceId = "SIDE" };
        var layout = Layout() with { Options = options };
        var targets = layout.GetTargets();
        Assert.IsTrue(targets.Single(target => target.Display.DeviceId == "side").PlayContent);
        Assert.IsFalse(targets.Single(target => target.Display.IsPrimary).PlayContent);
        var disconnected = layout with { Displays = [layout.Displays[0]] };
        Assert.IsTrue(disconnected.GetTargets().Single().PlayContent);
        Assert.AreEqual("SIDE", disconnected.Options.MonitorDeviceId);
        Assert.IsTrue(layout.GetTargets().Single(target => target.Display.DeviceId == "side").PlayContent);
    }

    [TestMethod]
    public void InvalidAndDuplicateDisplays_AreIgnored_AndMissingPrimaryUsesFirstConnected() {
        var valid = new ScreenSaverDisplay { DeviceId = "side", Width = 100, Height = 200 };
        var layout = new ScreenSaverDisplayLayout {
            Options = new() { Mode = ScreenSaverDisplayMode.Selected },
            Displays = [new() { DeviceId = "invalid", Width = 0, Height = 100 }, valid,
                valid with { DeviceId = "SIDE", Width = 200 }, new() { Width = 100, Height = 100 }],
        };
        var target = layout.GetTargets().Single();
        Assert.AreSame(valid, target.Display);
        Assert.IsTrue(target.PlayContent);
        Assert.IsEmpty((layout with { Displays = [] }).GetTargets());
    }

    [TestMethod]
    public void DisplaySettings_KeepOldDefaultsAndRoundTripAcrossJsonRpcAndIpc() {
        var old = JsonSerializer.Deserialize("{}", SettingsContext.Default.Settings)!;
        Assert.AreEqual(new ScreenSaverDisplayOptions(), old.ScreenSaverDisplay);
        old.ScreenSaverDisplay = new() { Mode = ScreenSaverDisplayMode.Selected, MonitorDeviceId = "side" };
        var saved = JsonSerializer.Deserialize(JsonSerializer.Serialize(old, SettingsContext.Default.Settings), SettingsContext.Default.Settings)!;
        Assert.AreEqual(old.ScreenSaverDisplay, saved.ScreenSaverDisplay);
        var wire = Grpc_SettingsData.Parser.ParseFrom(DataAssist.SettingsToGrpc(old).ToByteArray());
        Assert.AreEqual(old.ScreenSaverDisplay, DataAssist.GrpcToSettings(wire).ScreenSaverDisplay);
        wire.ScreenSaverDisplay = null;
        Assert.AreEqual(new ScreenSaverDisplayOptions(), DataAssist.GrpcToSettings(wire).ScreenSaverDisplay);
        old.ScreenSaverDisplay = new() { Mode = (ScreenSaverDisplayMode)999, MonitorDeviceId = " side " };
        Assert.AreEqual(new ScreenSaverDisplayOptions { MonitorDeviceId = "side" }, old.ScreenSaverDisplay);
        var command = new VirtualPaperScreenSaverDisplaysCmd { Layout = Layout() };
        var restored = JsonSerializer.Deserialize(JsonSerializer.Serialize(command, IpcMessageContext.Default.IpcMessage), IpcMessageContext.Default.IpcMessage);
        Assert.IsInstanceOfType<VirtualPaperScreenSaverDisplaysCmd>(restored);
        CollectionAssert.AreEqual(command.Layout.Displays, ((VirtualPaperScreenSaverDisplaysCmd)restored).Layout.Displays);
    }

    [TestMethod]
    public async Task ContentBatch_PreparesScreensInParallel_AndWaitsForAllBeforeResuming() {
        var data = new StartArgsWeb();
        var first = new TestView(); var second = new TestView();
        var batch = new ScreenSaverContentBatch([first, second], data);
        Task<bool> preparing = batch.PrepareAsync(default);
        Assert.AreEqual(1, first.Loads); Assert.AreEqual(1, second.Loads);
        first.Ready.SetResult(true);
        Assert.IsFalse(preparing.IsCompleted);
        Assert.IsEmpty(first.ResumedAt);
        second.Ready.SetResult(true);
        Assert.IsTrue(await preparing);
        Assert.IsEmpty(second.ResumedAt);
        await batch.ResumeAsync(default);
        CollectionAssert.AreEqual(new[] { 0d }, first.ResumedAt);
        CollectionAssert.AreEqual(new[] { 0d }, second.ResumedAt);
    }

    [TestMethod]
    public async Task ContentBatch_ReconnectedScreenUsesCurrentVideoPosition_WithoutReloadingExistingScreen() {
        var data = new StartArgsWeb { RuntimeType = "RVideo" };
        var existing = new TestView { DisplayedData = data, IsPlaybackStarted = true, Position = 42.25 };
        var connected = new TestView();
        connected.Ready.SetResult(true);
        var batch = new ScreenSaverContentBatch([existing, connected], data);
        Assert.IsTrue(await batch.PrepareAsync(default));
        await batch.ResumeAsync(default);
        Assert.AreEqual(0, existing.Loads);
        Assert.IsEmpty(existing.ResumedAt);
        CollectionAssert.AreEqual(new[] { 42.25 }, connected.ResumedAt);
    }

    [TestMethod]
    public async Task ContentBatch_FailureOrCancellation_DoesNotResumePartiallyPreparedScreens() {
        var first = new TestView(); var failed = new TestView();
        first.Ready.SetResult(true); failed.Ready.SetResult(false);
        var batch = new ScreenSaverContentBatch([first, failed], new());
        Assert.IsFalse(await batch.PrepareAsync(default));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => batch.ResumeAsync(default));
        Assert.IsEmpty(first.ResumedAt);
        var pending = new TestView();
        using var cancellation = new CancellationTokenSource();
        Task<bool> loading = new ScreenSaverContentBatch([pending], new()).PrepareAsync(cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => loading);
        Assert.IsEmpty(pending.ResumedAt);
    }

    [TestMethod]
    public async Task ContentBatch_TopologyChangeAfterPreparation_StillStartsRetainedPreparedScreens() {
        var data = new StartArgsWeb();
        var prepared = new TestView { DisplayedData = data };
        var added = new TestView();
        added.Ready.SetResult(true);
        var batch = new ScreenSaverContentBatch([prepared, added], data);
        Assert.IsTrue(await batch.PrepareAsync(default));
        Assert.AreEqual(0, prepared.Loads);
        await batch.ResumeAsync(default);
        CollectionAssert.AreEqual(new[] { 0d }, prepared.ResumedAt);
        CollectionAssert.AreEqual(new[] { 0d }, added.ResumedAt);
    }

    [TestMethod]
    public async Task ContentBatch_AlreadyPlayingScreens_AreNotReloadedOrRestarted() {
        var data = new StartArgsWeb();
        var first = new TestView { DisplayedData = data, IsPlaybackStarted = true };
        var second = new TestView { DisplayedData = data, IsPlaybackStarted = true };
        var batch = new ScreenSaverContentBatch([first, second], data);
        Assert.IsTrue(await batch.PrepareAsync(default));
        await batch.ResumeAsync(default);
        Assert.AreEqual(0, first.Loads);
        Assert.AreEqual(0, second.Loads);
        Assert.IsEmpty(first.ResumedAt);
        Assert.IsEmpty(second.ResumedAt);
    }

    [TestMethod]
    public async Task ContentBatch_CancelAfterPreparation_DoesNotStartAnyScreen() {
        var view = new TestView();
        view.Ready.SetResult(true);
        var batch = new ScreenSaverContentBatch([view], new());
        using var cancellation = new CancellationTokenSource();
        Assert.IsTrue(await batch.PrepareAsync(cancellation.Token));
        cancellation.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => batch.ResumeAsync(cancellation.Token));
        Assert.IsFalse(view.IsPlaybackStarted);
        Assert.IsEmpty(view.ResumedAt);
    }

    private static ScreenSaverDisplayLayout Layout() => new() { Displays = [
        new() { DeviceId = "main", Width = 1920, Height = 1080, IsPrimary = true },
        new() { DeviceId = "side", X = -2560, Y = -300, Width = 2560, Height = 1440 },
    ] };

    private sealed class TestView : IScreenSaverContentView {
        public StartArgsWeb? DisplayedData { get; set; }
        public bool IsPlaybackStarted { get; set; }
        public TaskCompletionSource<bool> Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Loads;
        public double Position;
        public List<double> ResumedAt { get; } = [];
        public async Task<bool> ShowContentAsync(StartArgsWeb data, CancellationToken token) {
            Loads++;
            bool ready = await Ready.Task.WaitAsync(token);
            if (ready) DisplayedData = data;
            return ready;
        }
        public Task<double> GetVideoPositionAsync() => Task.FromResult(Position);
        public Task ResumeAsync(double position) { ResumedAt.Add(position); IsPlaybackStarted = true; return Task.CompletedTask; }
    }
}
