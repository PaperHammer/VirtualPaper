using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using VirtualPaper.AppSettingsPanel.ViewModels;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Common.Utils;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Common.Utils.Pipe;
using VirtualPaper.Common.Utils.Pipe.Interfaces;
using VirtualPaper.Common.Utils.Storage.Adapter;
using VirtualPaper.Common.Utils.ThreadContext;
using VirtualPaper.EditPanel.Services;
using VirtualPaper.EditPanel.ViewModels;
using VirtualPaper.Grpc.Client;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.IntelligentPanel.ViewModels;
using VirtualPaper.IntelligentPanel.Services;
using VirtualPaper.ML.DepthEstimate;
using VirtualPaper.ML.DepthEstimate.Interfaces;
using VirtualPaper.ML.Inference;
using VirtualPaper.ML.FrameInterpolation;
using VirtualPaper.ML.FrameInterpolation.Interfaces;
using VirtualPaper.ML.StyleTransfer;
using VirtualPaper.ML.StyleTransfer.Interfaces;
using VirtualPaper.ML.SuperResolution;
using VirtualPaper.ML.SuperResolution.Video;
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.Models.AppUpdate;
using VirtualPaper.UIComponent.Converters;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.UIComponent.Utils.Adapter;
using VirtualPaper.UIComponent.Utils.Adapter.Interfaces;
using VirtualPaper.WpSettingsPanel.Utils;
using VirtualPaper.WpSettingsPanel.Utils.Interfaces;
using VirtualPaper.WpSettingsPanel.ViewModels;
using Windows.ApplicationModel.Core;
using WinUIEx;
using Workloads.Entry;
using Workloads.Entry.FileLoaders;
using Workloads.Entry.FileLoaders.Specific;
using Workloads.Entry.Interfaces;
using Workloads.Creation.WebBackdrop.ViewModels;
using Workloads.Creation.StaticImg.Core.Utils;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace VirtualPaper.UI {
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : Application {
        /// <summary>
        /// Initializes the singleton application object.  This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public App() {
            TestProcessEnvironment.ConfigureLogging("UI");
            #region 唯一实例检查
            try {
                // 保证全局只有一个实例
                if (!_mutex.WaitOne(TimeSpan.FromSeconds(1), false)) {
                    ArcLog.GetLogger<App>().Warn("UI has been running.");
                    Environment.Exit(0);
                    return;
                }
            }
            catch (AbandonedMutexException e) {
#if DEBUG
                //unexpected app termination.
                Debug.WriteLine(e.Message);
#endif
            }
            #endregion

            #region 初始化核心组件
            // 依赖注入
            AppServiceLocator.Services = ConfigureServices();
            #endregion

#if !DEBUG
            if (!SingleInstanceUtil.IsAppMutexRunning(Constants.CoreField.UniqueAppUid)) {
                _ = Native.MessageBox(IntPtr.Zero, "Wallpaper core is not running, run VirtualPaper.exe first before opening UI.", "Virtual Paper", 16);
                //Sad dev noises.. this.Exit() does not work without Window: https://github.com/microsoft/microsoft-ui-xaml/issues/5931
                Process.GetCurrentProcess().Kill();
            }            
#else
            VisibilityByValueConverter.DebugEnabled = true;
            BoolByValueConverter.DebugEnabled = true;
#endif

            ArcLog.GetLogger<App>().Info("Starting UI...");

            this.InitializeComponent();
            // ref: https://github.com/microsoft/microsoft-ui-xaml/issues/1146 
            //this.FocusVisualKind = FocusVisualKind.HighVisibility;

            SetupUnhandledExceptionLogging();

            _userSettings = AppServiceLocator.Services.GetRequiredService<IUserSettingsClient>();
            UiAnimation.Initialize(_userSettings.Settings.NavigationAnimationsEnabled);
            DrawingDeviceManager.Current.Initialize(
                AppServiceLocator.Services.GetRequiredService<UiHardwareAccelerationPolicy>().IsEnabled);
        }

        private ServiceProvider ConfigureServices() {
            var provider = new ServiceCollection()
                .AddSingleton<MainWindow>()

                .AddSingleton<GeneralSettingViewModel>()
                .AddTransient<OtherSettingViewModel>()
                .AddTransient<PerformanceSettingViewModel>()
                .AddTransient<SystemSettingViewModel>()
                .AddTransient<PrivacySettingViewModel>()
                .AddSingleton<AppSettingsPanel.Utils.IPrivacyStatusReader, AppSettingsPanel.Utils.PrivacyStatusReader>()
                .AddSingleton<WpSettingsViewModel>()
                .AddSingleton<ScreenSaverViewModel>()
                .AddTransient<LockScreenViewModel>()
                .AddSingleton<LockScreenRecentStore>()
                .AddSingleton<ILockScreenService, WindowsLockScreenService>()
                .AddSingleton<LibraryContentsViewModel>()
                .AddSingleton<StyleTranferViewModel>()
                .AddSingleton(services => new VideoEnhancementPipeline(
                    services.GetRequiredService<UiHardwareAccelerationPolicy>().IsEnabled))
                .AddSingleton<IMediaEnhancementService, MediaEnhancementService>()
                .AddSingleton<SuperResolutionViewModel>()
                .AddSingleton<IIntelligentTaskDialogs, IntelligentTaskDialogs>()
                .AddSingleton<IAiUseNoticeService, AppSettingsPanel.Utils.AiUseNoticeService>()
                .AddSingleton<IntelligentTaskCloseCoordinator>()
                .AddTransient<EditPanel.ViewModels.ConfigSpaceViewModel>()
                .AddTransient<IntelligentPanel.ViewModels.ConfigSpaceViewModel>()
                .AddTransient<GetStartViewModel>()
                .AddTransient<EditConfigViewModel>()
                .AddTransient<WorkSpaceViewModel>()
                .AddTransient<IntelligentViewModel>()
                .AddTransient<StyleTransferAddTaskViewModel>()
                .AddTransient<SuperResolutionAddTaskViewModel>()
                .AddTransient<WebFileTreeViewModel>()
                .AddTransient<WebPropertyPanelViewModel>()

                .AddSingleton<IWallpaperIndexService, WallpaperIndexService>()
                .AddSingleton<IUserSettingsClient, UserSettingsClient>()
                .AddSingleton<ISystemAudioClient, SystemAudioClient>()
                .AddSingleton<ISystemAudioSource>(services => services.GetRequiredService<ISystemAudioClient>())
                .AddSingleton(services => new UiHardwareAccelerationPolicy(
                    services.GetRequiredService<IUserSettingsClient>().Settings.UiHardwareAccelerationEnabled))
                .AddSingleton(services => new InferenceDevicePolicies(
                    services.GetRequiredService<UiHardwareAccelerationPolicy>().IsEnabled))
                .AddSingleton<UiWebViewEnvironment>()
                .AddSingleton<IWallpaperControlClient, WallpaperControlClient>()
                .AddSingleton<IMonitorManagerClient, MonitorManagerClient>()
                .AddSingleton<IAppUpdaterClient, AppUpdaterClient>()
                .AddSingleton<ICommandsClient, CommandsClient>()
                .AddSingleton<IScrCommandsClient, ScrCommandsClient>()
                .AddSingleton<ITwoWayClient, TwoWayClient>()
                .AddSingleton<IGlobalDialogService, GlobalDialogService>()
                .AddSingleton<IWorkspaceSaveCoordinator, WorkspaceSaveCoordinator>()
                .AddSingleton<IProjectFileLoader, ImageProjectFileLoader>()
                .AddSingleton<IProjectFileLoader, DesignProjectFileLoader>()
                .AddSingleton<IProjectFileLoader, WebProjectFileLoader>()
                .AddSingleton<ProjectFileLoaderRegistry>()
                .AddSingleton<IStoragePicker, StoragePickerWrapper>()
                .AddSingleton<IJsonSaver, JsonSaverWrapper>()
                .AddSingleton<IPipeServerFactory, NamedPipeServerFactory>()

                .AddSingleton<IDepthEstimateFactory>(services => new DepthEstimateFactory(
                    services.GetRequiredService<InferenceDevicePolicies>().DepthEstimate))
                .AddSingleton<IStyleTransfer>(services => new AdaIn(
                    services.GetRequiredService<InferenceDevicePolicies>().StyleTransfer))
                .AddSingleton<IInferenceModelProvider<ISuperResolutionModel>>(services => new InferenceModelProvider<ISuperResolutionModel>(
                    services.GetRequiredService<InferenceDevicePolicies>().SuperResolution, policy => new Realesrgan(policy)))
                .AddKeyedSingleton<IInferenceModelProvider<ISuperResolutionModel>>(EnhancementQuality.Fast, (services, _) => new InferenceModelProvider<ISuperResolutionModel>(
                    services.GetRequiredService<InferenceDevicePolicies>().SuperResolution, policy => new Realesrgan(policy, VirtualPaper.ML.SuperResolution.Utils.Fields.FastModelName)))
                .AddSingleton<IInferenceModelProvider<IFrameInterpolator>>(services => new InferenceModelProvider<IFrameInterpolator>(
                    services.GetRequiredService<InferenceDevicePolicies>().FrameInterpolation, policy => new Rife(policy)))

                .AddTransient<Workloads.Creation.StaticImg.MainPage>()
                .AddTransient<Workloads.Creation.WebBackdrop.MainPage>()
                .AddTransient<IRuntimeFactory, RuntimeFactory>()
                
                .BuildServiceProvider();            

            return provider;
        }

        /// <summary>
        /// 预实例化各 Panel 中负责注册 PanelMessageCenter Action 的 Singleton ViewModel，确保其他 Panel 调用时 Action 已就绪
        /// </summary>
        private void PrewarmPanelRegisters() {
            AppServiceLocator.Services.GetRequiredService<LibraryContentsViewModel>();
        }

        /// <summary>
        /// Invoked when the application is launched.
        /// </summary>
        /// <param name="args">Details about the launch request and process.</param>
        protected override async void OnLaunched(LaunchActivatedEventArgs args) {
            CrossThreadInvoker.Initialize(new UiSynchronizationContext());

            // ref: https://github.com/microsoft/WindowsAppSDK/issues/1687
            //ApplicationLanguages.PrimaryLanguageOverride = _userSettings.Settings.Language;

            // ref: https://github.com/AndrewKeepCoding/WinUI3Localizer
            if (Constants.ApplicationType.IsMSIX) {
                await LanguageUtil.InitializeLocalizerForPackaged(_userSettings.Settings.Language);
            }
            else {
                await LanguageUtil.InitializeLocalizerForUnpackaged(_userSettings.Settings.Language);
            }

            PrewarmPanelRegisters();

            var m_window = AppServiceLocator.Services.GetRequiredService<MainWindow>();
            m_window.Show();

            // Check for update failed notice
            CheckUpdateFailedNotice();
        }

        private static void CheckUpdateFailedNotice() {
            try {
                var noticePath = Constants.CommonPaths.UpdateFailedNoticePath;
                if (!File.Exists(noticePath)) return;

                var json = File.ReadAllText(noticePath);
                if (string.IsNullOrWhiteSpace(json)) {
                    File.Delete(noticePath);
                    return;
                }

                var notice = System.Text.Json.JsonSerializer.Deserialize(json, UpdateFailedNoticeContext.Default.UpdateFailedNotice);
                File.Delete(noticePath);

                if (notice != null && !string.IsNullOrEmpty(notice.MessageKey)) {
                    VirtualPaper.UIComponent.Utils.GlobalMessageUtil.ShowErrorWithDetails(
                        notice.MessageKey,
                        notice.ExceptionMessage,
                        isNeedLocalizer: true,
                        key: "UpdateFailedNotice");
                }
            }
            catch (Exception ex) {
                ArcLog.GetLogger<App>().Warn($"Failed to read update failed notice: {ex.Message}");
            }
        }

        private static void LogUnhandledException(Exception exception) => ArcLog.GetLogger<App>().Error(exception);

        //Not working ugh..
        //Issue: https://github.com/microsoft/microsoft-ui-xaml/issues/5221
        private void SetupUnhandledExceptionLogging() {
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                LogUnhandledException((Exception)e.ExceptionObject);

            TaskScheduler.UnobservedTaskException += (s, e) =>
                LogUnhandledException(e.Exception);

            this.UnhandledException += (s, e) =>
                LogUnhandledException(e.Exception);

            CoreApplication.UnhandledErrorDetected += (s, e) => {
                try {
                    e.UnhandledError.Propagate();
                }
                catch (Exception ex) {
                    LogUnhandledException(ex);
                }
            };
        }

        public static void ShutDown() {
            UiAnimation.Shutdown();
            // The last window can end the WinUI application lifetime before an
            // async Closed handler resumes. TwoWayClient's synchronous Dispose
            // drains its stream without capturing the UI synchronization context.
            ((ServiceProvider)AppServiceLocator.Services).Dispose();
            ArcLog.GetLogger<App>().Info("UI was closed");
            Application.Current.Exit();
        }

        private readonly IUserSettingsClient _userSettings;
        private readonly Mutex _mutex = new(false, Constants.CoreField.UniqueAppUIUid);
    }
}
