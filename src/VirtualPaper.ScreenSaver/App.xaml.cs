using System.Text.Json;
using System.Windows;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.ScreenSaver.Runtime;

namespace VirtualPaper.ScreenSaver {
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application {
        public App() {
        }

        private async void Application_Startup(object sender, StartupEventArgs e) {
            SetupUnhandledExceptionLogging();

            try {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                _host = new ScreenSaverHost();
                Exit += (_, _) => _host.Dispose();
                await _host.StartAsync(e.Args);
            }
            catch (OperationCanceledException) when (_host?.IsStopping == true) { }
            catch (Exception ex) {
                LogUnhandledException(ex, "Startup");
                WriteToParent(new VirtualPaperMessageWallpaperLoaded { Success = false });
                Shutdown(1);
            }
        }

        private void SetupUnhandledExceptionLogging() {
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                LogUnhandledException((Exception)e.ExceptionObject, "AppDomain.CurrentDomain.UnhandledException");

            Dispatcher.UnhandledException += (s, e) =>
                LogUnhandledException(e.Exception, "Application.Current.DispatcherUnhandledException");

            TaskScheduler.UnobservedTaskException += (s, e) =>
                LogUnhandledException(e.Exception, "TaskScheduler.UnobservedTaskException");
        }

        private void LogUnhandledException(Exception exception, string source) {
            WriteToParent(new VirtualPaperMessageConsole() {
                MsgType = ConsoleMessageType.Error,
                Message = $"Unhandled Error: {exception.Message}",
            });
        }

        public static void WriteToParent(IpcMessage obj) {
            Console.WriteLine(JsonSerializer.Serialize(obj, IpcMessageContext.Default.IpcMessage));
        }

        public static void ShutDown(int exitCode = 0) {
            var application = Application.Current;
            if (application == null || application.Dispatcher.HasShutdownStarted) return;
            // 输入线程不阻塞等待 UI，窗口关闭时不再递归调用 Shutdown
            _ = application.Dispatcher.BeginInvoke(() => application.Shutdown(exitCode));
        }

        private ScreenSaverHost? _host;
    }
}
