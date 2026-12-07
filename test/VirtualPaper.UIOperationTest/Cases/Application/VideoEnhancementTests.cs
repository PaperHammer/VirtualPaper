using System.Security.Cryptography;
using System.Windows.Automation;
using OpenCvSharp;
using VirtualPaper.Common;
using VirtualPaper.ML.SuperResolution.Video;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.UIOperationTest.Infrastructure;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Cases;

internal static class VideoEnhancementTests {
    public static async Task RunAsync(UiTestContext context) {
        const int sourceFrameCount = 12, sourceFps = 24, outputFps = 60;
        string input = Path.Combine(context.Root, "interpolation-source.mp4");
        string output = Path.Combine(context.Root, "interpolated.mp4");
        // 小视频保持真实解码、RIFE 和编码，避免 UI 验收耗时取决于长片长度
        using (var writer = new VideoWriter(input, VideoCaptureAPIs.MSMF, FourCC.H264, sourceFps, new Size(320, 180))) {
            Check(writer.IsOpened(), "Could not create the real video fixture");
            using var frame = new Mat(180, 320, MatType.CV_8UC3);
            for (int index = 0; index < sourceFrameCount; index++) {
                frame.SetTo(new Scalar(35, 55, 85));
                Cv2.Rectangle(frame, new Rect(20 + index * 12, 45, 60, 90), new Scalar(210, 180, 50), -1);
                writer.Write(frame);
            }
        }
        byte[] sourceHash = SHA256.HashData(await File.ReadAllBytesAsync(input));
        await using var session = new AppProcessSession();
        await session.StartAsync(settings => settings.UiHardwareAccelerationEnabled = true);
        var ui = await session.OpenUiAsync();
        var root = await Task.Run(() => AutomationElement.FromHandle(ui.MainWindowHandle));
        await Task.Run(() => {
            ApplicationUi.ResizeOwnedWindow(ui.MainWindowHandle, 1440, 1000, physicalPixels: true);
            ApplicationUi.Select(ApplicationUi.Find(root, "App.Navigation.Intelligent"));
            ApplicationUi.Select(ApplicationUi.Find(root, "Intelligent.Tab.SuperResolution"));
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Intelligent.AddTask"));
            ApplicationUi.ClickPointerElement(ui.MainWindowHandle, ApplicationUi.Find(root, "Intelligent.SuperResolution.Source"));
            NativeFileDialog.OpenFile(ui, ui.MainWindowHandle, input);
        });
        await AppProcessSession.WaitAsync(() => Task.Run(() => ApplicationUi.Find(root,
            "Intelligent.SuperResolution.SourceFps", visible: true).Current.Name.Contains("24")), "Video source FPS");
        await Task.Run(() => {
            ApplicationUi.Select(ApplicationUi.Find(root, "Intelligent.SuperResolution.1x"));
            ApplicationUi.SelectComboIndex(ApplicationUi.Find(root, "Intelligent.SuperResolution.OutputFps"), 3, 4);
        });
        await AppProcessSession.WaitAsync(() => Task.Run(() => {
            Check(((TogglePattern)ApplicationUi.Find(root, "Intelligent.SuperResolution.Interpolation", visible: true)
                .GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState == ToggleState.On, "AI interpolation default is off");
            return ApplicationUi.Find(root, "Intelligent.SuperResolution.OutputSize").Current.Name == "320 * 180"
                && ApplicationUi.Find(root, "Intelligent.Task.Confirm", visible: true, enabled: false).Current.IsEnabled;
        }), "1x video with 60 FPS is ready to submit");
        await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(root, "Intelligent.Task.Confirm", visible: true)));
        // 视频提交会先禁用确认按钮并校验编码器，必须等输入清空，不能把该中间状态当成已入队
        await AppProcessSession.WaitAsync(() => Task.Run(() => ApplicationUi.Find(root,
            "Intelligent.SuperResolution.Source", visible: true).Current.HelpText != input
            && !ApplicationUi.Find(root, "Intelligent.Task.Confirm", visible: true, enabled: false).Current.IsEnabled), "Video task accepted");
        await Task.Run(() => {
            ApplicationUi.Invoke(ApplicationUi.Find(root, "Intelligent.Task.Cancel", visible: true));
            ApplicationUi.WaitUntilGone(root, "Intelligent.Task.Cancel");
        });
        await AppProcessSession.WaitAsync(() => Task.Run(() => {
            string state = ApplicationUi.Find(Row(root), "Intelligent.Task.Status").Current.Name;
            Check(state != LanguageUtil.GetI18n(Constants.I18n.Text_Task_Status_Failed), "Real video interpolation failed");
            return state == LanguageUtil.GetI18n(Constants.I18n.Text_Task_Status_Completed);
        }), "Real 1x RIFE result completed", TimeSpan.FromMinutes(3));
        await Task.Run(() => {
            ApplicationUi.Invoke(ApplicationUi.Find(Row(root), "Intelligent.Task.Save"));
            NativeFileDialog.SaveFile(ui, ui.MainWindowHandle, output);
        });
        await AppProcessSession.WaitAsync(() => Task.FromResult(File.Exists(output) && new FileInfo(output).Length > 32), "Video result exported");
        var info = await new VideoEnhancementPipeline().ReadInfoAsync(output);
        Check(info.Width == 320 && info.Height == 180 && Math.Abs(info.FramesPerSecond - outputFps) < 0.01,
            "1x interpolation changed dimensions or did not produce 60 FPS");
        int expectedFrames = (int)Math.Ceiling((double)sourceFrameCount * outputFps / sourceFps);
        Check(info.FrameCount == expectedFrames, "Interpolation did not preserve the complete video timeline");
        context.Evidence["OutputVideo"] = new { info.Width, info.Height, info.FramesPerSecond, info.FrameCount };

