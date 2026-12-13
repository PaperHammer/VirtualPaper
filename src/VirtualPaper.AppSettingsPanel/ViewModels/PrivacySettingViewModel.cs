using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using VirtualPaper.AppSettingsPanel.Utils;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Models.Mvvm;
using VirtualPaper.UIComponent.Utils;
using static VirtualPaper.Common.Constants.I18n;

namespace VirtualPaper.AppSettingsPanel.ViewModels;

public enum PrivacyAction { None, Location, Startup, Input, Performance, AiNotice, SystemAudio }

public sealed partial class PrivacyPermissionItem(string id, string glyph, string titleKey, string descriptionKey,
    string statusKey, PrivacyAction action, string actionKey = Settings_Privacy_Manage, string detail = "") : ObservableObject {
    public string Id { get; } = id;
    public string Glyph { get; } = glyph;
    public string TitleKey { get; } = titleKey;
    public string DescriptionKey { get; } = descriptionKey;
    public PrivacyAction Action { get; } = action;
    public string StatusKey { get; private set; } = statusKey;
    public string ActionKey { get; private set; } = actionKey;
    public string Detail { get; private set; } = detail;
    public bool CanManage => Action != PrivacyAction.None;
    public string StatusAutomationId => $"Settings.Privacy.{Id}.Status";
    public string ManageAutomationId => $"Settings.Privacy.{Id}.Manage";

    public void UpdateState(string status, string actionText, string description) {
        if (StatusKey != status) { StatusKey = status; OnPropertyChanged(nameof(StatusKey)); }
        if (ActionKey != actionText) { ActionKey = actionText; OnPropertyChanged(nameof(ActionKey)); }
        if (Detail != description) { Detail = description; OnPropertyChanged(nameof(Detail)); }
    }
}

public sealed partial class PrivacySettingViewModel : ObservableObject {
    public PrivacySettingViewModel(IUserSettingsClient settings, IPrivacyStatusReader statusReader, IAiUseNoticeService aiNotice,
        ISystemAudioClient audio) {
        _settings = settings;
        _statusReader = statusReader;
        _aiNotice = aiNotice;
        _audio = audio;
        UpdateItems();
    }

    public IReadOnlyList<PrivacyPermissionItem> Items { get; private set; } = [];
    public InputForwardMode InputForward => _settings.Settings.InputForward;
    public bool ForwardMouseOutsideDesktop => _settings.Settings.MouseInputMovAlways;
    public bool AudioEnabled => _audio.Current.Enabled;

    public async Task RefreshAsync() {
        if (_isRefreshing) return;
        _isRefreshing = true;
        try {
            // 切回窗口时先读取 Core 的最新设置，再更新隐私状态
            await _settings.LoadAsync<ISettings>();
            _locationStatus = _statusReader.ReadLocationStatus();
            _startupStatus = await _statusReader.ReadStartupStatusAsync();
            await _audio.GetStateAsync();
        }
        finally {
            UpdateItems();
            _isRefreshing = false;
        }
    }

    public async Task SetAudioEnabledAsync(bool enabled) {
        try { await _audio.SetEnabledAsync(enabled); }
        finally { UpdateAudioState(); }
    }

    public void UpdateAudioState() {
        var state = _audio.Current;
        _settings.Settings.SystemAudioCaptureEnabled = state.Enabled;
        // 高频音量更新不替换卡片，也不重建按钮；只有可见状态变化才通知绑定
        foreach (var item in Items) {
            if (item.Id == "Audio") item.UpdateState(GetAudioStatusKey(state.Status),
                state.Enabled ? SystemAudio_Stop : SystemAudio_Allow, state.DeviceName);
        }
    }

    private static string GetAudioStatusKey(SystemAudioCaptureStatus status) => status switch {
        SystemAudioCaptureStatus.Disabled => Text_Off,
        SystemAudioCaptureStatus.Starting => SystemAudio_Starting,
        SystemAudioCaptureStatus.Capturing => SystemAudio_Capturing,
        SystemAudioCaptureStatus.Silent => SystemAudio_Silent,
        SystemAudioCaptureStatus.NoDevice => SystemAudio_NoDevice,
        SystemAudioCaptureStatus.Blocked => Settings_Privacy_DeniedBySystem,
        _ => Settings_Privacy_Unknown
    };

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

    // 普通刷新保留卡片和按钮实例；语言切换才重建，以重新执行本地化绑定
    public void UpdateItems(bool relocalize = false) {
        string inputStatus = InputForward switch {
            InputForwardMode.off => Text_Off,
            InputForwardMode.mouse => Settings_Privacy_Mouse,
            InputForwardMode.mousekeyboard => Settings_Privacy_MouseKeyboard,
            _ => Settings_Privacy_Unknown
        };
        IReadOnlyList<PrivacyPermissionItem> items = [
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
                GetAudioStatusKey(_audio.Current.Status), PrivacyAction.SystemAudio,
                AudioEnabled ? SystemAudio_Stop : SystemAudio_Allow, _audio.Current.DeviceName),
            new("Web", "\uE774", Settings_Privacy_Web, Settings_Privacy_WebDescription,
                Settings_Privacy_BrowserControlled, PrivacyAction.None)
        ];
        if (!relocalize && Items.Count == items.Count) {
            for (int index = 0; index < Items.Count; index++) {
                var state = items[index];
                Items[index].UpdateState(state.StatusKey, state.ActionKey, state.Detail);
            }
        }
        else {
            Items = items;
            OnPropertyChanged(nameof(Items));
        }
    }

    private string _locationStatus = Settings_Privacy_Unknown, _startupStatus = Settings_Privacy_Unknown;
    private bool _isRefreshing;
    private readonly IUserSettingsClient _settings;
    private readonly IPrivacyStatusReader _statusReader;
    private readonly IAiUseNoticeService _aiNotice;
    private readonly ISystemAudioClient _audio;
}
