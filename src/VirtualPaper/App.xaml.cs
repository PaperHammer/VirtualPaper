using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using GrpcDotNetNamedPipes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Toolkit.Uwp.Notifications;
using Microsoft.Win32;
using NLog;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Common.Utils;
using VirtualPaper.Common.Utils.Files;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Common.Utils.Storage;
using VirtualPaper.Common.Utils.Storage.Adapter;
using VirtualPaper.Cores.AppUpdate;
using VirtualPaper.Cores.AppUpdate.Specific;
using VirtualPaper.Cores.Monitor;
using VirtualPaper.Cores.PipeControl;
using VirtualPaper.Cores.PlaybackControl;
using VirtualPaper.Cores.ScreenSaver;
using VirtualPaper.Cores.SystemAudio;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Grpc.Service.Commands;
using VirtualPaper.Grpc.Service.MonitorManager;
using VirtualPaper.Grpc.Service.ScrCommands;
using VirtualPaper.Grpc.Service.SystemAudio;
using VirtualPaper.Grpc.Service.TwoWay;
using VirtualPaper.Grpc.Service.Update;
using VirtualPaper.Grpc.Service.UserSettings;
using VirtualPaper.Grpc.Service.WallpaperControl;
using VirtualPaper.GrpcServers;
using VirtualPaper.lang;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Models.Events;
using VirtualPaper.Services;
using VirtualPaper.Services.Download;
using VirtualPaper.Services.Interfaces;
using VirtualPaper.Utils.Interfcaes;
using VirtualPaper.Utils.Services;
using VirtualPaper.Utils.Theme;
using VirtualPaper.ViewModels;
using VirtualPaper.Views;
using VirtualPaper.Views.WindowsMsg;
using Wpf.Ui;
using Wpf.Ui.Appearance;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;

