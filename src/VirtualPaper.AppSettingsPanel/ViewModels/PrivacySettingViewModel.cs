using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using VirtualPaper.AppSettingsPanel.Utils;
using VirtualPaper.Common;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Models.Mvvm;
using VirtualPaper.UIComponent.Utils;
using static VirtualPaper.Common.Constants.I18n;

namespace VirtualPaper.AppSettingsPanel.ViewModels;

public enum PrivacyAction { None, Location, Startup, Input, Performance, AiNotice }

public sealed record PrivacyPermissionItem(string Id, string Glyph, string TitleKey, string DescriptionKey,
    string StatusKey, PrivacyAction Action, string ActionKey = Settings_Privacy_Manage) {
    public bool CanManage => Action != PrivacyAction.None;
    public string StatusAutomationId => $"Settings.Privacy.{Id}.Status";
    public string ManageAutomationId => $"Settings.Privacy.{Id}.Manage";
}

public sealed class PrivacySettingViewModel : ObservableObject {
    public PrivacySettingViewModel(IUserSettingsClient settings, IPrivacyStatusReader statusReader, IAiUseNoticeService aiNotice) {
        _settings = settings;
        _statusReader = statusReader;
        _aiNotice = aiNotice;
        UpdateItems();
    }

    public IReadOnlyList<PrivacyPermissionItem> Items { get; private set; } = [];
    public InputForwardMode InputForward => _settings.Settings.InputForward;
    public bool ForwardMouseOutsideDesktop => _settings.Settings.MouseInputMovAlways;

    public async Task RefreshAsync() {
        if (_isRefreshing) return;
        _isRefreshing = true;
        try {
            _locationStatus = _statusReader.ReadLocationStatus();
            _startupStatus = await _statusReader.ReadStartupStatusAsync();
        }
        finally {
            UpdateItems();
            _isRefreshing = false;
        }
    }

    public async Task SaveInputAsync(InputForwardMode mode, bool outsideDesktop) {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        var settings = _settings.Settings;
        var previousMode = settings.InputForward;
        bool previousOutside = settings.MouseInputMovAlways;
        if (previousMode == mode && previousOutside == outsideDesktop) return;
        settings.InputForward = mode;
        settings.MouseInputMovAlways = outsideDesktop;
        try { await _settings.SaveAsync<ISettings>(); }
        catch {
            settings.InputForward = previousMode;
            settings.MouseInputMovAlways = previousOutside;
            throw;
        }
        finally { UpdateItems(); }
    }

    // 重新创建少量状态卡片，让语言切换重新本地化；不采样位置、输入或前台窗口
    public void UpdateItems() {
        string inputStatus = InputForward switch {
            InputForwardMode.off => Text_Off,
            InputForwardMode.mouse => Settings_Privacy_Mouse,
            InputForwardMode.mousekeyboard => Settings_Privacy_MouseKeyboard,
            _ => Settings_Privacy_Unknown
        };
        Items = [
            new("Location", "\uE707", Settings_Privacy_Location, Settings_Privacy_LocationDescription,
                _locationStatus, PrivacyAction.Location, Settings_Privacy_WindowsSettings),
            new("Input", "\uE961", Settings_Privacy_Input, Settings_Privacy_InputDescription, inputStatus, PrivacyAction.Input),
            new("Foreground", "\uE7F4", Settings_Privacy_Foreground, Settings_Privacy_ForegroundDescription,
                Settings_Privacy_AppControlled, PrivacyAction.Performance),
            new("Startup", "\uE7E8", Settings_Privacy_Startup, Settings_Privacy_StartupDescription,
                _startupStatus, PrivacyAction.Startup, Settings_Privacy_WindowsSettings),
            new("Ai", "\uE99A", Settings_Privacy_Ai, Settings_Privacy_AiDescription,
                _aiNotice.IsAcknowledged ? Settings_Privacy_Acknowledged : Settings_Privacy_NotAcknowledged,
                PrivacyAction.AiNotice, Settings_Privacy_Review),
            new("Audio", "\uE767", Settings_Privacy_Audio, Settings_Privacy_AudioDescription,
                Settings_Privacy_NotUsed, PrivacyAction.None),
            new("Web", "\uE774", Settings_Privacy_Web, Settings_Privacy_WebDescription,
                Settings_Privacy_BrowserControlled, PrivacyAction.None)
        ];
        OnPropertyChanged(nameof(Items));
    }

    private string _locationStatus = Settings_Privacy_Unknown, _startupStatus = Settings_Privacy_Unknown;
    private bool _isRefreshing;
    private readonly IUserSettingsClient _settings;
    private readonly IPrivacyStatusReader _statusReader;
    private readonly IAiUseNoticeService _aiNotice;
}
