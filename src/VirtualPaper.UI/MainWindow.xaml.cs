using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.PInvoke;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Common.Utils.ThreadContext;
using VirtualPaper.EditPanel;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Grpc.Service.TwoWay;
using VirtualPaper.IntelligentPanel.Services;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.UI.Services;
using VirtualPaper.UIComponent;
using VirtualPaper.UIComponent.Templates;
using VirtualPaper.UIComponent.Utils;
using WinRT.Interop;
using WinUIEx;

namespace VirtualPaper.UI {
    /// <summary>
    /// An empty window that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class MainWindow : ArcWindow {
        public override ArcWindowHost ContentHost => this.MainHost;
        public override NavigationView AppNavView => this.NavigationViewControl;
        public override bool IsMainWindow => true;
        public override ArcWindowManagerKey Key => _windowKey;

        public MainWindow(IUserSettingsClient userSettings, ICommandsClient commandsClient, ITwoWayClient twoWayClient, IntelligentTaskCloseCoordinator intelligentTasks)
            : base(userSettings.Settings.ApplicationTheme, userSettings.Settings.SystemBackdrop) {
            _windowKey = new ArcWindowManagerKey(ArcWindowKey.Main);
            _userSettings = userSettings;
            _intelligentTasks = intelligentTasks;
            this.InitializeComponent();
            this.InitWindowConst();
            base.InitializeWindow();
            InitializeNavigation();

            _commandsClient = commandsClient;
            _twoWayClient = twoWayClient;
            _projectOpens = new ProjectOpenCoordinator(commandsClient, OpenProjectsAsync, ReportProjectOpenError);
            _commandsClient.UIRecieveCmd += CommandsClient_UIRecieveCmd;
            _twoWayClient.MessageReceived += TwoWayClient_MessageReceived;
            this.AppWindow.Closing += AppWindow_Closing;
            this.Closed += MainWindow_Closed;
            MainGrid.Loaded += async (_, _) => {
                if (NavigationViewControl.SelectedItem is NavigationViewItem { Tag: Type page }) SubmitNavigation(new(page));
                await _projectOpens.StartAsync();
            };
        }