namespace VirtualPaper {
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application {
        internal static Logger Log => _log;
        internal static IJobService Jobs => Services.GetRequiredService<IJobService>();
        internal static IUserSettingsService UserSettings => Services.GetRequiredService<IUserSettingsService>();

        public static IServiceProvider Services {
            get {
                IServiceProvider serviceProvider = ((App)Current)._serviceProvider;
                return serviceProvider ?? throw new InvalidOperationException("The service provider is not initialized");
            }
        }

        public App() {
            TestProcessEnvironment.ConfigureLogging("Core");

            #region 尝试读取命令行参数
            // 读取命令行参数，获取要打开的项目路径
            string[] projectPaths;
            try { projectPaths = ProjectFileActivation.ReadArguments(Environment.GetCommandLineArgs().Skip(1).ToArray()); }
            catch (ArgumentException ex) {
                MessageBox.Show(LanguageManager.Instance["Shell_ProjectOpenFailed"] + "\n" + ex.Message, "Virtual Paper",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
                return;
            }
            #endregion

            #region 唯一实例检查
            try {
                // 保证全局只有一个实例
                if (!_mutex.WaitOne(TimeSpan.FromSeconds(1), false)) {
                    if (projectPaths.Length > 0) {
                        _ = OpenProjectsAsync(projectPaths);
                        return;
                    }
                    MessageBox.Show(
                        LanguageManager.Instance["Virtual_Paper_isRunning"],
                        "Virtual Paper",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    _ = ShutDownAsync();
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

            SetupUnhandledExceptionLogging(); // 初始化异常处理机制
            ArcLog.GetLogger<App>().Info(LogUtil.GetHardwareInfo()); // 记录硬件信息

            #region 必要路径处理
            try {
                // 清空缓存
                FileUtil.RemoveDirectory(Constants.CommonPaths.TempDir);
                if (!Constants.ApplicationType.IsMSIX)
                    FileUtil.RemoveDirectory(Constants.CommonPaths.PendingInstallerUpdateDir);
            }
            catch { }

            try {
                // 创建必要目录, eg: C:\Users\<User>\AppData\Local
                Directory.CreateDirectory(Constants.CommonPaths.LibraryDir);
                //Directory.CreateDirectory(Constants.CommonPaths.ScrSaverDir);
                Directory.CreateDirectory(Constants.CommonPaths.AppDataDir);
                Directory.CreateDirectory(Constants.CommonPaths.LogDir);
                Directory.CreateDirectory(Constants.CommonPaths.TempDir);
                Directory.CreateDirectory(Constants.CommonPaths.ExeIconDir);
                //Directory.CreateDirectory(Path.Combine(Constants.CommonPaths.TempDir, Constants.FolderName.WpStoreFolderName));
            }
            catch (Exception ex) {
                ArcLog.GetLogger<App>().Error("Failed to create AppData directory.", ex);
                MessageBox.Show(
                    ex.Message,
                    LanguageManager.Instance["Startup_AppDataCreateFailedTitle"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                _ = ShutDownAsync();
                return;
            }
            #endregion

            #region pre
            Constants.CommonPaths.Migrate();
            #endregion

            #region 初始化核心组件
            // 依赖注入
            _serviceProvider = ConfigureServices();
            // 将方法绑定到 Grpc 服务上
            _grpcServer = ConfigureGrpcServer();
            #endregion

            #region 用户配置
            bool isFirstRun = UserSettings.Settings.IsFirstRun;
            SplashWindow? spl = isFirstRun || projectPaths.Length > 0 ? new SplashWindow(0, 500) : null;
            spl?.Show();
            if (UserSettings.Settings.IsUpdated || isFirstRun) {
                UserSettings.Settings.IsFirstRun = false;
                UserSettings.Save<ISettings>();
            }

            if (UserSettings.Settings.WallpaperDir == string.Empty
                || !Directory.Exists(UserSettings.Settings.WallpaperDir)) {
                UserSettings.Settings.WallpaperDir = Path.Combine(Constants.CommonPaths.LibraryDir, Constants.FolderName.WpStoreFolderName);
                Directory.CreateDirectory(UserSettings.Settings.WallpaperDir);
            }
            // 初始化语言包（需在插件更新前，确保更新进度窗口文字有 i18n）
            ChangeLanguage(UserSettings.Settings.Language);
            Services.GetRequiredService<ISystemAudioCaptureService>().Initialize();

            // 检查是否有未完成的插件更新（异步，不阻塞 UI 线程）
            if (!TestProcessEnvironment.IsEnabled)
                _ = ((IPluginsUpdateServiceInit)Services.GetRequiredService<IPluginsUpdateService>()).InitAsync();

            UserSettings.Save<ISettings>();
            #endregion

            // Inno Setup deploys these for the EXE channel. MSIX installs only
            // immutable package files, so seed missing folders before UI/library startup.
            if (Constants.ApplicationType.IsMSIX) {
                try {
                    BuiltInWallpaperInstaller.InstallMissing(
                        Path.Combine(AppContext.BaseDirectory, Constants.FolderName.BuiltInWallpapersFolderName),
                        UserSettings.Settings.BuiltInWallpapersDir);
                }
                catch (Exception ex) {
                    ArcLog.GetLogger<App>().Error("Failed to deploy bundled MSIX wallpapers.", ex);
                }
            }

            // Deploy missing configuration and merge new default groups before UI reads them.
            try {
                UserDefaultsInstaller.Install(
                    Path.Combine(AppContext.BaseDirectory, Constants.FolderName.UserDefaultsFolderName),
                    Constants.CommonPaths.AppDataDir);
            }
            catch (Exception ex) {
                ArcLog.GetLogger<App>().Error("Failed to deploy bundled user defaults.", ex);
            }

            #region 启动相关后台服务
            try {
                // 启动针对从 Windows 发出的到该窗口的消息监听服务
                Services.GetRequiredService<WndProcMsgWindow>().Show();
                // 启动针对从外部设备发出的到该窗口的消息监听服务
                Services.GetRequiredService<IRawInputMsg>().Show();
                // 启动壁纸行为/状态监听服务
                _playbackTask = Services.GetRequiredService<PlaybackCoordinator>().RunAsync(_ctsPlayback.Token);
                // 启动托盘（后台）服务
                Services.GetRequiredService<MainWindow>().Show();
                InitMemorySharedContext();
            }
            catch (Exception ex) {
                spl?.Close();
                ArcLog.GetLogger<App>().Error(ex);
                MessageBox.Show(string.Format(
                    LanguageManager.Instance["Startup_CoreRuntimeFailed"],
                    ex.Message));
                return;
            }
            #endregion

            try {
                //restore wallpaper(s) from previous run.
                var wpControl = Services.GetRequiredService<IWallpaperControl>();
                _ = wpControl.RestoreWallpaperAsync();

                // 启动屏保服务（需要在"还原壁纸"后进行）
                bool isScrOn = UserSettings.Settings.IsScreenSaverOn;
                if (isScrOn) {
                    _ = Services.GetRequiredService<IScrControl>().StartAsync();
                }

                Task? uiStartup = null;
                if (projectPaths.Length > 0) uiStartup = OpenProjectsAsync(projectPaths);
                else if (isFirstRun) uiStartup = Services.GetRequiredService<IUIRunnerService>().ShowUIAsync();
                if (spl != null && uiStartup != null) _ = CloseStartupSplashAsync(uiStartup, spl);
            }
            catch (Exception ex) {
                spl?.Close();
                ArcLog.GetLogger<App>().Error(ex);
                MessageBox.Show(string.Format(
                    LanguageManager.Instance["Startup_CoreRuntimeFailed"],
                    ex.Message));
                return;
            }

            #region 事件绑定
            //need to load theme later stage of startu to update..
            this.Startup += (s, e) => {
                ChangeTheme(UserSettings.Settings.ApplicationTheme);
            };

            //Ref: https://github.com/Kinnara/ModernWpf/blob/master/ModernWpf/Helpers/ColorsHelper.cs
            SystemEvents.UserPreferenceChanged += (s, e) => {
                if (e.Category == UserPreferenceCategory.General) {
                    if (UserSettings.Settings.ApplicationTheme == AppTheme.Auto) {
                        ChangeTheme(AppTheme.Auto);
                    }
                }
            };

            this.SessionEnding += (s, e) => {
                if (e.ReasonSessionEnding == ReasonSessionEnding.Shutdown || e.ReasonSessionEnding == ReasonSessionEnding.Logoff) {
                    e.Cancel = true;
                    ArcLog.GetLogger<App>().Error($"SessionEnding: {e.ReasonSessionEnding}");
                    _ = ShutDownAsync();
                }
            };
            #endregion
        }

        private async Task CloseStartupSplashAsync(Task startup, SplashWindow splash) {
            bool failed = false;
            try {
                await startup;
                var runner = Services.GetRequiredService<IUIRunnerService>();
                // Process.Start returns before the WinUI window appears. Poll only
                // during cold startup; failures must not leave a permanent splash.
                var started = Stopwatch.StartNew();
                while (!IsShuttingDown && !runner.IsVisibleUI) {
                    if (started.Elapsed >= TimeSpan.FromSeconds(30))
                        throw new TimeoutException("The UI window did not become visible.");
                    await Task.Delay(100);
                }
            }
            catch (Exception ex) {
                failed = true;
                ArcLog.GetLogger<App>().Error(ex);
            }
            finally {
                if (!Dispatcher.HasShutdownStarted) await Dispatcher.InvokeAsync(splash.Close);
            }

            if (failed && !IsShuttingDown && !Dispatcher.HasShutdownStarted) {
                await Dispatcher.InvokeAsync(() => MessageBox.Show(LanguageManager.Instance["UIRunnerService_VirtualPaperExceptionGeneral"],
                    "Virtual Paper", MessageBoxButton.OK, MessageBoxImage.Error));
            }
        }

        private async Task OpenProjectsAsync(string[] paths) {
            // Only the secondary-process branch calls this before DI initialization.
            if (_serviceProvider != null) {
                await Services.GetRequiredService<IUIRunnerService>().OpenProjectsAsync(paths);
                return;
            }

            try {
                var client = new Grpc_CommandsService.Grpc_CommandsServiceClient(new NamedPipeChannel(".", Constants.CoreField.GrpcPipeServerName));
                var host = await client.GetActivationHostAsync(new Google.Protobuf.WellKnownTypes.Empty(), deadline: DateTime.UtcNow.AddSeconds(20));
                _ = Native.AllowSetForegroundWindow((uint)host.ProcessId);
                var request = new Grpc_ProjectPaths();
                request.Paths.AddRange(paths);
                await client.OpenProjectsAsync(request, deadline: DateTime.UtcNow.AddSeconds(20));
            }
            catch (Exception ex) {
                ArcLog.GetLogger<App>().Error(ex);
                await Dispatcher.InvokeAsync(() => MessageBox.Show(LanguageManager.Instance["Shell_ProjectOpenFailed"],
                    "Virtual Paper", MessageBoxButton.OK, MessageBoxImage.Error));
            }
            finally {
                // The secondary process has no services; exit without Core's shutdown workflow.
                await Dispatcher.InvokeAsync(() => Shutdown());
            }
        }

        private void InitMemorySharedContext() {
            var context = new SharedContext {
                BaseDir = AppDomain.CurrentDomain.BaseDirectory,
            };

            FileShared.Write(context);
        }

        private ServiceProvider ConfigureServices() {
            var provider = new ServiceCollection()
                .AddSingleton<IWallpaperControl, WallpaperControl>()
                .AddSingleton<IMonitorManager, MonitorManager>()
                .AddSingleton<IWallpaperPlaybackPolicy, WallpaperPlaybackPolicy>()
                .AddSingleton<PlaybackCoordinator>()
                .AddSingleton<IScrControl, ScrControl>()
                .AddSingleton<ISystemAudioCaptureService, SystemAudioCaptureService>()
                .AddSingleton<ISystemAudioSource>(services => services.GetRequiredService<ISystemAudioCaptureService>())
                .AddSingleton<ISystemAudioBackend, WasapiSystemAudioBackend>()
                .AddSingleton<IScreenSaverEnvironment, ScreenSaverEnvironment>()
                .AddSingleton<ScreenSaverPlaybackFactory>()
                .AddSingleton<IContentDialogService, ContentDialogService>()

                .AddSingleton<IWallpaperFactory, WallpaperFactory>()
                .AddSingleton<WallpaperLoopStore>()
                .AddSingleton<WallpaperLibraryResolver>()
                .AddSingleton<IWallpaperPlayModeFactory, WallpaperPlayModeFactory>()
                .AddSingleton<IWallpaperPlayModeFactory<WallpaperPlayRequest>, NormalModeFactory>()
                .AddSingleton<IWallpaperPlayModeFactory<string>, LoopModeFactory>()
                .AddSingleton<IWallpaperConfigFolderFactory, WallpaperConfigFolderFactory>()

                .AddSingleton<IJobService, JobService>()
                .AddSingleton<IRawInputMsg, RawInputMsgWindow>()
                .AddSingleton<IUIRunnerService, UIRunnerService>()
                .AddSingleton<IUserSettingsService, UserSettingsService>()
                .AddSingleton<IAppUpdaterService, GithubUpdaterService>()
                .AddSingleton<IPluginsUpdateService, PluginsUpdateService>()
                .AddSingleton<IInstallerUpdateService, InstallerUpdateService>()
                .AddSingleton<IAppBuildService, AppBuildService>()
                .AddSingleton<IDownloadService, MultiDownloadService>()
                .AddSingleton<IWindowService, WindowService>()
                .AddSingleton<INativeService, NativeService>()
                .AddSingleton<IJsonSaver, JsonSaverWrapper>()
                .AddTransient<IDispatcherTimer, DispatcherTimerAdapter>()
                .AddTransient<IProcessLauncher, ProcessLauncher>()
                .AddTransient<IPowerService, PowerService>()
                .AddTransient<IGithubReleaseClient, GithubReleaseClient>()
                .AddTransient<IVersionComparer, AssemblyVersionComparer>()

                .AddSingleton<WallpaperControlServer>()
                .AddSingleton<MonitorManagerServer>()
                .AddSingleton<UserSettingServer>()
                .AddSingleton<AppUpdateServer>()
                .AddSingleton<CommandsServer>()
                .AddSingleton<ScrCommandsServer>()
                .AddSingleton<SystemAudioServer>()
                .AddSingleton<TwoWayServer>()

                .AddSingleton<WndProcMsgWindow>()
                .AddSingleton<MainWindow>()
                .AddTransient<DebugLog>()
                .AddTransient<AppUpdaterWindow>()
                .AddTransient<AppUpdaterWindowViewModel>()
                .AddTransient<PluginUpdateWindow>()

                .AddTransient<TrayCommand>()

                .BuildServiceProvider();

            return provider;
        }

        private NamedPipeServer ConfigureGrpcServer() {
            var server = new NamedPipeServer(Constants.CoreField.GrpcPipeServerName);

            Grpc_WallpaperControlService.BindService(server.ServiceBinder, _serviceProvider.GetRequiredService<WallpaperControlServer>());
            Grpc_MonitorManagerService.BindService(server.ServiceBinder, _serviceProvider.GetRequiredService<MonitorManagerServer>());
            Grpc_UserSettingsService.BindService(server.ServiceBinder, _serviceProvider.GetRequiredService<UserSettingServer>());
            Grpc_UpdateService.BindService(server.ServiceBinder, _serviceProvider.GetRequiredService<AppUpdateServer>());
            Grpc_CommandsService.BindService(server.ServiceBinder, _serviceProvider.GetRequiredService<CommandsServer>());
            Grpc_ScrCommandsService.BindService(server.ServiceBinder, _serviceProvider.GetRequiredService<ScrCommandsServer>());
            Grpc_SystemAudioService.BindService(server.ServiceBinder, _serviceProvider.GetRequiredService<SystemAudioServer>());
            Grpc_TwoWayService.BindService(server.ServiceBinder, _serviceProvider.GetRequiredService<TwoWayServer>());
            server.Start();

            return server;
        }

        private static void LogUnhandledException(Exception exception, string source)
            => ArcLog.GetLogger<App>().Error(source, exception);

        private void SetupUnhandledExceptionLogging() {
            // 当.NET应用程序域中的任何线程抛出了未捕获的异常时，会触发此事件
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                LogUnhandledException((Exception)e.ExceptionObject, "AppDomain.CurrentDomain.UnhandledException");

            // 对于WPF应用程序，如果UI线程（Dispatcher线程）上发生的未捕获异常，会触发此事件
            Dispatcher.UnhandledException += (s, e) =>
                LogUnhandledException(e.Exception, "Application.Current.DispatcherUnhandledException");

            // 在异步编程中，如果一个Task（任务）完成了但其结果（无论是成功还是失败）未被观察（即没有使用await关键字等待或订阅Result属性），那么UnobservedTaskException事件会在垃圾回收时触发
            //ref: https://docs.microsoft.com/en-us/dotnet/api/system.threading.tasks.taskscheduler.unobservedtaskexception?redirectedfrom=MSDN&view=net-6.0
            TaskScheduler.UnobservedTaskException += (s, e) =>
                LogUnhandledException(e.Exception, "TaskScheduler.UnobservedTaskException");
        }

        public static void ChangeTheme(AppTheme theme) {
            try {
                theme = theme == AppTheme.Auto ? ThemeUtil.GetWindowsTheme() : theme;
                ApplicationTheme applicationTheme = theme == AppTheme.Light
                    ? ApplicationTheme.Light : ApplicationTheme.Dark;

                Application.Current.Dispatcher.Invoke(() => {
                    ApplicationThemeManager.Apply(applicationTheme, updateAccent: false);
                    foreach (var window in Application.Current.Windows.OfType<MainWindow>())
                        window.ApplyTrayTheme();
                });
            }
            catch (Exception e) {
                ArcLog.GetLogger<App>().Error(e);
            }
            ArcLog.GetLogger<App>().Info($"Theme changed: {theme}");
        }

        public static void ChangeLanguage(string lang) {
            if (lang == string.Empty) return;

            Application.Current.Dispatcher.Invoke(() => {
                LanguageManager.Instance.ChangeLanguage(new CultureInfo(lang));
            });
        }

        public static void AppUpdateDialog(AppUpdaterEventArgs e) {
            _updateNotify = false;
            var windowService = Services.GetRequiredService<IWindowService>();

            // Both installer-style and restart-style updates use AppUpdaterWindow
            windowService.Show<AppUpdaterWindow>(e.Release, bringToFront: true);
        }

        private static int _updateNotifyAmt = 1;
        private static bool _updateNotify = false;
        private void AppUpdateChecked(object sender, AppUpdaterEventArgs e) {
            _ = Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, new ThreadStart(delegate {
                if (e.UpdateStatus == AppUpdateStatus.Available) {
                    if (_updateNotifyAmt > 0) {
                        _updateNotifyAmt--;
                        _updateNotify = true;

                        var updater = Services.GetRequiredService<IAppUpdaterService>();
                        var isRestart = updater.LastReleaseInfo?.IsPluginsUpdate == true;
                        var toastKey = isRestart
                            ? Constants.I18n.Find_New_Version_Restart
                            : Constants.I18n.Settings_General_Version_FindNew;

                        new ToastContentBuilder()
                            .AddText(LanguageManager.Instance[toastKey])
                            .Show();
                    }

                    //If UI program already running then notification is displayed withing the it.
                    if (!Services.GetRequiredService<IUIRunnerService>().IsVisibleUI && _updateNotify) {
                        AppUpdateDialog(e);
                    }
                }
                ArcLog.GetLogger<App>().Info($"AppUpdate status: {e.UpdateStatus}");
            }));
        }

        private static async Task TryInstallerUpdateAsync() {
            // Execute pending installer update before cleanup
            var installerFlagPath = Constants.CommonPaths.InstallerUpdateFlagPath;
            if (File.Exists(installerFlagPath)) {
                try {
                    var installerService = Services.GetRequiredService<IInstallerUpdateService>();
                    await installerService.ExecuteAsync();
                }
                catch (Exception ex) {
                    ArcLog.GetLogger<App>().Error($"Failed to execute installer: {ex.Message}");
                }
            }
        }

        public static volatile bool IsShuttingDown;
        public static async Task ShutDownAsync(bool isForce = false) {
            if (!isForce) {
                var uiRunner = Services.GetRequiredService<IUIRunnerService>();
                var canClose = await uiRunner.RequestUICloseAsync();
                if (!canClose) {
                    ArcLog.GetLogger<App>().Info("Shutdown cancelled by UI.");
                    return; // UI 拒绝关闭，终止 shutdown
                }
            }

            await TryInstallerUpdateAsync();

            IsShuttingDown = true;
            try {
                _ctsPlayback.Cancel();
                if (_playbackTask != null) await _playbackTask;
                Jobs?.Close();
                Jobs?.Dispose();
                ((ServiceProvider)Services)?.Dispose();
                ((App)Current)._grpcServer?.Kill();
                ((App)Current)._grpcServer?.Dispose();
                if (!TestProcessEnvironment.IsEnabled) ToastNotificationManagerCompat.Uninstall();

                if (UserSettings.Settings.IsUpdated) {
                    UserSettings.Settings.IsUpdated = false;
                    UserSettings.Save<ISettings>();
                }
            }
            catch (InvalidOperationException) { /* not initialised */ }

            Application.Current.Dispatcher.Invoke(Application.Current.Shutdown);
        }

        private readonly IServiceProvider _serviceProvider = null!;
        private readonly Mutex _mutex = new(false, Constants.CoreField.UniqueAppUid);
        private readonly NamedPipeServer _grpcServer = null!;
        private static readonly CancellationTokenSource _ctsPlayback = new();
        private static Task? _playbackTask;
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();
    }
}
