using System.Text.Json.Serialization;
using VirtualPaper.Common.Utils.Storage.Adapter;
using VirtualPaper.Core.Test.Infrastructure;
using VirtualPaper.Cores.SystemAudio;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services;

namespace VirtualPaper.Core.Test.T_SystemAudio;

[TestClass]
[DoNotParallelize]
public class SystemAudioSettingsWriteTests {
    [TestMethod]
    public async Task InFlightGeneralSave_CannotPublishOldConsentAfterRevocation() {
        using var environment = new WorkflowEnvironment();
        var saver = new PausedSettingsSaver();
        var settings = new UserSettingsService(environment.Monitors.Object, saver, _ => { });
        var backend = new FakeAudioBackend();
        using var audio = new SystemAudioCaptureService(settings, backend);
        await audio.SetEnabledAsync(true);
        await backend.NextRunAsync();
        saver.Armed = true;
        var generalSave = Task.Run(settings.Save<ISettings>);
        Task? revoking = null;
        try {
            await saver.FirstWrite.Task.WaitAsync(TimeSpan.FromSeconds(5));
            revoking = Task.Run(() => audio.SetEnabledAsync(false));
            await backend.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(100);
            Assert.IsFalse(audio.Current.Enabled);
            Assert.IsFalse(revoking.IsCompleted, "The new save bypassed the older settings write.");
        }
        finally { saver.ReleaseWrite.TrySetResult(); }
        await generalSave;
        if (revoking != null) await revoking;
        Assert.IsFalse(saver.LastPublishedConsent);
        Assert.IsFalse(settings.Settings.SystemAudioCaptureEnabled);
    }

    private sealed class PausedSettingsSaver : IJsonSaver {
        private readonly JsonSaverWrapper _inner = new();
        public bool Armed;
        public bool LastPublishedConsent;
        public TaskCompletionSource FirstWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public T Load<T>(string path, JsonSerializerContext context) => _inner.Load<T>(path, context);
        public void Save<T>(string path, T data, JsonSerializerContext context) {
            if (!Armed || data is not ISettings profile) { _inner.Save(path, data, context); return; }
            // 模拟已经序列化好的旧快照，在发布文件前暂停
            bool snapshot = profile.SystemAudioCaptureEnabled;
            if (snapshot) {
                FirstWrite.TrySetResult();
                ReleaseWrite.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            }
            LastPublishedConsent = snapshot;
        }
    }
}
