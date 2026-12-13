using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using System.Windows.Automation;
using GrpcDotNetNamedPipes;
using VirtualPaper.Common;
using VirtualPaper.Common.Events;
using VirtualPaper.Common.Runtime.PlayerWeb;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Grpc.Service.CommonModels;
using VirtualPaper.Grpc.Service.MonitorManager;
using VirtualPaper.Grpc.Service.WallpaperControl;
using VirtualPaper.UIOperationTest.Infrastructure;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Cases;

internal static class RenderingTests {
    public static async Task RunAsync(UiTestContext context) {
        string core = Environment.GetEnvironmentVariable("VIRTUALPAPER_TEST_CORE_EXE")!;
        string model = Path.Combine(Path.GetDirectoryName(core)!, Constants.WorkingDir.ML_DepthEstimate_AI_Models,
            "depth_anything_v2_vits_dynamic.onnx");
        Check(File.Exists(model), "Real depth model must already be installed: " + model);
        string source = Path.Combine(context.Root, "render-fixture.png");
        WriteScene(source);
        await using var session = new AppProcessSession();
        await session.StartAsync(settings => settings.AiUseNoticeVersion = 0);
        context.Evidence["CoreProcessId"] = session.CoreId;
        var fixture = await WallpaperFixture.ImportAsync(session, source);
        await fixture.ApplyAsync(depth: true, beforeWait: () => {
            var notice = ApplicationUi.Find(fixture.Root, "AiUseNotice.Dialog", visible: true);
            Check(Directory.GetFiles(fixture.Data.FolderPath, "depth-*.png", SearchOption.AllDirectories).Length == 0,
                "Depth inference ran before the AI notice was acknowledged");
            ApplicationUi.Invoke(ApplicationUi.Find(notice, "PrimaryButton", visible: true));
            ApplicationUi.WaitUntilGone(fixture.Root, "AiUseNotice.Dialog");
        });
        await AppProcessSession.WaitForJsonAsync(session.SettingsPath, json => json["AiUseNoticeVersion"]?.GetValue<int>() == 1);
        context.Evidence["AiNoticeAcceptedBeforeDepthGeneration"] = true;
        await AppProcessSession.WaitForJsonAsync(Constants.CommonPaths.WallpaperLayoutPath,
            json => json.AsArray().Count == 1 && json[0]?["RType"]?.GetValue<string>() == "RImage3D");
        string runtimePath = Directory.GetFiles(fixture.Data.FolderPath, Constants.Field.WpRuntimeDataFileName, SearchOption.AllDirectories).Single();
        using var runtime = JsonDocument.Parse(await File.ReadAllTextAsync(runtimePath));
        string storedDepthPath = runtime.RootElement.GetProperty("DepthFilePath").GetString()!;
        Check(!Path.IsPathRooted(storedDepthPath), "The installed depth metadata contains an absolute path");
        string depthPath = Path.GetFullPath(storedDepthPath, Path.GetDirectoryName(runtimePath)!);
        Check(File.Exists(depthPath), "Actual depth model did not produce its cache");
        using (var depth = new Bitmap(depthPath)) {
            Check(depth.Width > 0 && depth.Height > 0, "Depth cache is not a readable image");
            context.Evidence["DepthDimensions"] = $"{depth.Width}x{depth.Height}";
        }
        System.Diagnostics.Process? player = null;
        await AppProcessSession.WaitAsync(() => {
            player ??= session.FindChild("VirtualPaper.PlayerWeb.exe");
            return Task.FromResult(player != null && !player.HasExited && DesktopPlayerWindow.Find(player.Id, out _) != 0);
        }, "Real 3D player desktop attachment");
        using var owned = player!;
        context.Evidence["PlayerProcessId"] = owned.Id;
        await Task.Run(() => {
            using var foreground = ApplicationUi.Foreground(fixture.Ui.MainWindowHandle);
            fixture.Root.SetFocus();
            ApplicationUi.Invoke(ApplicationUi.Find(fixture.Root, "Library.DisplayControls"));
            var adjustButton = ApplicationUi.Find(fixture.Root, "Library.AdjustWallpaper", visible: true);
            adjustButton.SetFocus();
            ApplicationUi.Invoke(adjustButton);
            ApplicationUi.DismissFlyout(fixture.Ui.MainWindowHandle);
            var adjust = ApplicationUi.FindWindow(fixture.Ui.Id, "GeneralEffect.Apply");
            var options = ApplicationUi.Find(adjust, "GeneralEffect.ParallaxOptions");
            ApplicationUi.BringIntoView(options);
            ((ExpandCollapsePattern)options.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
            var auto = (TogglePattern)ApplicationUi.Find(adjust, "GeneralEffect.ParallaxAutoDrift", visible: true).GetCurrentPattern(TogglePattern.Pattern);
            if (auto.Current.ToggleState != ToggleState.On) auto.Toggle();
            ApplicationUi.DismissFlyout(adjust.Current.NativeWindowHandle);
            ApplicationUi.Invoke(ApplicationUi.Find(adjust, "GeneralEffect.Apply"));
            ApplicationUi.WaitUntilGone(adjust, "GeneralEffect.Apply");
        });
        var rpc = new Grpc_WallpaperControlService.Grpc_WallpaperControlServiceClient(new NamedPipeChannel(".", Constants.CoreField.GrpcPipeServerName));
        var monitor = await rpc.GetRunMonitorByWallpaperAsync(new Grpc_GetMonitorRequest { WpUid = fixture.Data.WallpaperUid });
        Check(!string.IsNullOrEmpty(monitor.DeviceId), "Applied 3D wallpaper has no monitor");
        string folder = Path.Combine(Constants.CommonPaths.LogDir, "UIOperation", "rendering");
        Directory.CreateDirectory(folder);
        async Task<string> Capture(string name) {
            string path = Path.Combine(folder, name + ".png");
            await rpc.TakeScreenshotAsync(new Grpc_WallpaperScreenshotRequest { MonitorId = monitor.DeviceId, SavePath = path },
                deadline: DateTime.UtcNow.AddSeconds(15));
            Check(File.Exists(path) && new FileInfo(path).Length > 1000, "Screenshot RPC produced no rendered image");
            return path;
        }
        async Task Send(IpcMessage message) => await rpc.SendMessageWallpaperAsync(new Grpc_WallpaperMessageRequest {
            MonitorId = monitor.DeviceId, Msg = JsonSerializer.Serialize(message, IpcMessageContext.Default.IpcMessage)
        });
        Task Effect<T>(string property, T value) => Send(new VirtualPaperGeneralEffect {
            EffectValue = new EffectValueChanged<T> { PropertyName = property, Value = value }
        });
        string first = string.Empty;
        await AppProcessSession.WaitAsync(async () => {
            first = await Capture("01-running");
            using var frame = new Bitmap(first);
            var samples = new[] { (.9, .1, Color.SkyBlue), (.73, .3, Color.ForestGreen), (.28, .5, Color.DarkSlateBlue) };
            return samples.All(sample => {
                var actual = frame.GetPixel((int)(sample.Item1 * frame.Width), (int)(sample.Item2 * frame.Height));
                return Math.Abs(actual.R - sample.Item3.R) + Math.Abs(actual.G - sample.Item3.G) + Math.Abs(actual.B - sample.Item3.B) < 45;
            });
        }, "Rendered scene preserves the fixture's sky, mountain and tree colors");
        double moving = 0;
        await AppProcessSession.WaitAsync(async () => {
            await Task.Delay(300);
            return (moving = Difference(first, await Capture("02-moving"))) > .2;
        }, "3D auto drift visibly changes rendered pixels");
        await Send(new VirtualPaperSuspendCmd());
        await Task.Delay(400);
        string paused = await Capture("03-paused");
        await Task.Delay(900);
        double stopped = Difference(paused, await Capture("04-still-paused"));
        Check(stopped < .02, $"Paused 3D scene continued moving: {stopped}");
        await Send(new VirtualPaperResumeCmd());
        double resumed = 0;
        await AppProcessSession.WaitAsync(async () => {
            await Task.Delay(300);
            return (resumed = Difference(paused, await Capture("05-resumed"))) > .2;
        }, "3D rendering resumes through the production playback hook");
        context.Evidence["RenderedPixelDifference"] = new { moving, stopped, resumed };
        // 通过真实 RPC 和桌面播放器检查景深，停掉漂移后再比较，避免把位移当成虚化
        await Effect(nameof(Picture3DCostumize.ParallaxAutoDrift), false);
        // 关闭鼠标视差会把残余位移归零，避免慢帧下漂移仍在收敛，改变后续截图基线
        await Effect(nameof(Picture3DCostumize.Parallax), false);
        await Task.Delay(1200);
        string sharp = await Capture("06-depth-off");
        await Effect(nameof(Picture3DCostumize.DepthOfFieldStrength), 100d);
        await Effect(nameof(Picture3DCostumize.DepthOfFieldFocus), 0d);
        await Effect(nameof(Picture3DCostumize.DepthOfFieldRange), 1d);
        await Effect(nameof(Picture3DCostumize.DepthOfField), true);
        double blurred = 0;
        await AppProcessSession.WaitAsync(async () =>
            (blurred = Difference(sharp, await Capture("07-depth-blur"))) > .2,
            "Depth blur changes actual rendered pixels");
        await Effect(nameof(Picture3DCostumize.DepthOfFieldStrength), 0d);
        await AppProcessSession.WaitAsync(async () => Difference(sharp, await Capture("08-zero-strength")) < .02,
            "Zero blur strength restores the sharp image");

        // 提示不是持久化效果：按住超过 1.2 秒仍显示，松开后延迟消失且还原原图
        await Effect(ParallaxProperties.DepthOfFieldGuideDragging, true);
        await Effect(ParallaxProperties.DepthOfFieldGuide, true);
        await Task.Delay(1350);
        Check(Difference(sharp, await Capture("09-guide-held")) > 1, "Focus guide expired while the pointer was held");
        await Effect(ParallaxProperties.DepthOfFieldGuideDragging, false);
        await AppProcessSession.WaitAsync(async () => Difference(sharp, await Capture("10-guide-expired")) < .02,
            "Focus guide disappears after pointer release");
        await Effect(nameof(Picture3DCostumize.DepthOfField), false);
        await AppProcessSession.WaitAsync(async () => Difference(sharp, await Capture("11-depth-disabled")) < .02,
            "Disabling depth blur leaves no guide or permanent image changes");
        context.Evidence["DepthOfFieldRenderAndGuideVerified"] = true;
        context.Evidence["DepthOfFieldPixelDifference"] = blurred;
        await VerifyOtherHostsAsync(context, session, fixture, rpc, monitor.DeviceId, folder);
        // 让真实播放器读取缺失的深度纹理，验证它回退到原图；不替换 JS 或模拟加载结果
        var runningArgs = await rpc.GetPlayerStartArgsInRunningAsync(new() { MonitorId = monitor.DeviceId });
        var fallbackArgs = JsonSerializer.Deserialize(runningArgs.Data, StartArgsWebContext.Default.StartArgsWeb)!;
        fallbackArgs.DepthFilePath = Path.Combine(Path.GetDirectoryName(fallbackArgs.FilePath!)!, "missing-depth-for-acceptance.png");
        Check(!File.Exists(fallbackArgs.DepthFilePath), "The missing-depth fixture unexpectedly exists");
        await NeutralColorAsync();
        await Effect(nameof(Picture3DCostumize.DepthOfField), false);
        await Task.Delay(750);
        string fallbackSharp = await Capture("16-fallback-sharp");
        try {
            await ReplaceResourcesAsync(JsonSerializer.Serialize(fallbackArgs, StartArgsWebContext.Default.StartArgsWeb));
            await NeutralColorAsync();
            await Effect(nameof(Picture3DCostumize.DepthOfField), true);
            // 内容就绪回执早于 CSS 淡入提交，等待最终像素，不把过渡中的透明度当成虚化
            await AppProcessSession.WaitAsync(async () => Difference(fallbackSharp, await Capture("17-missing-depth-fallback")) < .02,
                "Missing depth keeps the sharp original after its transition");
        }
        finally {
            await ReplaceResourcesAsync(runningArgs.Data);
            await NeutralColorAsync();
        }
        await AppProcessSession.WaitAsync(async () => {
            string recovered = await Capture("18-depth-recovered");
            return Difference(fallbackSharp, recovered) > .1
                && Difference(Path.Combine(folder, "14-desktop-saved-blur.png"), recovered) < .02;
        }, "Returning a valid depth texture restores the saved blur after its transition");
        context.Evidence["MissingDepthOriginalImageFallbackAndRecoveryVerified"] = true;
        await VerifyArrangementsAsync(context, session, rpc, folder);
        context.Evidence["RenderArtifacts"] = "logs/UIOperation/rendering";
        await session.StopAsync();
        session.RecordEvidence(context);
        var errors = (string[])context.Evidence["RuntimeErrors"]!;
        var expectedErrors = errors.Where(line => line.Contains("/missing-depth-for-acceptance.png", StringComparison.Ordinal)
            && line.Contains("net::ERR_FILE_NOT_FOUND", StringComparison.Ordinal)).ToArray();
        // 早期日志可能已轮转；仅豁免本次故障注入的指定资源，未知错误仍然失败
        Check(!errors.Except(expectedErrors).Any(), "Rendering logged unexpected runtime errors");
        context.Evidence["ExpectedMissingDepthResourceErrors"] = expectedErrors;
        context.Evidence["RealDepthInferenceRenderPauseResumeVerified"] = true;

        async Task NeutralColorAsync() {
            await Effect(nameof(Picture3DCostumize.TimeAtmoPerception), false);
            foreach (var (name, value) in new[] { ("Saturation", 1d), ("Hue", 0d), ("Brightness", 1d), ("Contrast", 1d) })
                await Effect(name, value);
        }

        async Task ReplaceResourcesAsync(string args) {
            string requestId = Guid.NewGuid().ToString("N");
            await Send(new VirtualPaperUpdateCmd { RequestId = requestId, Args = args });
            await AppProcessSession.WaitAsync(async () => {
                foreach (string log in Directory.GetFiles(Path.Combine(Constants.CommonPaths.LogDir, "Core"), "*.txt")) {
                    string contents = await AppProcessSession.ReadTextSharedAsync(log);
                    if (contents.Split('\n').Any(line => line.Contains(requestId, StringComparison.Ordinal)
                        && line.Contains("msg_wploaded", StringComparison.Ordinal) && line.Contains("\"Success\":true", StringComparison.Ordinal))) return true;
                }
                return false;
            }, "Player acknowledges the actual replacement textures");
        }
    }

    internal static double Difference(string left, string right) {
        using var a = new Bitmap(left); using var b = new Bitmap(right);
        Check(a.Size == b.Size && a.Width >= 256 && a.Height >= 144, "Invalid rendered dimensions");
        long difference = 0; int count = 0;
        for (int y = 0; y < a.Height; y += 8) for (int x = 0; x < a.Width; x += 8) {
            Color c = a.GetPixel(x, y), d = b.GetPixel(x, y);
            difference += Math.Abs(c.R - d.R) + Math.Abs(c.G - d.G) + Math.Abs(c.B - d.B);
            count += 3;
        }
        return (double)difference / count;
    }

    private static async Task VerifyArrangementsAsync(UiTestContext context, AppProcessSession session,
        Grpc_WallpaperControlService.Grpc_WallpaperControlServiceClient rpc, string folder) {
        var monitors = await new Grpc_MonitorManagerService.Grpc_MonitorManagerServiceClient(
            new NamedPipeChannel(".", Constants.CoreField.GrpcPipeServerName)).GetMonitorsAsync(new());
        var settings = await session.Settings.GetSettingsAsync(new());
        var original = settings.WallpaperArrangement;
        var samples = new List<object>();
        try {
            foreach (var arrangement in new[] { WallpaperArrangement.Duplicate, WallpaperArrangement.Expand, WallpaperArrangement.Per }) {
                // 沿用设置页的保存布局 → 主控重启链路，只修改本次隔离配置
                settings.WallpaperArrangement = (Grpc_WallpaperArrangement)(int)arrangement;
                await session.Settings.SetSettingsAsync(settings);
                Check((await rpc.RestartAllWallpapersAsync(new())).IsFinished, "Depth wallpaper failed to change layout: " + arrangement);
                var layouts = (await session.Settings.GetWallpaperLayoutsAsync(new())).WallpaperLayouts;
                Check(layouts.Count == (arrangement == WallpaperArrangement.Duplicate ? monitors.Monitors.Count : 1),
                    "Depth layout restored the wrong number of display targets");
                // 共享布局的截图 RPC 返回首个播放器；目标数量单独核对，不把它误记为逐屏截图
                foreach (var layout in layouts.Take(1)) {
                    string prefix = $"layout-{arrangement}-{samples.Count}";
                    async Task Effect<T>(string property, T value) => await rpc.SendMessageWallpaperAsync(new() {
                        MonitorId = layout.MonitorDeviceId,
                        Msg = JsonSerializer.Serialize<IpcMessage>(new VirtualPaperGeneralEffect {
                            EffectValue = new EffectValueChanged<T> { PropertyName = property, Value = value }
                        }, IpcMessageContext.Default.IpcMessage)
                    });
                    async Task<string> Capture(string suffix) {
                        string path = Path.Combine(folder, prefix + suffix + ".png");
                        await rpc.TakeScreenshotAsync(new() { MonitorId = layout.MonitorDeviceId, SavePath = path },
                            deadline: DateTime.UtcNow.AddSeconds(15));
                        return path;
                    }
                    await Effect(nameof(Picture3DCostumize.ParallaxAutoDrift), false);
                    await Effect(nameof(Picture3DCostumize.Parallax), false);
                    await Effect(nameof(Picture3DCostumize.DepthOfField), false);
                    await Task.Delay(1500);
                    string sharp = await Capture("-sharp");
                    await Effect(nameof(Picture3DCostumize.DepthOfFieldStrength), 100d);
                    await Effect(nameof(Picture3DCostumize.DepthOfFieldFocus), 0d);
                    await Effect(nameof(Picture3DCostumize.DepthOfFieldRange), 1d);
                    await Effect(nameof(Picture3DCostumize.DepthOfField), true);
                    double difference = 0;
                    await AppProcessSession.WaitAsync(async () => (difference = Difference(sharp, await Capture("-blur"))) > .1,
                        $"Depth blur renders on {arrangement} target {layout.MonitorDeviceId}");
                    samples.Add(new { Arrangement = arrangement.ToString(), Targets = layouts.Count, layout.MonitorDeviceId, Difference = difference });
                }
            }
        }
        finally {
            settings.WallpaperArrangement = original;
            await session.Settings.SetSettingsAsync(settings);
        }
        context.Evidence["ConnectedDisplaysForDepthLayoutTest"] = monitors.Monitors.Count;
        context.Evidence["DepthLayoutRenderSamples"] = samples;
    }

    private static async Task VerifyOtherHostsAsync(UiTestContext context, AppProcessSession session, WallpaperFixture fixture,
        Grpc_WallpaperControlService.Grpc_WallpaperControlServiceClient rpc, string monitorId, string folder) {
        await Task.Run(() => {
            WallpaperLibraryTests.OpenItemMenu(fixture.Ui.MainWindowHandle, fixture.Root, fixture.Data.WallpaperUid, "Library.Item.Preview");
            var choices = ApplicationUi.Find(fixture.Root, "Wallpaper.CreateType", visible: true).FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
            ApplicationUi.Select(choices[1]);
            ApplicationUi.Invoke(ApplicationUi.Find(fixture.Root, "PrimaryButton", visible: true));
        });
        var preview = await Task.Run(() => ApplicationUi.FindWindow(fixture.Ui.Id, "GeneralEffect.Apply"));
        await Task.Run(() => ConfigureDepth(preview, false));
        await Task.Delay(1500);
        string sharp = Path.Combine(folder, "12-preview-sharp.png"), blur = Path.Combine(folder, "13-preview-blur.png");
        WindowSnapshot.SaveVisible(preview.Current.NativeWindowHandle, sharp);
        await Task.Run(() => ConfigureDepth(preview, true));
        await Task.Delay(1500);
        await AppProcessSession.WaitAsync(() => {
            WindowSnapshot.SaveVisible(preview.Current.NativeWindowHandle, blur);
            return Task.FromResult(Difference(sharp, blur) > .1);
        }, "Ordinary 3D preview renders depth blur");
        await Task.Run(() => ((WindowPattern)preview.GetCurrentPattern(WindowPattern.Pattern)).Close());
        // 把相同参数通过真实调整窗口保存，屏保仍读取壁纸配置，不另造一份测试专用参数
        await Task.Run(() => {
            ApplicationUi.Invoke(ApplicationUi.Find(fixture.Root, "Library.DisplayControls"));
            var button = ApplicationUi.Find(fixture.Root, "Library.AdjustWallpaper", visible: true);
            button.SetFocus(); ApplicationUi.Invoke(button);
            ApplicationUi.DismissFlyout(fixture.Ui.MainWindowHandle);
            var adjust = ApplicationUi.FindWindow(fixture.Ui.Id, "GeneralEffect.Apply");
            ConfigureDepth(adjust, true);
            ApplicationUi.Invoke(ApplicationUi.Find(adjust, "GeneralEffect.Apply"));
            ApplicationUi.WaitUntilGone(adjust, "GeneralEffect.Apply");
        });
        await Task.Delay(1500);
        string desktop = Path.Combine(folder, "14-desktop-saved-blur.png");
        await rpc.TakeScreenshotAsync(new Grpc_WallpaperScreenshotRequest { MonitorId = monitorId, SavePath = desktop }, deadline: DateTime.UtcNow.AddSeconds(10));
        await Task.Run(() => {
            ApplicationUi.Select(ApplicationUi.Find(fixture.Root, "Library.Tab.ScreenSaver"));
            ApplicationUi.Expand(ApplicationUi.Find(fixture.Root, "ScreenSaver.Options"));
            foreach (string name in new[] { "ScreenSaver.ShowClock", "ScreenSaver.ShowDate", "ScreenSaver.ShowTitle" }) {
                var toggle = (TogglePattern)ApplicationUi.Find(fixture.Root, name).GetCurrentPattern(TogglePattern.Pattern);
                if (toggle.Current.ToggleState == ToggleState.On) toggle.Toggle();
            }
        });
        await AppProcessSession.WaitAsync(async () => {
            var settings = await session.Settings.GetSettingsAsync(new());
            return !settings.ScreenSaverOverlay.ShowClock && !settings.ScreenSaverOverlay.ShowDate && !settings.ScreenSaverOverlay.ShowTitle;
        }, "Screen saver overlays are disabled for the depth comparison");
        await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(fixture.Root, "ScreenSaver.Preview")));
        System.Diagnostics.Process? saver = null;
        nint rendered = 0;
        string saverFrame = Path.Combine(folder, "15-screensaver-blur.png");
        await AppProcessSession.WaitAsync(() => {
            saver ??= session.FindChild(Constants.ModuleName.ScrSaver);
            if (saver == null || saver.HasExited) return Task.FromResult(false);
            foreach (nint candidate in DesktopPlayerWindow.FindVisibleTopLevels(saver.Id)) {
                try {
                    WindowSnapshot.SaveVisible(candidate, saverFrame);
                    if (Difference(desktop, saverFrame) < 1) { rendered = candidate; return Task.FromResult(true); }
                }
                catch (InvalidOperationException) { }
            }
            return Task.FromResult(false);
        }, "Screen saver depth pixels match the saved desktop effect");
        using var owned = saver!;
        await ApplicationUi.WakeScreenSaverAsync(rendered, owned);
        Check(owned.ExitCode == 0, "Depth screen saver preview did not exit normally");
        context.Evidence["DepthOfFieldPreviewAndScreenSaverRenderVerified"] = true;
        context.Evidence["DepthOfFieldScreenSaverDifference"] = Difference(desktop, saverFrame);

