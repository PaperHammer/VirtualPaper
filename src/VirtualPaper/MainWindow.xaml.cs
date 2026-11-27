using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Toolkit.Uwp.Notifications;
using VirtualPaper.Common;
using VirtualPaper.Cores.PipeControl;
using VirtualPaper.Cores.PlaybackControl;
using VirtualPaper.Cores.WpControl;
using VirtualPaper.lang;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services.Interfaces;
using Wpf.Ui.Controls;
using Wpf.Ui.Appearance;
using MenuItem = System.Windows.Controls.MenuItem;

namespace VirtualPaper {
    /// <summary>
    /// MainWindow.xaml 的交互逻辑
    /// </summary>
    public partial class MainWindow : Window {
        public MainWindow(
            IUIRunnerService uiRunner,
            IUserSettingsService userSettingsService,
            IWallpaperControl wpControl,
            IWallpaperPlaybackPolicy playbackPolicy) {
            InitializeComponent();
            // Keep acceptance clicks scoped to their own tray icon when another
            // VirtualPaper instance is already running on the user's desktop.
            if (TestProcessEnvironment.IsEnabled)
                notifyIcon.TooltipText = $"Virtual Paper ({Environment.ProcessId}:{TestProcessEnvironment.SessionId})";

            _uiRunnerService = uiRunner;
            _wpControl = wpControl;
            _playbackPolicy = playbackPolicy;
            _userSettingsService = userSettingsService;

            _playbackPolicy.PlaybackStatusChanged += PlaybackPolicy_PlaybackStatusChanged;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e) {
            WindowInteropHelper wndHelper = new(this);
            Constants.Runtime.MainWindowHwnd = wndHelper.Handle;
        }

        internal void ApplyTrayTheme() => ApplicationThemeManager.Apply(trayMenu);

        private void TrayMenu_Opened(object sender, RoutedEventArgs e) => ApplyTrayTheme();

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e) {
            notifyIcon.Dispose();
            if (!TestProcessEnvironment.IsEnabled) ToastNotificationManagerCompat.Uninstall();
        }

        private void Window_SourceInitialized(object sender, EventArgs e) {
            if (TestProcessEnvironment.IsEnabled) return;
            new ToastContentBuilder()
                .AddText(LanguageManager.Instance["Virtual_Paper_isRunning"])
                .AddText(LanguageManager.Instance["Virtual_Paper_isRunning_Greetings"])
                .Show();
        }

        private async void NotifyIcon_LeftDoubleClick(Wpf.Ui.Tray.Controls.NotifyIcon sender, RoutedEventArgs e) {
            await _uiRunnerService.ShowUIAsync();
            e.Handled = true;
        }

        private async void OpenAppMenuItem_Click(object sender, RoutedEventArgs e) {
            await _uiRunnerService.ShowUIAsync();
        }

        private void CloseAllWpMenuItem_Click(object sender, RoutedEventArgs e) {
            _wpControl.CloseAllWallpapers();
        }

        private void PauseAllWpMenuItem_Click(object sender, RoutedEventArgs e) {
            if (_playbackPolicy.WallpaperPlaybackStatus == PlaybackStatus.Play) {
                _playbackPolicy.WallpaperPlaybackStatus = PlaybackStatus.Paused;
                pauseMenuItem.Icon = new SymbolIcon() {
                    Height = 25,
                    Width = 25,
                    Symbol = SymbolRegular.Checkmark20,
                };
            }
            else {
                _playbackPolicy.WallpaperPlaybackStatus = PlaybackStatus.Play;
                pauseMenuItem.IsChecked = false;
                pauseMenuItem.Icon = new SymbolIcon() {
                    Height = 25,
                    Width = 25,
                };
            }
        }

        private void ReportBugMenuItem_Click(object sender, RoutedEventArgs e) {
            ProcessStartInfo startInfo = new() {
                FileName = "cmd",
                Arguments = $"/c start https://github.com/PaperHammer/virtualpaper/issues",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(startInfo);
        }

        private void ExitMenuItem_Click(object sender, RoutedEventArgs e) {
            _ = App.ShutDownAsync();
        }

        private void PlaybackPolicy_PlaybackStatusChanged(object? sender, PlaybackStatus e) {
            _ = System.Windows.Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, new ThreadStart(delegate {
                pauseMenuItem.IsChecked = e == PlaybackStatus.Paused;
            }));
        }

