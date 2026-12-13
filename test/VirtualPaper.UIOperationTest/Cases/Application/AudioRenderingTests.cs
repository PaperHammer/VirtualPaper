using System.Drawing;
using System.Drawing.Imaging;
using System.Media;
using System.Text.Json;
using System.Windows.Automation;
using GrpcDotNetNamedPipes;
using VirtualPaper.Common;
using VirtualPaper.Common.Events;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Grpc.Service.SystemAudio;
using VirtualPaper.Grpc.Service.WallpaperControl;
using VirtualPaper.UIOperationTest.Infrastructure;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Cases;

// 仅由显式 SystemAudio 验收调用，沿用真实许可、Core 和三个生产渲染入口
internal static class AudioRenderingTests {
    internal static async Task RunAsync(UiTestContext context, AppProcessSession session, SoundPlayer tone) {
        string source = Path.Combine(context.Root, "audio-render.png");
        using (var image = new Bitmap(640, 360)) {
            using var graphics = Graphics.FromImage(image);
            graphics.Clear(Color.FromArgb(16, 24, 32));
            image.Save(source, ImageFormat.Png);
        }
        var fixture = await WallpaperFixture.ImportAsync(session, source);
        await fixture.ApplyAsync();
        await Task.Run(() => {
            ApplicationUi.Invoke(ApplicationUi.Find(fixture.Root, "Library.DisplayControls"));
            ApplicationUi.Invoke(ApplicationUi.Find(fixture.Root, "Library.AdjustWallpaper", visible: true));
            ApplicationUi.DismissFlyout(fixture.Ui.MainWindowHandle);
            var adjust = ApplicationUi.FindWindow(fixture.Ui.Id, "GeneralEffect.Apply");
            ConfigureSpectrum(adjust);
            ApplicationUi.Invoke(ApplicationUi.Find(adjust, "GeneralEffect.Apply"));
            ApplicationUi.WaitUntilGone(adjust, "GeneralEffect.Apply");
        });

        void ConfigureSpectrum(AutomationElement window, int style = 1, int position = 1, int color = 5) {
            var options = ApplicationUi.Find(window, "GeneralEffect.SpectrumOptions");
            ApplicationUi.Expand(options);
            var toggle = (TogglePattern)ApplicationUi.Find(window, "GeneralEffect.SpectrumEnabled", visible: true).GetCurrentPattern(TogglePattern.Pattern);
            if (toggle.Current.ToggleState != ToggleState.On) toggle.Toggle();
            ApplicationUi.SelectComboIndex(ApplicationUi.Find(window, "GeneralEffect.SpectrumStyle", visible: true), style, new SpectrumStyleProperty().Items.Count);
            ApplicationUi.SelectComboIndex(ApplicationUi.Find(window, "GeneralEffect.SpectrumPosition", visible: true), position, 3);
            ApplicationUi.SelectComboIndex(ApplicationUi.Find(window, "GeneralEffect.SpectrumColor", visible: true), color, 8);
            foreach (var (name, value) in new[] { ("SpectrumIntensity", 100d), ("SpectrumSize", 100d), ("SpectrumSensitivity", 200d) }) {
                var slider = ApplicationUi.Find(window, "GeneralEffect." + name, visible: true);
                ((RangeValuePattern)slider.GetCurrentPattern(RangeValuePattern.Pattern)).SetValue(value);
            }
            ApplicationUi.DismissFlyout(window.Current.NativeWindowHandle);
        }
        var rpc = new Grpc_WallpaperControlService.Grpc_WallpaperControlServiceClient(new NamedPipeChannel(".", Constants.CoreField.GrpcPipeServerName));
        var monitor = await rpc.GetRunMonitorByWallpaperAsync(new Grpc_GetMonitorRequest { WpUid = fixture.Data.WallpaperUid });
        string folder = Path.Combine(Constants.CommonPaths.LogDir, "UIOperation", "audio-rendering");
        Directory.CreateDirectory(folder);
        async Task CaptureDesktop(string path) => await rpc.TakeScreenshotAsync(new Grpc_WallpaperScreenshotRequest {
            MonitorId = monitor.DeviceId, SavePath = path
        }, deadline: DateTime.UtcNow.AddSeconds(10));
        await VerifyResponseAsync("desktop", CaptureDesktop);
        // 用户已在隐私页明确同意；暂停时撤回许可也必须清除已绘制的频谱
        var audio = new Grpc_SystemAudioService.Grpc_SystemAudioServiceClient(new NamedPipeChannel(".", Constants.CoreField.GrpcPipeServerName));
        try {
            tone.PlayLooping();
            await AppProcessSession.WaitAsync(async () => {
                string path = Path.Combine(folder, "before-paused-revoke.png");
                await CaptureDesktop(path);
                return RenderingTests.Difference(Path.Combine(folder, "desktop-silent.png"), path) > .01;
            }, "Spectrum is visible before pausing");
            await SendPlayerMessageAsync(new VirtualPaperSuspendCmd());
            await audio.SetEnabledAsync(new() { Enabled = false });
            await AppProcessSession.WaitAsync(async () => {
                var state = await audio.GetStateAsync(new());
                string path = Path.Combine(folder, "paused-revoked.png");
                await CaptureDesktop(path);
                return !state.Enabled && state.Rms == 0 && state.Spectrum.All(value => value == 0)
                    && RenderingTests.Difference(Path.Combine(folder, "desktop-silent.png"), path) < .01;
            }, "Revoking consent clears the spectrum while playback is paused");
        }
        finally {
            tone.Stop();
            await audio.SetEnabledAsync(new() { Enabled = true });
            await SendPlayerMessageAsync(new VirtualPaperResumeCmd());
        }
        await VerifyResponseAsync("desktop-after-paused-revoke", CaptureDesktop);
        context.Evidence["PausedRendererConsentRevokeClearAndResumeVerified"] = true;

        async Task SendPlayerMessageAsync(IpcMessage message) => await rpc.SendMessageWallpaperAsync(new Grpc_WallpaperMessageRequest {
            MonitorId = monitor.DeviceId, Msg = JsonSerializer.Serialize(message, IpcMessageContext.Default.IpcMessage)
        });
        Task Effect<T>(string property, T value) => SendPlayerMessageAsync(new VirtualPaperGeneralEffect {
            EffectValue = new EffectValueChanged<T> { PropertyName = property, Value = value }
        });
        var atmospheres = new List<string>();
        try {
            await Effect(nameof(UniverseCostumise.SpectrumEnabled), false);
            await Effect(nameof(UniverseCostumise.AtmosphereMusicReactive), true);
            await Effect(nameof(UniverseCostumise.AtmosphereIntensity), 75d);
            tone.PlayLooping();
            foreach (var effect in Enum.GetValues<AtmosphereEffect>().Where(effect => effect is not (AtmosphereEffect.None or AtmosphereEffect.Spectrum))) {
                await Effect(nameof(UniverseCostumise.Atmosphere), (int)effect);
                await Effect(nameof(UniverseCostumise.AtmosphereStyle), 0);
                await Task.Delay(750);
                string path = Path.Combine(folder, "atmosphere-" + effect + "-rhythmic.png");
                await AppProcessSession.WaitAsync(async () => {
                    await CaptureDesktop(path);
                    return RenderingTests.Difference(Path.Combine(folder, "desktop-silent.png"), path) > .01;
                }, effect + " renders with real rhythmic playback and without spectrum bars");
                atmospheres.Add(effect.ToString());
            }
        }
        finally {
            tone.Stop();
            await Effect(nameof(UniverseCostumise.Atmosphere), (int)AtmosphereEffect.None);
            await Effect(nameof(UniverseCostumise.AtmosphereMusicReactive), false);
            await Effect(nameof(UniverseCostumise.SpectrumEnabled), true);
        }
        context.Evidence["AtmosphereRenderSmokeWithRhythmicPlayback"] = atmospheres;
        // 两个真实库条目使用相同的已保存频谱设置，验证模式切换后音频桥接仍继续工作
        string secondSource = Path.Combine(context.Root, "audio-loop-second.png");
        File.Copy(source, secondSource);
        var second = await rpc.CreateMetadataBasicAsync(new() { FilePath = secondSource, FType = (Grpc_FileType)FileType.FImage });
        var firstArgs = JsonSerializer.Deserialize((await rpc.GetPlayerStartArgsInRunningAsync(new() { MonitorId = monitor.DeviceId })).Data,
            StartArgsWebContext.Default.StartArgsWeb)!;
        // 实际应用后由主控建立运行配置；单纯查询元数据不会创建尚不存在的配置
        Check((await rpc.SetWallpaperAsync(new() { MonitorId = monitor.DeviceId, WpPlayerData = new() {
            WallpaperUid = second.WallpaperUid, FilePath = second.FilePath, FolderPath = second.FolderPath,
            RType = (Grpc_RuntimeType)RuntimeType.RImage
        } })).IsFinished, "Second audio fixture did not apply");
        var secondArgs = JsonSerializer.Deserialize((await rpc.GetPlayerStartArgsInRunningAsync(new() { MonitorId = monitor.DeviceId })).Data,
            StartArgsWebContext.Default.StartArgsWeb)!;
        File.Copy(firstArgs.WpEffectFilePathUsing!, secondArgs.WpEffectFilePathUsing!, overwrite: true);
        var store = new WallpaperLoopStore();
        var originalGroups = await store.LoadAsync();
        var group = new WallpaperLoopGroup { Name = "Audio rendering acceptance", WallpaperUids = [fixture.Data.WallpaperUid, second.WallpaperUid] };
        try {
            await store.SaveAsync([.. originalGroups, group]);
            await rpc.RefreshWallpaperLoopGroupsAsync(new());
            Check((await rpc.StartWallpaperLoopAsync(new() { MonitorId = monitor.DeviceId, GroupId = group.Id, IntervalSeconds = 60 })).IsFinished,
                "Audio loop did not start");
            string before = (await rpc.GetWallpaperLoopStateAsync(new() { MonitorId = monitor.DeviceId })).WallpaperUid;
            Check((await rpc.NextWallpaperLoopAsync(new() { MonitorId = monitor.DeviceId })).IsFinished, "Audio loop did not advance");
            Check((await rpc.GetWallpaperLoopStateAsync(new() { MonitorId = monitor.DeviceId })).WallpaperUid != before,
                "Audio loop did not change its member");
            await VerifyResponseAsync("loop-after-next", CaptureDesktop);
            context.Evidence["SpectrumContinuesAfterLoopSwitch"] = true;
        }
        finally {
            await rpc.StopWallpaperLoopAsync(new() { MonitorId = monitor.DeviceId });
            await store.SaveAsync(originalGroups);
        }

        await Task.Run(() => {
            WallpaperLibraryTests.OpenItemMenu(fixture.Ui.MainWindowHandle, fixture.Root,
                fixture.Data.WallpaperUid, "Library.Item.Preview");
            ApplicationUi.Find(fixture.Root, "Wallpaper.CreateType", visible: true);
            ApplicationUi.Invoke(ApplicationUi.Find(fixture.Root, "PrimaryButton", visible: true));
        });
        AutomationElement? preview = null;
        await AppProcessSession.WaitAsync(() => Task.Run(() => {
            preview = AutomationElement.RootElement.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ProcessIdProperty, fixture.Ui.Id)).Cast<AutomationElement>()
                .SingleOrDefault(window => !window.Current.IsOffscreen && window.Current.Name.Contains("(Preview)", StringComparison.Ordinal));
            return preview != null;
        }), "Owned ordinary preview window");
        nint previewWindow = preview!.Current.NativeWindowHandle;
        // 普通预览使用自己的临时配置，显式在这个窗口启用，不借桌面开关假定已开启
        await Task.Run(() => ConfigureSpectrum(preview));
        await VerifyResponseAsync("preview", path => {
            WindowSnapshot.SaveVisible(previewWindow, path);
            return Task.CompletedTask;
        });
        var verifiedStyles = new List<int>();
        for (int style = 0; style < new SpectrumStyleProperty().Items.Count; style++) {
            await Task.Run(() => ConfigureSpectrum(preview, style, style % 3, (style + 7) % 8));
            await VerifyResponseAsync("preview-style-" + style, path => {
                WindowSnapshot.SaveVisible(previewWindow, path);
                return Task.CompletedTask;
            });
            verifiedStyles.Add(style);
        }
        context.Evidence["RealSpectrumStylesWithPositionAndColorChanges"] = verifiedStyles;
        await Task.Run(() => ((WindowPattern)preview.GetCurrentPattern(WindowPattern.Pattern)).Close());
        await Task.Run(() => {
            ApplicationUi.Select(ApplicationUi.Find(fixture.Root, "Library.Tab.ScreenSaver"));
            ApplicationUi.Expand(ApplicationUi.Find(fixture.Root, "ScreenSaver.Options"));
            foreach (string name in new[] { "ScreenSaver.ShowClock", "ScreenSaver.ShowDate", "ScreenSaver.ShowTitle" }) {
                var toggle = (TogglePattern)ApplicationUi.Find(fixture.Root, name).GetCurrentPattern(TogglePattern.Pattern);
                if (toggle.Current.ToggleState == ToggleState.On) toggle.Toggle();
            }
            ApplicationUi.Invoke(ApplicationUi.Find(fixture.Root, "ScreenSaver.Preview"));
        });
        System.Diagnostics.Process? saver = null;
        await AppProcessSession.WaitAsync(() => {
            saver ??= session.FindChild(Constants.ModuleName.ScrSaver);
            return Task.FromResult(saver != null && !saver.HasExited && DesktopPlayerWindow.FindVisibleTopLevels(saver.Id).Length != 0);
        }, "Audio screen saver preview starts");
        using var ownedSaver = saver!;
        nint saverWindow = 0;
        await VerifyResponseAsync("screensaver", path => {
            foreach (nint window in DesktopPlayerWindow.FindVisibleTopLevels(ownedSaver.Id)) {
                WindowSnapshot.SaveVisible(window, path);
                if (!File.Exists(path)) continue;
                using var image = new Bitmap(path);
                var pixel = image.GetPixel(image.Width / 2, image.Height / 2);
                if (Math.Abs(pixel.R - 16) + Math.Abs(pixel.G - 24) + Math.Abs(pixel.B - 32) < 12) {
                    saverWindow = window;
                    return Task.CompletedTask;
                }
            }
            throw new InvalidOperationException("Screen saver has not presented the audio fixture");
        });
        await ApplicationUi.WakeScreenSaverAsync(saverWindow, ownedSaver);
        Check(ownedSaver.ExitCode == 0, "Audio screen saver preview did not exit normally");
        context.Evidence["SystemAudioRenderedInDesktopPreviewAndScreenSaver"] = true;
        context.Evidence["AudioRenderArtifacts"] = folder;

        async Task VerifyResponseAsync(string name, Func<string, Task> capture) {
            Console.WriteLine("Verifying system audio rendering: " + name);
            string silent = Path.Combine(folder, name + "-silent.png"), active = Path.Combine(folder, name + "-active.png");
            string stopped = Path.Combine(folder, name + "-stopped.png");
            tone.Stop();
            await Task.Delay(1500);
            // 真实 WebView2 首帧可能晚于窗口创建，不接受黑帧或空文件
            await AppProcessSession.WaitAsync(async () => {
                try {
                    await capture(silent);
                    if (!File.Exists(silent)) return false;
                    using var image = new Bitmap(silent);
                    var pixel = image.GetPixel(image.Width / 2, image.Height / 2);
                    return Math.Abs(pixel.R - 16) + Math.Abs(pixel.G - 24) + Math.Abs(pixel.B - 32) < 12;
                }
                catch (InvalidOperationException) { return false; }
            }, name + " wallpaper pixels are ready");
            try {
                tone.PlayLooping();
                await AppProcessSession.WaitAsync(async () => {
                    await capture(active);
                    return RenderingTests.Difference(silent, active) > .01;
                }, name + " spectrum responds to real system audio");
            }
            finally { tone.Stop(); }
            await AppProcessSession.WaitAsync(async () => {
                await capture(stopped);
                return RenderingTests.Difference(silent, stopped) < .01;
            }, name + " spectrum clears after silence");
        }
    }
}
