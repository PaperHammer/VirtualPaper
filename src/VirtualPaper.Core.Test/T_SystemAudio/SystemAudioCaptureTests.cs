using System.Threading.Channels;
using Moq;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Cores.SystemAudio;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services.Interfaces;

namespace VirtualPaper.Core.Test.T_SystemAudio;

[TestClass]
public class SystemAudioCaptureTests {
    [TestMethod]
    public void DefaultAndRepeatedInitialization_NeverStartCaptureWithoutConsent() {
        var fixture = Create();
        using var service = fixture.Service;
        service.Initialize(); service.Initialize();
        Assert.IsFalse(service.Current.Enabled);
        Assert.AreEqual(SystemAudioCaptureStatus.Disabled, service.Current.Status);
        Assert.AreEqual(0, fixture.Backend.Runs);
        fixture.Settings.Verify(value => value.Save<ISettings>(), Times.Never);
    }

    [TestMethod]
    public async Task ExplicitEnable_PersistsBeforeStarting_AndDoesNotCreateDuplicateSessions() {
        var fixture = Create();
        using var service = fixture.Service;
        fixture.Settings.Setup(value => value.Save<ISettings>()).Callback(() => Assert.AreEqual(0, fixture.Backend.Runs));
        await service.SetEnabledAsync(true);
        await fixture.Backend.NextRunAsync();
        service.Initialize(); service.Initialize();
        await service.SetEnabledAsync(true);
        Assert.IsTrue(fixture.Profile.SystemAudioCaptureEnabled);
        Assert.AreEqual(1, fixture.Backend.Runs);
        fixture.Settings.Verify(value => value.Save<ISettings>(), Times.Once);
    }

    [TestMethod]
    public async Task SavedConsent_StartsOnceWithoutPromptingOrSavingAgain() {
        var fixture = Create();
        fixture.Profile.SystemAudioCaptureEnabled = true;
        using var service = fixture.Service;
        service.Initialize();
        await fixture.Backend.NextRunAsync();
        service.Initialize();
        Assert.IsTrue(service.Current.Enabled);
        Assert.AreEqual(1, fixture.Backend.Runs);
        fixture.Settings.Verify(value => value.Save<ISettings>(), Times.Never);
    }

    [TestMethod]
    public async Task FailedEnablePersistence_DoesNotOpenAnAudioDevice() {
        var fixture = Create();
        using var service = fixture.Service;
        fixture.Settings.Setup(value => value.Save<ISettings>()).Throws(new IOException("Read only"));
        await Assert.ThrowsExactlyAsync<IOException>(() => service.SetEnabledAsync(true));
        Assert.IsFalse(fixture.Profile.SystemAudioCaptureEnabled);
        Assert.IsFalse(service.Current.Enabled);
        Assert.AreEqual(0, fixture.Backend.Runs);
    }

    [TestMethod]
    public async Task Revoke_ClearsImmediately_RejectsLateSamples_AndWaitsBeforeRestarting() {
        var fixture = Create();
        using var service = fixture.Service;
        await service.SetEnabledAsync(true);
        await fixture.Backend.NextRunAsync();
        fixture.Backend.Emit(new(true, SystemAudioCaptureStatus.Capturing, "Speakers", .8f, .5f));
        Assert.AreEqual(.8f, service.Current.Peak);
        fixture.Backend.HoldStop = true;
        try {
            var stopping = service.SetEnabledAsync(false);
            await fixture.Backend.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(stopping.IsCompleted);
            Assert.IsFalse(service.Current.Enabled);
            Assert.AreEqual(0f, service.Current.Peak);
            fixture.Backend.Emit(new(true, SystemAudioCaptureStatus.Capturing, "stale", 1, 1));
            Assert.AreEqual(SystemAudioCaptureStatus.Disabled, service.Current.Status);
            Assert.AreEqual(string.Empty, service.Current.DeviceName);
            var restarting = service.SetEnabledAsync(true);
            Assert.IsFalse(restarting.IsCompleted);
            fixture.Backend.ReleaseStop.TrySetResult();
            await stopping;
            await restarting;
            await fixture.Backend.NextRunAsync();
            Assert.AreEqual(2, fixture.Backend.Runs);
        }
        finally { fixture.Backend.ReleaseStop.TrySetResult(); fixture.Backend.HoldStop = false; }
    }

    [TestMethod]
    public async Task FailedRevocationSave_StillStopsAndClearsThisSession() {
        var fixture = Create();
        using var service = fixture.Service;
        await service.SetEnabledAsync(true);
        await fixture.Backend.NextRunAsync();
        fixture.Settings.Setup(value => value.Save<ISettings>()).Throws(new IOException("Read only"));
        await Assert.ThrowsExactlyAsync<IOException>(() => service.SetEnabledAsync(false));
        Assert.IsFalse(fixture.Profile.SystemAudioCaptureEnabled);
        Assert.IsFalse(service.Current.Enabled);
        Assert.AreEqual(0f, service.Current.Rms);
        Assert.AreEqual(0, fixture.Backend.Subscribers);
    }

