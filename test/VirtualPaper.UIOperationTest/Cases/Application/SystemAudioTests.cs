using System.Media;
using System.Windows.Automation;
using Google.Protobuf.WellKnownTypes;
using GrpcDotNetNamedPipes;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Grpc.Service.SystemAudio;
using VirtualPaper.UIOperationTest.Infrastructure;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Cases;

internal static class SystemAudioTests {
    public static async Task RunAsync(UiTestContext context) {
        var rpc = new Grpc_SystemAudioService.Grpc_SystemAudioServiceClient(
            new NamedPipeChannel(".", Constants.CoreField.GrpcPipeServerName));
        using var tone = CreateTone();
        using var player = new SoundPlayer(tone);
        player.Load();
        await using (var session = new AppProcessSession()) {
            await session.StartAsync();
            var root = await OpenPrivacyAsync(session);
            Check(!(await ReadAsync()).Enabled, "Opening Privacy enabled capture without consent");
            await ConsentAsync(root, allow: false);
            Check(!(await ReadAsync()).Enabled, "Cancelling consent enabled capture");
            await ConsentAsync(root, allow: true);
            await AppProcessSession.WaitForJsonAsync(session.SettingsPath,
                json => json["SystemAudioCaptureEnabled"]?.GetValue<bool>() == true);
            try {
                player.PlayLooping();
                await AppProcessSession.WaitAsync(async () => {
                    var state = await ReadAsync();
                    context.Evidence["LastCaptureStatus"] = ((SystemAudioCaptureStatus)state.Status).ToString();
                    context.Evidence["PlaybackDevice"] = state.DeviceName;
                    return state.Enabled && state.Status == (int)SystemAudioCaptureStatus.Capturing && state.Peak > .0001f && state.Rms > 0;
                }, "Real system playback reaches the Core capture service");
            } finally { player.Stop(); }
            context.Evidence["SyntheticPlaybackCaptured"] = true;
            var frequencySamples = new List<object>();
            foreach (int frequency in new[] { 110, 800, 5000 }) {
                using var frequencyTone = CreateTone(frequency);
                using var frequencyPlayer = new SoundPlayer(frequencyTone);
                try {
                    frequencyPlayer.PlayLooping();
                    await AppProcessSession.WaitAsync(async () => {
                        var state = await ReadAsync();
                        if (!state.FeaturesAvailable || state.Spectrum.Count != 32) return false;
                        float expected = frequency < 250 ? state.Bass : frequency < 2000 ? state.Mid : state.Treble;
                        float other = frequency < 250 ? Math.Max(state.Mid, state.Treble)
                            : frequency < 2000 ? Math.Max(state.Bass, state.Treble) : Math.Max(state.Bass, state.Mid);
                        if (expected <= other || expected <= .001f) return false;
                        frequencySamples.Add(new { Frequency = frequency, state.Bass, state.Mid, state.Treble, Spectrum = state.Spectrum.ToArray() });
                        return true;
                    }, $"Real {frequency} Hz playback reaches its frequency band");
                }
                finally { frequencyPlayer.Stop(); }
            }
            context.Evidence["RealLowMidHighFrequencySamples"] = frequencySamples;
            using (var rhythm = CreateTone(rhythmic: true))
            using (var rhythmPlayer = new SoundPlayer(rhythm)) {
                rhythmPlayer.Load();
                await AudioRenderingTests.RunAsync(context, session, rhythmPlayer);
            }
            context.Evidence["RhythmicMultibandPlaybackUsedForRendering"] = true;
            root = await OpenPrivacyAsync(session);
            await Task.Delay(400);
            context.Evidence["SilentAfterTestTone"] = (await ReadAsync()).Status == (int)SystemAudioCaptureStatus.Silent;
            for (int visit = 0; visit < 3; visit++) {
                await Task.Run(() => {
                    ApplicationUi.Select(ApplicationUi.Find(root, "Settings.Tab.General"));
                    ApplicationUi.Select(ApplicationUi.Find(root, "Settings.Tab.Privacy"));
                    ApplicationUi.Find(root, "Settings.Privacy.Audio.Status", visible: true);
                });
                await session.CloseUiAsync();
                Check((await ReadAsync()).Enabled, "Closing UI unexpectedly revoked Core capture");
                root = await OpenPrivacyAsync(session);
            }
            await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(root, "Settings.Privacy.Audio.Manage")));
            await AssertDisabledAsync();
            await AppProcessSession.WaitForJsonAsync(session.SettingsPath,
                json => json["SystemAudioCaptureEnabled"]?.GetValue<bool>() == false);
            await Task.Delay(300);
            await AssertDisabledAsync();
            // 由真实同意弹窗重新允许，保留配置正常退出，再验证 Core 启动恢复
            await ConsentAsync(root, allow: true);
            await AppProcessSession.WaitForJsonAsync(session.SettingsPath,
                json => json["SystemAudioCaptureEnabled"]?.GetValue<bool>() == true);
            await session.StopAsync();
            session.RecordEvidence(context);
            Check(((string[])context.Evidence["RuntimeErrors"]!).Length == 0, "Audio session logged runtime errors");
            context.Evidence["FirstCoreProcessId"] = session.CoreId;
        }
        await using (var restarted = new AppProcessSession()) {
            await restarted.StartAsync(preserveProfile: true);
            await AppProcessSession.WaitAsync(async () => {
                var state = await ReadAsync();
                return state.Enabled && state.Status is (int)SystemAudioCaptureStatus.Silent or (int)SystemAudioCaptureStatus.Capturing;
            }, "Saved consent resumes capture after normal Core restart");
            var root = await OpenPrivacyAsync(restarted);
            await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(root, "Settings.Privacy.Audio.Manage")));
            await AssertDisabledAsync();
            await restarted.StopAsync();
            restarted.RecordEvidence(context);
            Check(((string[])context.Evidence["RuntimeErrors"]!).Length == 0, "Restarted audio session logged runtime errors");
        }
        context.Evidence["ExplicitConsentCancelAllowAndRevokeVerified"] = true;
        context.Evidence["UiReopenCycles"] = 3;
        context.Evidence["SavedConsentRestartAndNormalExitVerified"] = true;
        context.Evidence["HardwareCasesNotExercised"] = new[] { "Default device change", "Device unplug/replug", "No playback device", "OS access denied" };
        Check(!Directory.EnumerateFiles(Constants.CommonPaths.AppDataDir, "*", SearchOption.AllDirectories)
            .Any(path => Path.GetExtension(path).ToLowerInvariant() is ".wav" or ".pcm" or ".mp3" or ".flac"),
            "Audio capture left a recording in the isolated user profile");
        context.Evidence["NoAudioRecordingFiles"] = true;

        async Task<Grpc_SystemAudioState> ReadAsync() => await rpc.GetStateAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(2));
        async Task AssertDisabledAsync() => await AppProcessSession.WaitAsync(async () => {
            var state = await ReadAsync();
            return !state.Enabled && state.Status == (int)SystemAudioCaptureStatus.Disabled && state.Peak == 0 && state.Rms == 0
                && state.Bass == 0 && state.Mid == 0 && state.Treble == 0 && state.Spectrum.All(value => value == 0);
        }, "Revoking consent stops capture and clears both audio levels");
    }

    private static async Task<AutomationElement> OpenPrivacyAsync(AppProcessSession session) {
        var ui = await session.OpenUiAsync();
        return await Task.Run(() => {
            var root = AutomationElement.FromHandle(ui.MainWindowHandle);
            ApplicationUi.Select(ApplicationUi.Find(root, "App.Navigation.Settings"));
            ApplicationUi.Select(ApplicationUi.Find(root, "Settings.Tab.Privacy"));
            ApplicationUi.Find(root, "Settings.Privacy.Audio.Manage", visible: true);
            return root;
        });
    }

    private static Task ConsentAsync(AutomationElement root, bool allow) => Task.Run(() => {
        ApplicationUi.Invoke(ApplicationUi.Find(root, "Settings.Privacy.Audio.Manage"));
        var dialog = ApplicationUi.Find(root, "Settings.Privacy.Audio.Consent", visible: true);
        ApplicationUi.Invoke(ApplicationUi.Find(dialog, allow ? "PrimaryButton" : "CloseButton", visible: true));
        ApplicationUi.WaitUntilGone(root, "Settings.Privacy.Audio.Consent");
    });

    // 低音量合成音只存于内存，不保留采集到的原始音频
    private static MemoryStream CreateTone(int frequency = 440, bool rhythmic = false) {
        const int rate = 48000, channels = 2, bytesPerSample = 2;
        int samples = rate * (rhythmic ? 4 : 1);
        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true)) {
            writer.Write("RIFF"u8); writer.Write(36 + samples * channels * bytesPerSample); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)channels); writer.Write(rate);
            writer.Write(rate * channels * bytesPerSample); writer.Write((short)(channels * bytesPerSample));
            writer.Write((short)16); writer.Write("data"u8); writer.Write(samples * channels * bytesPerSample);
            for (int sample = 0; sample < samples; sample++) {
                double time = sample / (double)rate;
                // 低频鼓点、中频和弦、高频脉冲共同经过真实播放端点，不用合成 RPC 特征代替采集
                double signal = rhythmic
                    ? .012 * Math.Sin(2 * Math.PI * 110 * time) * Math.Exp(-(time % .5) * 18)
                        + .006 * (Math.Sin(2 * Math.PI * 440 * time) + Math.Sin(2 * Math.PI * 660 * time)) * (.6 + .4 * Math.Sin(2 * Math.PI * time))
                        + .004 * Math.Sin(2 * Math.PI * 5000 * time) * Math.Exp(-(time % .25) * 35)
                    : .02 * Math.Sin(2 * Math.PI * frequency * time);
                short value = (short)(short.MaxValue * signal);
                for (int channel = 0; channel < channels; channel++) writer.Write(value);
            }
        }
        stream.Position = 0;
        return stream;
    }
}
