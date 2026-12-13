using System;
using System.Threading.Tasks;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VirtualPaper.AppSettingsPanel.ViewModels;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.UIComponent.Dialogs;
using VirtualPaper.UIComponent.Navigation;
using VirtualPaper.UIComponent.Utils;
using Windows.System;
using static VirtualPaper.Common.Constants.I18n;

namespace VirtualPaper.AppSettingsPanel.Views;

public sealed partial class PrivacySetting : Page {
    public PrivacySettingViewModel ViewModel { get; } = AppServiceLocator.Services.GetRequiredService<PrivacySettingViewModel>();

    public PrivacySetting() { InitializeComponent(); }

    private async void Page_Loaded(object sender, RoutedEventArgs e) {
        if (_loaded) return;
        _loaded = true;
        _window = ArcWindowManager.MainWindow;
        if (_window != null) _window.Activated += Window_Activated;
        LanguageUtil.LanguageUpdated += Language_Updated;
        _audio.StateChanged += Audio_StateChanged;
        await RefreshAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) {
        _loaded = false;
        if (_window != null) _window.Activated -= Window_Activated;
        _window = null;
        LanguageUtil.LanguageUpdated -= Language_Updated;
        _audio.StateChanged -= Audio_StateChanged;
    }

    private void Audio_StateChanged(object? sender, EventArgs e) {
        // UI 忙碌时只保留一次待处理刷新，执行时读取最新状态
        if (Interlocked.Exchange(ref _audioUpdateQueued, 1) != 0) return;
        if (!DispatcherQueue.TryEnqueue(() => {
            Interlocked.Exchange(ref _audioUpdateQueued, 0);
            if (_loaded) ViewModel.UpdateAudioState();
        })) Interlocked.Exchange(ref _audioUpdateQueued, 0);
    }

    private void Language_Updated(object? sender, EventArgs e) => ViewModel.UpdateItems(relocalize: true);
    private async void Window_Activated(object sender, WindowActivatedEventArgs e) {
        if (e.WindowActivationState != WindowActivationState.Deactivated) await RefreshAsync();
    }

    private async Task RefreshAsync() {
        try { await ViewModel.RefreshAsync(); }
        catch (Exception ex) { ReportError(ex); }
    }

    private async void Manage_Click(object sender, RoutedEventArgs e) {
        if (_handlingAction || sender is not Button { Tag: PrivacyAction action }) return;
        _handlingAction = true;
        try {
            switch (action) {
                case PrivacyAction.Location: await OpenSettingsAsync("ms-settings:privacy-location"); break;
                case PrivacyAction.Startup: await OpenSettingsAsync("ms-settings:startupapps"); break;
                case PrivacyAction.Input: await EditInputAsync(); break;
                case PrivacyAction.Performance:
                    Frame.Navigate(typeof(PerformanceSetting), null, NavigationAnimation.CreateTransition(
                        AppServiceLocator.Services.GetRequiredService<IUserSettingsClient>().Settings));
                    break;
                case PrivacyAction.AiNotice:
                    await LegalDocumentDialog.ShowAsync(this, LanguageUtil.GetI18n(Settings_Privacy_Ai), "ai-processing-and-rights");
                    break;
                case PrivacyAction.SystemAudio:
                    bool enable = !ViewModel.AudioEnabled;
                    if (enable && !await ConfirmAudioAsync()) break;
                    await ViewModel.SetAudioEnabledAsync(enable);
                    break;
            }
        }
        catch (Exception ex) { ReportError(ex); }
        finally { _handlingAction = false; }
    }

    private async Task<bool> ConfirmAudioAsync() {
        var dialog = new ArcContentDialog {
            Title = LanguageUtil.GetI18n(SystemAudio_ConsentTitle),
            Content = new TextBlock { Text = LanguageUtil.GetI18n(SystemAudio_ConsentBody), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = LanguageUtil.GetI18n(SystemAudio_Allow), CloseButtonText = LanguageUtil.GetI18n(Text_Cancel),
            DefaultButton = ContentDialogButton.Close, DialogWidth = 560,
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(dialog, "Settings.Privacy.Audio.Consent");
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private static async Task OpenSettingsAsync(string uri) {
        if (!await Launcher.LaunchUriAsync(new Uri(uri)))
            throw new InvalidOperationException(LanguageUtil.GetI18n(Settings_Privacy_OpenFailed));
    }

    private async Task EditInputAsync() {
        var modes = new ComboBox {
            Header = LanguageUtil.GetI18n(Settings_Privacy_Input), HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { LanguageUtil.GetI18n(Text_Off), LanguageUtil.GetI18n(Settings_Privacy_Mouse), LanguageUtil.GetI18n(Settings_Privacy_MouseKeyboard) },
            SelectedIndex = Enum.IsDefined(ViewModel.InputForward) ? (int)ViewModel.InputForward : 0
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(modes, "Settings.Privacy.Input.Mode");
        var outsideDesktop = new CheckBox {
            Content = new TextBlock { Text = LanguageUtil.GetI18n(Settings_Privacy_MouseOutside), TextWrapping = TextWrapping.Wrap },
            IsChecked = ViewModel.ForwardMouseOutsideDesktop, IsEnabled = modes.SelectedIndex > 0
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(outsideDesktop, "Settings.Privacy.Input.OutsideDesktop");
        modes.SelectionChanged += (_, _) => outsideDesktop.IsEnabled = modes.SelectedIndex > 0;
        var content = new StackPanel { Spacing = 16 };
        content.Children.Add(new TextBlock { Text = LanguageUtil.GetI18n(Settings_Privacy_InputDescription), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(modes); content.Children.Add(outsideDesktop);
        var dialog = new ArcContentDialog {
            Title = LanguageUtil.GetI18n(Settings_Privacy_Input), Content = content, DialogWidth = 540,
            PrimaryButtonText = LanguageUtil.GetI18n(Text_Save), CloseButtonText = LanguageUtil.GetI18n(Text_Cancel),
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(dialog, "Settings.Privacy.Input.Dialog");
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.SaveInputAsync((InputForwardMode)modes.SelectedIndex, outsideDesktop.IsChecked == true);
    }

    private async void Document_Click(object sender, RoutedEventArgs e) {
        if (_handlingAction || sender is not HyperlinkButton { Tag: string section, Content: TextBlock label }) return;
        _handlingAction = true;
        try { await LegalDocumentDialog.ShowAsync(this, label.Text, section); }
        catch (Exception ex) { ReportError(ex); }
        finally { _handlingAction = false; }
    }

    private static void ReportError(Exception ex) {
        ArcLog.GetLogger<PrivacySetting>().Error(ex);
        GlobalMessageUtil.ShowException(ex);
    }

    private Window? _window;
    private readonly ISystemAudioClient _audio = AppServiceLocator.Services.GetRequiredService<ISystemAudioClient>();
    private bool _loaded;
    private int _audioUpdateQueued;
    private bool _handlingAction;
}