    [TestMethod]
    [DataRow(SystemAudioCaptureStatus.NoDevice)]
    [DataRow(SystemAudioCaptureStatus.Blocked)]
    [DataRow(SystemAudioCaptureStatus.Silent)]
    public async Task DeviceStatusIsSeparateFromConsent_AndRecoveryKeepsOneSession(SystemAudioCaptureStatus status) {
        var fixture = Create();
        using var service = fixture.Service;
        await service.SetEnabledAsync(true);
        await fixture.Backend.NextRunAsync();
        fixture.Backend.Emit(new(true, status));
        Assert.IsTrue(service.Current.Enabled);
        Assert.AreEqual(status, service.Current.Status);
        fixture.Backend.Emit(new(true, SystemAudioCaptureStatus.Capturing, "New device", .25f, .1f));
        Assert.AreEqual("New device", service.Current.DeviceName);
        Assert.AreEqual(SystemAudioCaptureStatus.Capturing, service.Current.Status);
        Assert.AreEqual(1, fixture.Backend.Runs);
    }

    [TestMethod]
    public async Task Dispose_ReleasesCaptureSubscription_AndDoesNotRevokeSavedConsent() {
        var fixture = Create();
        await fixture.Service.SetEnabledAsync(true);
        await fixture.Backend.NextRunAsync();
        fixture.Service.Dispose(); fixture.Service.Dispose();
        Assert.IsFalse(fixture.Service.Current.Enabled);
        Assert.IsTrue(fixture.Profile.SystemAudioCaptureEnabled);
        Assert.AreEqual(0, fixture.Backend.Subscribers);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => fixture.Service.SetEnabledAsync(true));
    }

    [TestMethod]
    public async Task CancelledRequest_DoesNotSaveOrStartCapture() {
        var fixture = Create();
        using var service = fixture.Service;
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => service.SetEnabledAsync(true, cancelled.Token));
        Assert.AreEqual(0, fixture.Backend.Runs);
        fixture.Settings.Verify(value => value.Save<ISettings>(), Times.Never);
    }

    [TestMethod]
    public async Task CancellingCompletedEnableRequest_DoesNotCancelTheCaptureSession() {
        var fixture = Create();
        using var service = fixture.Service;
        using var request = new CancellationTokenSource();
        await service.SetEnabledAsync(true, request.Token);
        await fixture.Backend.NextRunAsync();

        request.Cancel();
        fixture.Backend.Emit(new(true, SystemAudioCaptureStatus.Capturing, "Speakers", .5f, .25f));

        Assert.IsFalse(fixture.Backend.CancellationObserved.Task.IsCompleted);
        Assert.IsTrue(service.Current.Enabled);
        Assert.AreEqual(.25f, service.Current.Rms);
        await service.SetEnabledAsync(false);
        Assert.IsTrue(fixture.Backend.CancellationObserved.Task.IsCompleted);
    }

    [TestMethod]
    public async Task CancelledDisableWait_StillRejectsLateSamples_AndWaitsForCleanupBeforeRestart() {
        var fixture = Create();
        using var service = fixture.Service;
        using var request = new CancellationTokenSource();
        await service.SetEnabledAsync(true);
        await fixture.Backend.NextRunAsync();
        fixture.Backend.HoldStop = true;
        Task? restarting = null;
        try {
            var stopping = service.SetEnabledAsync(false, request.Token);
            await fixture.Backend.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
            request.Cancel();
            await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => stopping);
            Assert.IsFalse(fixture.Profile.SystemAudioCaptureEnabled);
            fixture.Backend.Emit(new(true, SystemAudioCaptureStatus.Capturing, "stale", 1, 1));
            Assert.AreEqual(SystemAudioCaptureStatus.Disabled, service.Current.Status);
            Assert.AreEqual(0f, service.Current.Peak);

            restarting = service.SetEnabledAsync(true);
            Assert.IsFalse(restarting.IsCompleted);
            Assert.AreEqual(1, fixture.Backend.Runs);
        }
        finally { fixture.Backend.ReleaseStop.TrySetResult(); fixture.Backend.HoldStop = false; }
        await restarting!;
        await fixture.Backend.NextRunAsync();
        Assert.AreEqual(2, fixture.Backend.Runs);
        Assert.AreEqual(1, fixture.Backend.Subscribers);
        await service.SetEnabledAsync(false);
        Assert.AreEqual(0, fixture.Backend.Subscribers);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnexpectedBackendExit_PreservesConsent_AndClearsLevels(bool failure) {
        var fixture = Create();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new Mock<ISystemAudioBackend>();
        backend.Setup(value => value.RunAsync(It.IsAny<CancellationToken>())).Returns(() => {
            started.TrySetResult();
            return completion.Task;
        });
        using var service = new SystemAudioCaptureService(fixture.Settings.Object, backend.Object);
        await service.SetEnabledAsync(true);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        backend.Raise(value => value.StateChanged += null, backend.Object,
            new SystemAudioSnapshot(true, SystemAudioCaptureStatus.Capturing, "Speakers", .5f, .25f));
        Assert.AreEqual(.5f, service.Current.Peak);
        if (failure) completion.SetException(new IOException("Audio device failed"));
        else completion.SetResult();

        for (int i = 0; i < 250 && service.Current.Status != SystemAudioCaptureStatus.Unavailable; i++) await Task.Delay(20);
        Assert.AreEqual(SystemAudioCaptureStatus.Unavailable, service.Current.Status);
        Assert.IsTrue(service.Current.Enabled);
        Assert.IsTrue(fixture.Profile.SystemAudioCaptureEnabled);
        Assert.AreEqual(0f, service.Current.Peak);
        Assert.AreEqual(0f, service.Current.Rms);
        fixture.Settings.Verify(value => value.Save<ISettings>(), Times.Once);
        await service.SetEnabledAsync(false);
        backend.VerifyRemove(value => value.StateChanged -= It.IsAny<EventHandler<SystemAudioSnapshot>>(), Times.Once);
    }

    [TestMethod]
    public async Task ThrowingObserver_DoesNotInterruptCaptureOrOtherObservers() {
        var fixture = Create();
        using var service = fixture.Service;
        var observed = new List<SystemAudioSnapshot>();
        service.StateChanged += (_, _) => throw new InvalidOperationException("Observer failed");
        service.StateChanged += (_, _) => observed.Add(service.Current);

        await service.SetEnabledAsync(true);
        await fixture.Backend.NextRunAsync();
        fixture.Backend.Emit(new(true, SystemAudioCaptureStatus.Capturing, "Speakers", .5f, .25f));
        await service.SetEnabledAsync(false);

        CollectionAssert.AreEqual(new[] { SystemAudioCaptureStatus.Starting, SystemAudioCaptureStatus.Capturing, SystemAudioCaptureStatus.Disabled },
            observed.Select(value => value.Status).ToArray());
        Assert.AreEqual(.25f, observed[1].Rms);
        Assert.AreEqual(0, fixture.Backend.Subscribers);
    }

    [TestMethod]
    public async Task UnresponsiveDriver_DoesNotBlockShutdownIndefinitely_OrReviveState() {
        var fixture = Create();
        await fixture.Service.SetEnabledAsync(true);
        await fixture.Backend.NextRunAsync();
        fixture.Backend.HoldStop = true;
        try {
            await Task.Run(fixture.Service.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(fixture.Service.Current.Enabled);
            fixture.Backend.Emit(new(true, SystemAudioCaptureStatus.Capturing, Peak: 1));
            Assert.AreEqual(0f, fixture.Service.Current.Peak);
        }
        finally {
            fixture.Backend.ReleaseStop.TrySetResult();
            fixture.Backend.HoldStop = false;
            for (int i = 0; i < 100 && fixture.Backend.Subscribers != 0; i++) await Task.Delay(10);
            fixture.Service.Dispose();
        }
        Assert.AreEqual(0, fixture.Backend.Subscribers);
    }

    private static Fixture Create() {
        var profile = new Settings();
        var settings = new Mock<IUserSettingsService>();
        settings.SetupGet(value => value.Settings).Returns(profile);
        var backend = new FakeAudioBackend();
        return new(profile, settings, backend, new(settings.Object, backend));
    }
    private sealed record Fixture(Settings Profile, Mock<IUserSettingsService> Settings, FakeAudioBackend Backend, SystemAudioCaptureService Service);
}

internal sealed class FakeAudioBackend : ISystemAudioBackend {
    private EventHandler<SystemAudioSnapshot>? _changed;
    private readonly Channel<int> _runs = Channel.CreateUnbounded<int>();
    public event EventHandler<SystemAudioSnapshot>? StateChanged { add => _changed += value; remove => _changed -= value; }
    public int Subscribers => _changed?.GetInvocationList().Length ?? 0;
    public int Runs;
    public bool HoldStop;
    public TaskCompletionSource CancellationObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ReleaseStop { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Emit(SystemAudioSnapshot state) => _changed?.Invoke(this, state);
    public async Task NextRunAsync() { await _runs.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)); }
    public async Task RunAsync(CancellationToken token) {
        _runs.Writer.TryWrite(Interlocked.Increment(ref Runs));
        try { await Task.Delay(Timeout.Infinite, token); }
        finally {
            CancellationObserved.TrySetResult();
            if (HoldStop) await ReleaseStop.Task;
        }
    }
}