        // 连续两次打开与关闭，核对释放后仍能重新播放、拖动时间轴及切换结果音频
        for (int attempt = 0; attempt < 2; attempt++) {
            await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(Row(root), "Intelligent.Task.Compare")));
            await AppProcessSession.WaitAsync(() => Task.Run(() => ApplicationUi.Find(root,
                "Intelligent.SuperResolution.ComparePlayPause", visible: true, enabled: false).Current.IsEnabled), "Comparison videos loaded");
            await Task.Run(() => {
                var dialog = ApplicationUi.Find(root, "Intelligent.SuperResolution.ComparisonDialog", visible: true);
                var bounds = dialog.Current.BoundingRectangle;
                Check(root.Current.BoundingRectangle.Contains(bounds), "Comparison dialog extends beyond the window");
                Check(bounds.Width >= 1100, "Comparison retained the old small dialog size");
                if (attempt == 0) {
                    const string screenshot = "logs/UIOperation/video-comparison.png";
                    WindowSnapshot.Save(ui.MainWindowHandle, Path.Combine(Constants.CommonPaths.AppDataDir, screenshot));
                    context.Evidence["ComparisonScreenshot"] = screenshot;
                }
                ApplicationUi.Invoke(ApplicationUi.Find(root, "Intelligent.SuperResolution.ComparePlayPause", visible: true));
                var audio = (TogglePattern)ApplicationUi.Find(root, "Intelligent.SuperResolution.CompareAudio", visible: true)
                    .GetCurrentPattern(TogglePattern.Pattern);
                Check(audio.Current.ToggleState == ToggleState.On, "Result audio did not start enabled");
                audio.Toggle();
                Check(audio.Current.ToggleState == ToggleState.Off, "Result audio could not be muted");
                audio.Toggle();
                var position = (RangeValuePattern)ApplicationUi.Find(root, "Intelligent.SuperResolution.ComparePosition", visible: true)
                    .GetCurrentPattern(RangeValuePattern.Pattern);
                position.SetValue(position.Current.Maximum / 2);
                Check(position.Current.Value > 0, "Comparison seek did not update its timeline");
                Check(bounds.Contains(ApplicationUi.Find(dialog, "PrimaryButton", visible: true).Current.BoundingRectangle)
                    && bounds.Contains(ApplicationUi.Find(dialog, "CloseButton", visible: true).Current.BoundingRectangle),
                    "Comparison footer is clipped");
                ApplicationUi.Invoke(ApplicationUi.Find(dialog, "CloseButton", visible: true));
                ApplicationUi.WaitUntilGone(root, "Intelligent.SuperResolution.ComparisonDialog");
            });
        }
        context.Evidence["VideoComparisonSizeSeekAudioAndReopenVerified"] = true;
        context.Evidence["OneTimesRealInterpolationVerified"] = true;
        byte[] actualHash = SHA256.HashData(await File.ReadAllBytesAsync(input));
        Check(sourceHash.SequenceEqual(actualHash), "Video processing changed the source");
        await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(Row(root), "Intelligent.Task.Preview")));
        AutomationElement? preview = null;
        await AppProcessSession.WaitAsync(() => Task.Run(() => {
            preview = AutomationElement.RootElement.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ProcessIdProperty, ui.Id)).Cast<AutomationElement>()
                .SingleOrDefault(window => window.Current.Name.EndsWith("(Preview)", StringComparison.Ordinal));
            return preview != null;
        }), "Result opens in the normal wallpaper preview window");
        await Task.Run(() => {
            Check(root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty,
                "Intelligent.SuperResolution.ComparisonDialog")).Count == 0, "Preview reopened the comparison dialog");
            ((WindowPattern)preview!.GetCurrentPattern(WindowPattern.Pattern)).Close();
        });
        context.Evidence["PreviewUsesNormalWallpaperWindow"] = true;
        await Task.Run(() => ApplicationUi.Invoke(ApplicationUi.Find(Row(root), "Intelligent.Task.Remove")));
        await session.StopAsync();
        session.RecordEvidence(context);
        Check(((string[])context.Evidence["RuntimeErrors"]!).Length == 0, "Video acceptance logged runtime errors");
        // 退出竞态只会记为 Warn，也必须检查，不能被通用的 Error 级别断言漏掉
        var thumbnailWarnings = Directory.EnumerateFiles(Constants.CommonPaths.LogDirUI, "*.txt")
            .SelectMany(File.ReadLines).Where(line => line.Contains(input, StringComparison.OrdinalIgnoreCase)
                && line.Contains("|WARN|VirtualPaper.IntelligentPanel.Views.Comp.MediaThumbnail|", StringComparison.Ordinal)).ToArray();
        context.Evidence["VideoThumbnailWarnings"] = thumbnailWarnings;
        Check(thumbnailWarnings.Length == 0, "Video thumbnail failed during the task lifecycle: " + string.Join("\n", thumbnailWarnings));
        // 文件可独占打开，确保对比窗口关闭后不再持有源/结果
        using var source = File.Open(input, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var result = File.Open(output, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        context.Evidence["VideoFilesReleasedAfterNormalExit"] = true;
    }

    private static AutomationElement Row(AutomationElement root) =>
        ApplicationUi.Find(root, "Intelligent.SuperResolution.Task", visible: true);
}
