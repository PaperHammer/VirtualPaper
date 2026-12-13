using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.Extensions.DependencyInjection;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils.ThreadContext;
using VirtualPaper.ML.SuperResolution;
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.UIOperationTest.Cases;
using VirtualPaper.UIOperationTest.Infrastructure;

namespace VirtualPaper.UIOperationTest;

public partial class App : Application {
    private Window? _window;

    public App() => InitializeComponent();

    protected override async void OnLaunched(LaunchActivatedEventArgs args) {
        var commandLine = Environment.GetCommandLineArgs();
        if ((commandLine.Length != 3 && commandLine.Length != 5) || commandLine[1] != "--report"
            || (commandLine.Length == 5 && commandLine[3] != "--module"
                && (commandLine[3] != "--suite" || commandLine[4] != "Extended"))) {
            Environment.ExitCode = 2;
            Exit();
            return;
        }

        var cases = new[] {
            new UiTestCase("Localization.LiveText.RefreshAndPreserveState", LocalizationTests.RefreshAndPreserveStateAsync),
            new UiTestCase("Localization.LongText.IntelligentLayouts", LocalizationLayoutTests.RunAsync),
            new UiTestCase("Localization.RegionalFormats.EffectsSaveAndReopen",
                commandLine.Length == 5 && commandLine[3] == "--module" &&
                    (commandLine[4] == "Localization.RegionalFormats" || commandLine[4] == RegionalFormatTests.CaseName)
                    ? RegionalFormatTests.RunAsync : RegionalFormatTests.RunIsolatedAsync),
            new UiTestCase("Localization.FontFallback.MixedScripts", FontFallbackTests.RunAsync),
            new UiTestCase("Feedback.Library.ImportCountCancelAndSummary", ImportFeedbackTests.RunAsync),
            new UiTestCase("Feedback.Intelligent.FailureDetails", IntelligentFeedbackTests.RunAsync),
            new UiTestCase("Library.Information.ReplaceTagsAndReopen", InformationLayoutTests.RunAsync),
            new UiTestCase("Library.WallpaperLoop.ManageAddAndClose", WallpaperLoopDialogTests.RunAsync),
            new UiTestCase("GeneralEffect.RImage.EditRestoreSaveAndReopen",
                context => GeneralEffectTests.EditRestoreSaveAndReopenAsync(context, RuntimeType.RImage)),
            new UiTestCase("GeneralEffect.RImage3D.EditRestoreSaveAndReopen",
                context => GeneralEffectTests.EditRestoreSaveAndReopenAsync(context, RuntimeType.RImage3D)),
            new UiTestCase("Application.NavigationSettings.SaveAndReopen", NavigationSettingsTests.SaveAndReopenAsync),
            new UiTestCase("Application.PerformanceSettings.SaveAndReopen", PerformanceSettingsTests.SaveAndReopenAsync),
            new UiTestCase("Application.HardwareAcceleration.StartupPolicyAndOptions", HardwareAccelerationTests.StartupPolicyAndOptionsAsync),
            new UiTestCase("Application.HardwareAcceleration.SoftwareDrawingSaveReopenAndExport",
                context => StaticEditorTests.RotateCancelSaveReopenAndExportAsync(context, false)),
            new UiTestCase("Application.HardwareAcceleration.SoftwareWebEditSaveReopenAndExport",
                context => WebEditorTests.CreateFilesSaveReopenAndExportAsync(context, false)),
            new UiTestCase("Application.WallpaperLibrary.ImportApplyCloseDelete", WallpaperLibraryTests.ImportApplyCloseDeleteAsync),
            new UiTestCase("Application.WallpaperLibrary.ImportMultipleFormatsAndReopen", BuiltInWallpaperTests.ImportMultipleAsync),
            new UiTestCase("Application.WallpaperLibrary.BuiltInsApplyRenderAndClose", BuiltInWallpaperTests.ApplyBuiltInsAsync),
            new UiTestCase("Application.WallpaperLibrary.OrganizeAndReopen", LibraryOrganizationTests.RunAsync),
            new UiTestCase("Application.WallpaperLoop.FloatStartPauseNextResumeStopAndReopen", WallpaperLoopControlTests.RunAsync),
            new UiTestCase("Application.EffectPresetManager.CreateCopyDeleteAndReopen", EffectPresetManagerTests.RunAsync),
            new UiTestCase("Application.ScreenSaver.SettingsAndWhitelist", ScreenSaverTests.SettingsAndWhitelistAsync),
            new UiTestCase("Application.ScreenSaver.OptionsPreviewAndEffects", ScreenSaverPreviewTests.RunAsync, true),
            new UiTestCase("Application.LockScreen.ReadOnlyPreviewAndReopen", LockScreenTests.ReadOnlyPreviewAndReopenAsync),
            new UiTestCase("Application.ScreenFit.PreviewCancelApplyAndReopen", ScreenFitTests.PreviewCancelApplyAndReopenAsync),
            new UiTestCase("Application.WallpaperEffects.EditRestoreSaveAndReopen", WallpaperEffectsTests.EditRestoreSaveAndReopenAsync),
            new UiTestCase("Application.GeneralSettings.SaveLanguageThemeAndReopen", GeneralSettingsTests.SaveLanguageThemeAndReopenAsync),
            new UiTestCase("Application.ThemeSync.MainWindowAndTray", ThemeSyncTests.MainWindowAndTrayAsync),
            new UiTestCase("Application.SystemSettings.ExportLogsAndCancel", SystemSettingsTests.ExportLogsAndCancelAsync),
            new UiTestCase("Application.StaticEditor.RotateCancelSaveReopenAndExport", context => StaticEditorTests.RotateCancelSaveReopenAndExportAsync(context)),
            new UiTestCase("Application.WebEditor.CreateFilesSaveReopenAndExport", context => WebEditorTests.CreateFilesSaveReopenAndExportAsync(context)),
            new UiTestCase("Application.ProjectActivation.StartForwardReuseAndReopen", ProjectActivationTests.RunAsync),
            new UiTestCase("Application.EditorExit.ImageCancelSaveAndExit", EditorExitTests.ImageAsync),
            new UiTestCase("Application.EditorExit.WebCancelSaveAndDiscard", EditorExitTests.WebAsync),
            new UiTestCase("Application.Intelligent.ConfigureCancelAndReopen", IntelligentTests.ConfigureCancelAndReopenAsync),
            new UiTestCase("Application.ModelInference.SuperResolutionQueueCancelSaveAndImport", ModelInferenceTests.RunAsync, true),
            new UiTestCase("Application.ModelInference.VideoInterpolateCompareAndClose", VideoEnhancementTests.RunAsync, true),
            new UiTestCase("Application.HardwareAcceleration.DeviceChoiceAndEnhancement", HardwareAccelerationTests.DeviceChoiceAndEnhancementAsync, true),
            new UiTestCase("Application.ScreenSaverLifecycle.NavigateNotifyCloseAndReopen", ScreenSaverLifecycleTests.RunAsync, true),
            new UiTestCase("Application.Rendering.DepthInferenceDrawPauseAndResume", RenderingTests.RunAsync, true),
            new UiTestCase("Application.ScreenSaverIdle.RealIdleInputWakeAndRepeat", ScreenSaverIdleTests.RunAsync, true,
                RequiresIdleEnvironment: true)
        };
        // Installed-package lifecycle stages are invoked explicitly around a real
        // reinstall; they must not overwrite the regular suite's isolated profile.
        if (PackageActivation.ExpectedFullName != null && commandLine.Length == 5 && commandLine[3] == "--module")
            cases = [.. cases,
                new UiTestCase("Application.MsixProfile.Prepare", MsixProfileTests.PrepareAsync),
                new UiTestCase("Application.MsixProfile.Verify", MsixProfileTests.VerifyAsync)];
        // 真实音频采集只由明确选择的模块执行，普通与扩展验收不默认授权
        if (commandLine.Length == 5 && commandLine[3] == "--module" && commandLine[4] == "SystemAudio")
            cases = [.. cases, new UiTestCase("Application.SystemAudio.ConsentCaptureRevokeAndRestart", SystemAudioTests.RunAsync)];
        if (commandLine.Length == 5 && commandLine[3] == "--module" && commandLine[4] == "Privacy")
            cases = [.. cases, new UiTestCase("Application.Privacy.InputConsentAndReopen", GeneralSettingsTests.PrivacyInputAndReopenAsync)];
        // Keep physical-pointer coverage explicit; normal regression uses UIA and keyboard actions.
        if (commandLine.Length == 5 && commandLine[3] == "--module" && (commandLine[4] == "MouseInput"
            || commandLine[4].StartsWith("MouseInput.", StringComparison.Ordinal)
            || commandLine[4].StartsWith("Application.MouseInput.", StringComparison.Ordinal)))
            cases = [.. cases,
                new UiTestCase("Application.MouseInput.NavigationAndTooltips", context => GeneralSettingsTests.SaveLanguageThemeAndReopenAsync(context, verifyPointer: true)),
                new UiTestCase("Application.MouseInput.LibraryHover", context => LibraryOrganizationTests.RunAsync(context, verifyPointer: true)),
                new UiTestCase("Application.MouseInput.LibraryContextMenu", context => BuiltInWallpaperTests.ApplyBuiltInsAsync(context, usePointer: true)),
                new UiTestCase("Application.MouseInput.TrayContextMenu", context => ThemeSyncTests.MainWindowAndTrayAsync(context, usePointer: true))];
        if (commandLine.Length == 5 && commandLine[3] == "--module")
            cases = cases.Where(test => test.Name == commandLine[4] || test.Name.StartsWith(commandLine[4] + ".", StringComparison.Ordinal) ||
                test.Name == "Application." + commandLine[4] ||
                test.Name.StartsWith("Application." + commandLine[4] + ".", StringComparison.Ordinal)).ToArray();
        else if (commandLine.Length == 5)
            cases = cases.Where(test => !test.RequiresIdleEnvironment).ToArray();
        else
            cases = cases.Where(test => !test.RequiresIntegrationEnvironment).ToArray();
        var results = new List<UiTestResult>();
        using var hostServices = new ServiceCollection()
            .AddSingleton<IMediaEnhancementService, MediaEnhancementService>()
            .BuildServiceProvider();
        AppServiceLocator.Services = hostServices;
        try {
            CrossThreadInvoker.Initialize(new UiSynchronizationContext());
            UiAnimation.Initialize(true);
            await LanguageUtil.InitializeLocalizerForUnpackaged("en-US");
            _window = new Window { Title = "VirtualPaper UI operation tests" };
            UiTestContext.InitializeHostWindow(_window);
            string progressPath = Path.GetFullPath(commandLine[2]) + ".progress.log";
            Directory.CreateDirectory(Path.GetDirectoryName(progressPath)!);
            try {
                using var process = Process.GetCurrentProcess();
                var xaml = process.Modules.Cast<ProcessModule>().FirstOrDefault(module => module.ModuleName == "Microsoft.UI.Xaml.dll");
                File.WriteAllText(Path.GetFullPath(commandLine[2]) + ".runtime.json", JsonSerializer.Serialize(new {
                    ProcessId = process.Id,
                    Framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                    OS = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                    XamlPath = xaml?.FileName, XamlVersion = xaml?.FileVersionInfo.FileVersion,
                    RuntimeDirectoryOverride = Environment.GetEnvironmentVariable("MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY")
                }, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { File.AppendAllText(progressPath, $"{DateTimeOffset.Now:O} Runtime snapshot: {ex}{Environment.NewLine}"); }
            // Keep the same UI thread and window alive; each case owns its page and files.
            foreach (var testCase in cases) {
                File.AppendAllText(progressPath, $"{DateTimeOffset.Now:O} BEGIN {testCase.Name}{Environment.NewLine}");
                var timer = Stopwatch.StartNew();
                string? error = null;
                Dictionary<string, object?> evidence = [];
                try {
                    using var context = new UiTestContext(_window, progressPath);
                    evidence = context.Evidence;
                    await testCase.Run(context);
                }
                catch (Exception ex) {
                    error = ex.ToString();
                    FailureArtifacts.Save(testCase.Name, evidence);
                }
                results.Add(new(testCase.Name, error == null,
                    timer.ElapsedMilliseconds, error, evidence));
                File.AppendAllText(progressPath, $"{DateTimeOffset.Now:O} END {testCase.Name} {(error == null ? "Passed" : "Failed")}{Environment.NewLine}");
            }
        }
        catch (Exception ex) {
            results.Add(new("Host.Initialization", false, 0, ex.ToString(), []));
        }
        finally {
            bool passed = cases.Length > 0 && results.Count == cases.Length && results.All(result => result.Passed);
            Environment.ExitCode = passed ? 0 : 1;
            try {
                var reportPath = Path.GetFullPath(commandLine[2]);
                Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
                File.WriteAllText(reportPath, JsonSerializer.Serialize(new { Passed = passed, ExpectedCount = cases.Length, Results = results },
                    new JsonSerializerOptions { WriteIndented = true }));
            }
            finally {
                _window?.Close();
                UiAnimation.Shutdown();
                Exit();
            }
        }
    }

    private sealed record UiTestCase(string Name, Func<UiTestContext, Task> Run,
        bool RequiresIntegrationEnvironment = false, bool RequiresIdleEnvironment = false);
    private sealed record UiTestResult(string Name, bool Passed, long DurationMilliseconds, string? Error, Dictionary<string, object?> Evidence);
}