        static void ConfigureDepth(AutomationElement window, bool enabled) {
            ApplicationUi.Expand(FindOptions(window, "GeneralEffect.ParallaxOptions"));
            foreach (string name in new[] { "Parallax", "ParallaxAutoDrift" }) {
                var toggle = (TogglePattern)ApplicationUi.Find(window, "GeneralEffect." + name, visible: true).GetCurrentPattern(TogglePattern.Pattern);
                if (toggle.Current.ToggleState == ToggleState.On) toggle.Toggle();
            }
            ApplicationUi.DismissFlyout(window.Current.NativeWindowHandle);
            ApplicationUi.Expand(FindOptions(window, "GeneralEffect.DepthOfFieldOptions"));
            var depth = (TogglePattern)ApplicationUi.Find(window, "GeneralEffect.DepthOfField", visible: true).GetCurrentPattern(TogglePattern.Pattern);
            if ((depth.Current.ToggleState == ToggleState.On) != enabled) depth.Toggle();
            if (enabled) foreach (var (name, value) in new[] { ("DepthOfFieldStrength", 100d), ("DepthOfFieldFocus", 0d), ("DepthOfFieldRange", 1d) })
                ((RangeValuePattern)ApplicationUi.Find(window, "GeneralEffect." + name, visible: true).GetCurrentPattern(RangeValuePattern.Pattern)).SetValue(value);
            ApplicationUi.DismissFlyout(window.Current.NativeWindowHandle);
        }

