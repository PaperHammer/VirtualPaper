using System.Drawing;
using System.Drawing.Imaging;
using System.Media;
using System.Windows.Automation;
using GrpcDotNetNamedPipes;
using VirtualPaper.Common;
using VirtualPaper.Grpc.Service.CommonModels;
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

        void ConfigureSpectrum(AutomationElement window) {
            var options = ApplicationUi.Find(window, "GeneralEffect.SpectrumOptions");
            ApplicationUi.Expand(options);
            var toggle = (TogglePattern)ApplicationUi.Find(window, "GeneralEffect.SpectrumEnabled", visible: true).GetCurrentPattern(TogglePattern.Pattern);
            if (toggle.Current.ToggleState != ToggleState.On) toggle.Toggle();
            ApplicationUi.SelectComboIndex(ApplicationUi.Find(window, "GeneralEffect.SpectrumStyle", visible: true), 1, new SpectrumStyleProperty().Items.Count);
            ApplicationUi.SelectComboIndex(ApplicationUi.Find(window, "GeneralEffect.SpectrumPosition", visible: true), 1, 3);
            ApplicationUi.SelectComboIndex(ApplicationUi.Find(window, "GeneralEffect.SpectrumColor", visible: true), 5, 8);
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