        private void IsOnSrcsaver(object sender, RoutedEventArgs e) {
            ChangeScrStatu((MenuItem)sender);
        }

        private void IsOnRunningLock(object sender, RoutedEventArgs e) {
            ChangeRunLockStatu((MenuItem)sender);
        }

        private void ChangeRunLockStatu(MenuItem mi) {
            string tag = mi.Tag.ToString()!;
            SetRunLock(!(tag == "On"));

            UpdateSettings();
        }

        private void ChangeScrStatu(MenuItem mi) {
            string tag = mi.Tag.ToString()!;
            SetScr(!(tag == "On"));

            UpdateSettings();
        }

        private void DeNone_Click(object sender, RoutedEventArgs e) {
            ResetDe();
            deNone.Icon = new SymbolIcon() { Height = 25, Width = 25, Symbol = SymbolRegular.CircleSmall20 };
            deNone.Tag = "On";

            UpdateSettings();
        }

        private void DeBubble_Click(object sender, RoutedEventArgs e) {
            ResetDe();
            deBubble.Icon = new SymbolIcon() { Height = 25, Width = 25, Symbol = SymbolRegular.CircleSmall20 };
            deBubble.Tag = "On";

            UpdateSettings();
        }

        private void SrcsaverSubOpen(object sender, RoutedEventArgs e) {
            if (sender == e.Source) {
                InitScrData();
                srcsaverMenuItem.IsSubmenuOpen = true;
                Keyboard.Focus(srcsaver);
            }
        }

        private void InitScrData() {
            bool isOn = _userSettingsService.Settings.IsScreenSaverOn;
            SetScr(isOn);

            isOn = _userSettingsService.Settings.IsRunningLock;
            SetRunLock(isOn);

            ResetDe();
            var de = _userSettingsService.Settings.ScreenSaverEffect;
            switch (de) {
                case ScrEffect.None:
                    deNone.Icon = new SymbolIcon() { Height = 25, Width = 25, Symbol = SymbolRegular.CircleSmall20 };
                    deNone.Tag = "On";
                    break;
                case ScrEffect.Bubble:
                    deBubble.Icon = new SymbolIcon() { Height = 25, Width = 25, Symbol = SymbolRegular.CircleSmall20 };
                    deBubble.Tag = "On";
                    break;
            }
        }

        private void SetRunLock(bool isOn) {
            lockScr.Icon = new SymbolIcon() {
                Height = 25,
                Width = 25,
                Symbol = isOn ? SymbolRegular.Checkmark20 : SymbolRegular.Empty,
            };
            lockScr.Tag = isOn ? "On" : "Off";
        }

        private void SetScr(bool isOn) {
            srcsaver.Icon = new SymbolIcon() {
                Height = 25,
                Width = 25,
                Symbol = isOn ? SymbolRegular.Checkmark20 : SymbolRegular.Empty,
            };
            srcsaver.Tag = isOn ? "On" : "Off";
            lockScr.IsEnabled = isOn;
            deNone.IsEnabled = isOn;
            deBubble.IsEnabled = isOn;
        }

        private void ResetDe() {
            deNone.Icon = new SymbolIcon() { Height = 25, Width = 25, Symbol = SymbolRegular.Empty };
            deNone.Tag = "Off";
            deBubble.Icon = new SymbolIcon() { Height = 25, Width = 25, Symbol = SymbolRegular.Empty };
            deBubble.Tag = "Off";
        }

        private async void UpdateSettings() {
            _userSettingsService.Settings.IsScreenSaverOn = srcsaver.Tag.ToString() == "On";
            _userSettingsService.Settings.IsRunningLock = lockScr.Tag.ToString() == "On";
            _userSettingsService.Settings.ScreenSaverEffect
                = deNone.Tag.ToString() == "On" ? ScrEffect.None : ScrEffect.Bubble;
            _userSettingsService.Save<ISettings>();

            var pipeClient = App.Services.GetRequiredService<TrayCommand>();
            await pipeClient.SendMsgToUIAsync(Constants.PipeControlField.CmdUpdateScrSettings);
        }

        private readonly IUIRunnerService _uiRunnerService;
        private readonly IWallpaperControl _wpControl;
        private readonly IWallpaperPlaybackPolicy _playbackPolicy;
        private readonly IUserSettingsService _userSettingsService;
    }
}