        private bool _isSafeToClose = false;
        private int _isCheckingClose = 0;
        private async void AppWindow_Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args) {
            if (_isSafeToClose) return;

            args.Cancel = true;

            if (Interlocked.CompareExchange(ref _isCheckingClose, 1, 0) != 0) {
                return; // 锁被占用，忽略后续的重复点击，不再进入执行
            }

            try {
                bool canClose = await CheckCanCloseAsync();
                if (canClose) {
                    await CloseConfirmedAsync();
                }
            }
            catch (Exception ex) {
                ArcLog.GetLogger<MainWindow>().Error(ex);
                GlobalMessageUtil.ShowException(ex, arcWindow: this);
            }
            finally {
                Interlocked.Exchange(ref _isCheckingClose, 0);
            }
        }

        private readonly IntelligentTaskCloseCoordinator _intelligentTasks;
        private Task<bool>? _closeCheckTask;
        private Task<bool> CheckCanCloseAsync() => CrossThreadInvoker.InvokeOnUIThreadAsync(async () => {
            // IPC arrives on a receive thread. All editor access and dialogs belong
            // to the UI thread; concurrent exit requests share the same decision.
            if (Volatile.Read(ref _isClosing) != 0) return true;
            if (_closeCheckTask != null) return await _closeCheckTask;
            _closeCheckTask = CheckPagesAndTasksAsync();
            try { return await _closeCheckTask; }
            finally { _closeCheckTask = null; }
        });

        private async Task<bool> CheckPagesAndTasksAsync() {
            await _projectOpens.PauseAsync();
            bool canClose = false;
            try {
                canClose = await NaviContent.CheckAllPagesCanCloseAsync() && await _intelligentTasks.CanCloseAsync();
                return canClose;
            }
            finally {
                if (!canClose) {
                    _ = _projectOpens.ResumeAsync();
                }
            }
        }

        private Task ProcessPendingProjectsAsync() =>
            CrossThreadInvoker.InvokeOnUIThreadAsync(_projectOpens.ProcessAsync);

        private async Task OpenProjectsAsync(IReadOnlyList<string> paths) {
            // 同步进入项目页后读取工作区；同页打开也覆盖尚未执行的返回请求
            SubmitNavigation(new(typeof(Edit)));
            if (!NaviContent.PageMap.TryGetValue(typeof(Edit), out var page) || page is not Edit editor)
                throw new InvalidOperationException("The project workspace is not available.");
            await editor.OpenProjectsAsync(paths);
        }

        private void ReportProjectOpenError(Exception ex) {
            ArcLog.GetLogger<MainWindow>().Error(ex);
            GlobalMessageUtil.ShowException(ex, arcWindow: this);
        }

        private int _isClosing;
        private async Task CloseConfirmedAsync(TwoWayMessage? closeResult = null) {
            bool initiateClose = Interlocked.Exchange(ref _isClosing, 1) == 0;
            if (initiateClose) {
                _projectOpens.Stop();
            }
            // 所有关闭确认已通过，先隐藏窗口，再并行取消任务和通知 Core
            Task cleanup = initiateClose ? CrossThreadInvoker.InvokeOnUIThreadAsync(async () => {
                this.Hide();
                await _intelligentTasks.CommitCloseAsync();
            }) : Task.CompletedTask;
            Task handshake = Task.CompletedTask;
            if (initiateClose) handshake = NotifyCoreClosingAsync(closeResult);
            else if (closeResult != null) handshake = SendCloseResultAsync(closeResult);
            try { await Task.WhenAll(cleanup, handshake); }
            catch (Exception ex) { ArcLog.GetLogger<MainWindow>().Error(ex); }
            finally {
                // 已批准关闭，清理失败也不能留下不可见且无法再次关闭的窗口
                if (initiateClose) CrossThreadInvoker.InvokeOnUIThread(() => {
                    _isSafeToClose = true;
                    this.Close();
                });
            }
        }

        private async Task NotifyCoreClosingAsync(TwoWayMessage? closeResult) {
            try {
                await _commandsClient.NotifyUIClosingAsync().WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex) {
                ArcLog.GetLogger<MainWindow>().Warn($"Could not notify Core that UI is closing: {ex.Message}");
            }
            // 保留先通知 Core、后发送确认回执的顺序；它们与任务清理并行
            if (closeResult != null) await SendCloseResultAsync(closeResult);
        }

        private async Task SendCloseResultAsync(TwoWayMessage closeResult) {
            try {
                // The response stream must not prevent an approved close forever.
                await _twoWayClient.SendMessageAsync(closeResult).WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex) {
                ArcLog.GetLogger<MainWindow>().Warn($"Could not send UI close result: {ex.Message}");
            }
        }

        private void InitWindowConst() {
            WindowConsts.ArcWindowInstance = this;
            WindowConsts.WindowHandle = WindowNative.GetWindowHandle(this);
        }

        private void MainWindow_Closed(object sender, WindowEventArgs args) {
            DisposeNavigation();
            App.ShutDown();
        }

        #region ipc
        private void CommandsClient_UIRecieveCmd(object? sender, int e) {
            HandleIpcMessage(e);
        }

        private async void TwoWayClient_MessageReceived(object? sender, TwoWayMessage e) {
            try {
                switch (e.Type) {
                    case "REQUEST_CLOSE":
                        var canClose = await CheckCanCloseAsync();
                        
                        var closeResult = new TwoWayMessage {
                            Type = "UI_CLOSE_RESULT",
                            RequestId = e.RequestId,
                            Payload = canClose.ToString()
                        };
                        
                        if (canClose) {
                            // Arm the watchdog before sending the result or disposing the stream.
                            await CloseConfirmedAsync(closeResult);
                        }
                        else await _twoWayClient.SendMessageAsync(closeResult);
                        break;
                }
            }
            catch (Exception ex) {
                ArcLog.GetLogger<MainWindow>().Error($"TwoWay message handling failed: {ex.Message}");
            }
        }

        private async void HandleIpcMessage(int type) {
            try {
                MessageType messageType = (MessageType)type;
                switch (messageType) {
                    case MessageType.cmd_open_projects:
                        await ProcessPendingProjectsAsync();
                        break;
                    case MessageType.cmd_active:
                        CrossThreadInvoker.InvokeOnUIThread(() => {
                            if (Volatile.Read(ref _isClosing) != 0) return;
                            var hwnd = WindowConsts.WindowHandle;
                            Native.ShowWindow(hwnd, (uint)Native.SHOWWINDOW.SW_RESTORE);
                            _ = Native.SetForegroundWindow(hwnd);
                        });
                        break;
                    case MessageType.cmd_close:
                        var canClose = await CheckCanCloseAsync();
                        if (canClose) {
                            await CloseConfirmedAsync();
                        }
                        break;
                    default:
                        throw new InvalidOperationException($"Unsupported message type: {messageType}");
                }
            }
            catch (Exception ex) {
                ArcLog.GetLogger<MainWindow>().Error(ex);
            }
        }
        #endregion

        private void LightAndDarkButton_Click(object sender, RoutedEventArgs e) {
            LightAndDarkButton.IsEnabled = false;
            try {
                var nxTheme = GetNextTheme(ArcThemeUtil.MainWindowAppTheme);
                UpdateThemeFromThemeBtnClick(nxTheme);
                _userSettings.Settings.ApplicationTheme = nxTheme;
                _userSettings.SaveAsync<ISettings>();
            }
            finally {
                LightAndDarkButton.IsEnabled = true;
            }
        }

        private static AppTheme GetNextTheme(AppTheme current) {
            return current switch {
                AppTheme.Light => AppTheme.Dark,
                AppTheme.Dark => AppTheme.Auto,
                AppTheme.Auto => AppTheme.Light,
                _ => AppTheme.Light
            };
        }

        private readonly IUserSettingsClient _userSettings;
        private readonly ICommandsClient _commandsClient;
        private readonly ITwoWayClient _twoWayClient;
        private readonly ArcWindowManagerKey _windowKey;
        private readonly ProjectOpenCoordinator _projectOpens;
    }
}