        static AutomationElement FindOptions(AutomationElement window, string id) {
            AutomationElement? result = null;
            AppProcessSession.WaitAsync(() => Task.Run(() => {
                foreach (var element in window.FindAll(TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>())
                    if (element.Current.IsEnabled && element.TryGetCurrentPattern(ScrollPattern.Pattern, out var scrolling) && ((ScrollPattern)scrolling).Current.VerticallyScrollable)
                        ((ScrollPattern)scrolling).SetScrollPercent(ScrollPattern.NoScroll, 100);
                result = window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
                return result != null && result.Current.IsEnabled;
            }), "Scroll to depth control: " + id).GetAwaiter().GetResult();
            return result!;
        }
    }

    internal static void WriteScene(string path) {
        using var image = new Bitmap(640, 360); using var g = Graphics.FromImage(image);
        g.Clear(Color.SkyBlue);
        g.FillRectangle(Brushes.DarkSeaGreen, 0, 220, 640, 140);
        for (int x = 0; x < 640; x += 40) g.FillRectangle(Brushes.SeaGreen, x, 260, 20, 100);
        g.FillPolygon(Brushes.DarkSlateBlue, new Point[] { new(40, 230), new(180, 45), new(350, 230) });
        g.FillRectangle(Brushes.SaddleBrown, 455, 110, 25, 210);
        g.FillEllipse(Brushes.ForestGreen, 380, 30, 180, 160);
        g.FillEllipse(Brushes.Gold, 300, 45, 45, 45);
        image.Save(path, ImageFormat.Png);
    }
}
