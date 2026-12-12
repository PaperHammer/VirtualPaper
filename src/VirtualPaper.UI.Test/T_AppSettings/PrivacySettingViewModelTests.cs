using Moq;
using VirtualPaper.AppSettingsPanel.Utils;
using VirtualPaper.AppSettingsPanel.ViewModels;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.UIComponent.Utils;
using Windows.ApplicationModel;
using Windows.Security.Authorization.AppCapabilityAccess;
using static VirtualPaper.Common.Constants.I18n;

namespace VirtualPaper.UI.Test.T_AppSettings;

[TestClass]
public class PrivacySettingViewModelTests {
    [TestMethod]
    public async Task Refresh_ReloadsCoreSettingsBeforeBuildingPermissionCards() {
        var fixture = Create();
        var latest = new Settings { InputForward = InputForwardMode.mouse, MouseInputMovAlways = true };
        fixture.Client.Setup(client => client.LoadAsync<ISettings>()).Callback(() =>
            fixture.Client.SetupGet(client => client.Settings).Returns(latest)).Returns(Task.CompletedTask);

        await fixture.ViewModel.RefreshAsync();

        Assert.AreEqual(InputForwardMode.mouse, fixture.ViewModel.InputForward);
        Assert.IsTrue(fixture.ViewModel.ForwardMouseOutsideDesktop);
        Assert.AreEqual(Settings_Privacy_Mouse, Status(fixture.ViewModel, "Input"));
        fixture.Client.Verify(client => client.LoadAsync<ISettings>(), Times.Once);
        fixture.Client.Verify(client => client.SaveAsync<ISettings>(), Times.Never);
    }

    [TestMethod]
    public async Task OpeningAndRefreshing_OnlyReadStatus_NeverRequestConsentOrSave() {
        var fixture = Create();
        Assert.HasCount(7, fixture.ViewModel.Items);
        fixture.Reader.VerifyNoOtherCalls();

        await fixture.ViewModel.RefreshAsync();

        Assert.AreEqual(Settings_Privacy_Allowed, Status(fixture.ViewModel, "Location"));
        Assert.AreEqual(Settings_Privacy_Registered, Status(fixture.ViewModel, "Startup"));
        Assert.AreEqual(Text_Off, Status(fixture.ViewModel, "Audio"));
        Assert.AreEqual(Settings_Privacy_NotAcknowledged, Status(fixture.ViewModel, "Ai"));
        Assert.IsTrue(fixture.ViewModel.Items.Single(item => item.Id == "Audio").CanManage);
        Assert.IsFalse(fixture.ViewModel.Items.Single(item => item.Id == "Web").CanManage);
        fixture.Client.Verify(value => value.SaveAsync<ISettings>(), Times.Never);
        fixture.Notice.Verify(value => value.EnsureAcknowledgedAsync(), Times.Never);
        fixture.Audio.Verify(value => value.SetEnabledAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task OverlappingAutomaticRefreshes_ShareOneQuery_AndReadLatestAppState() {
        var fixture = Create();
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Reader.Setup(value => value.ReadStartupStatusAsync()).Returns(pending.Task);
        Task refresh = fixture.ViewModel.RefreshAsync();
        Assert.IsFalse(refresh.IsCompleted);
        await fixture.ViewModel.RefreshAsync();
        fixture.Reader.Verify(value => value.ReadStartupStatusAsync(), Times.Once);

        fixture.Settings.InputForward = InputForwardMode.mousekeyboard;
        fixture.Notice.SetupGet(value => value.IsAcknowledged).Returns(true);
        pending.SetResult(Settings_Privacy_DeniedByUser);
        await refresh;

        Assert.AreEqual(Settings_Privacy_DeniedByUser, Status(fixture.ViewModel, "Startup"));
        Assert.AreEqual(Settings_Privacy_MouseKeyboard, Status(fixture.ViewModel, "Input"));
        Assert.AreEqual(Settings_Privacy_Acknowledged, Status(fixture.ViewModel, "Ai"));
        await fixture.ViewModel.RefreshAsync();
        fixture.Reader.Verify(value => value.ReadStartupStatusAsync(), Times.Exactly(2));
    }

    [TestMethod]
    public async Task FailedRefresh_ReleasesBusyState_AndAllowsRetry() {
        var fixture = Create();
        fixture.Reader.SetupSequence(value => value.ReadStartupStatusAsync())
            .ThrowsAsync(new IOException("Unavailable"))
            .ReturnsAsync(Text_Off);
        await Assert.ThrowsExactlyAsync<IOException>(() => fixture.ViewModel.RefreshAsync());
        await fixture.ViewModel.RefreshAsync();
        Assert.AreEqual(Text_Off, Status(fixture.ViewModel, "Startup"));
    }

    [TestMethod]
    public async Task LanguageRefresh_RecreatesPresentation_WithoutSystemReadsOrSavedChanges() {
        var fixture = Create();
        await fixture.ViewModel.RefreshAsync();
        var previous = fixture.ViewModel.Items;
        fixture.Reader.Invocations.Clear();
        fixture.ViewModel.UpdateItems(relocalize: true);
        Assert.AreNotSame(previous, fixture.ViewModel.Items);
        Assert.AreEqual(Settings_Privacy_Allowed, Status(fixture.ViewModel, "Location"));
        fixture.Reader.VerifyNoOtherCalls();
        fixture.Client.Verify(value => value.SaveAsync<ISettings>(), Times.Never);
    }

    [TestMethod]
    public async Task AutomaticRefreshAndInputSave_PreservePermissionCardInstances() {
        var fixture = Create();
        var items = fixture.ViewModel.Items;
        var cards = items.ToArray();
        int replacements = 0;
        fixture.ViewModel.PropertyChanged += (_, args) => {
            if (args.PropertyName == nameof(PrivacySettingViewModel.Items)) replacements++;
        };
        await fixture.ViewModel.RefreshAsync();
        fixture.Reader.Setup(value => value.ReadLocationStatus()).Returns(Settings_Privacy_DeniedBySystem);
        await fixture.ViewModel.RefreshAsync();
        await fixture.ViewModel.SaveInputAsync(InputForwardMode.mousekeyboard, true);

        Assert.AreSame(items, fixture.ViewModel.Items);
        for (int index = 0; index < cards.Length; index++) Assert.AreSame(cards[index], fixture.ViewModel.Items[index]);
        Assert.AreEqual(0, replacements, "A late status refresh must not detach a focused or clicked button.");
        Assert.AreEqual(Settings_Privacy_DeniedBySystem, Status(fixture.ViewModel, "Location"));
        Assert.AreEqual(Settings_Privacy_MouseKeyboard, Status(fixture.ViewModel, "Input"));
    }

    [TestMethod]
    [DataRow(InputForwardMode.off, Text_Off)]
    [DataRow(InputForwardMode.mouse, Settings_Privacy_Mouse)]
    [DataRow(InputForwardMode.mousekeyboard, Settings_Privacy_MouseKeyboard)]
    public async Task ExplicitInputChoice_PersistsOnlyExistingInputSettings(InputForwardMode mode, string expected) {
        var fixture = Create();
        fixture.Settings.InputForward = InputForwardMode.off;
        fixture.Settings.MouseInputMovAlways = false;
        fixture.Settings.IsAutoStart = true;
        fixture.Settings.AiUseNoticeVersion = 2;
        await fixture.ViewModel.SaveInputAsync(mode, true);
        Assert.AreEqual(mode, fixture.Settings.InputForward);
        Assert.IsTrue(fixture.Settings.MouseInputMovAlways);
        Assert.IsTrue(fixture.Settings.IsAutoStart);
        Assert.AreEqual(2, fixture.Settings.AiUseNoticeVersion);
        Assert.AreEqual(expected, Status(fixture.ViewModel, "Input"));
        fixture.Client.Verify(value => value.SaveAsync<ISettings>(), Times.Once);
    }

    [TestMethod]
    public async Task UnchangedOrInvalidInput_DoesNotSave() {
        var fixture = Create();
        await fixture.ViewModel.SaveInputAsync(fixture.Settings.InputForward, fixture.Settings.MouseInputMovAlways);
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => fixture.ViewModel.SaveInputAsync((InputForwardMode)99, true));
        fixture.Client.Verify(value => value.SaveAsync<ISettings>(), Times.Never);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(99)]
    public async Task UnknownSavedInput_RemainsUnchangedUntilAnExplicitValidChoice(int savedMode) {
        var fixture = Create();
        fixture.Settings.InputForward = (InputForwardMode)savedMode;
        await fixture.ViewModel.RefreshAsync();
        Assert.AreEqual(Settings_Privacy_Unknown, Status(fixture.ViewModel, "Input"));
        Assert.AreEqual(savedMode, (int)fixture.Settings.InputForward);
        fixture.Client.Verify(value => value.SaveAsync<ISettings>(), Times.Never);

        await fixture.ViewModel.SaveInputAsync(InputForwardMode.off, false);
        Assert.AreEqual(InputForwardMode.off, fixture.Settings.InputForward);
        Assert.AreEqual(Text_Off, Status(fixture.ViewModel, "Input"));
        fixture.Client.Verify(value => value.SaveAsync<ISettings>(), Times.Once);
    }

    [TestMethod]
    public async Task FailedInputSave_RestoresBothFieldsAndDisplayedStatus() {
        var fixture = Create();
        fixture.Settings.InputForward = InputForwardMode.mouse;
        fixture.Settings.MouseInputMovAlways = false;
        fixture.Client.SetupSequence(value => value.SaveAsync<ISettings>())
            .ThrowsAsync(new IOException("Read only")).Returns(Task.CompletedTask);
        await Assert.ThrowsExactlyAsync<IOException>(() => fixture.ViewModel.SaveInputAsync(InputForwardMode.off, true));
        Assert.AreEqual(InputForwardMode.mouse, fixture.ViewModel.InputForward);
        Assert.IsFalse(fixture.ViewModel.ForwardMouseOutsideDesktop);
        Assert.AreEqual(Settings_Privacy_Mouse, Status(fixture.ViewModel, "Input"));
        await fixture.ViewModel.SaveInputAsync(InputForwardMode.off, true);
        Assert.AreEqual(InputForwardMode.off, fixture.ViewModel.InputForward);
        Assert.IsTrue(fixture.ViewModel.ForwardMouseOutsideDesktop);
        Assert.AreEqual(Text_Off, Status(fixture.ViewModel, "Input"));
        fixture.Client.Verify(value => value.SaveAsync<ISettings>(), Times.Exactly(2));
    }

    [TestMethod]
    [DataRow(AppCapabilityAccessStatus.Allowed, Settings_Privacy_Allowed)]
    [DataRow(AppCapabilityAccessStatus.DeniedByUser, Settings_Privacy_DeniedByUser)]
    [DataRow(AppCapabilityAccessStatus.DeniedBySystem, Settings_Privacy_DeniedBySystem)]
    [DataRow(AppCapabilityAccessStatus.UserPromptRequired, Settings_Privacy_NotRequested)]
    [DataRow(AppCapabilityAccessStatus.NotDeclaredByApp, Settings_Privacy_NotDeclared)]
    [DataRow((AppCapabilityAccessStatus)99, Settings_Privacy_Unknown)]
    public void LocationPermission_PreservesWindowsStatus(AppCapabilityAccessStatus status, string expected) =>
        Assert.AreEqual(expected, PrivacyStatusReader.GetLocationStatusKey(status));

    [TestMethod]
    [DataRow(StartupTaskState.Enabled, Text_On)]
    [DataRow(StartupTaskState.Disabled, Text_Off)]
    [DataRow(StartupTaskState.DisabledByUser, Settings_Privacy_DeniedByUser)]
    [DataRow(StartupTaskState.DisabledByPolicy, Settings_Privacy_DeniedBySystem)]
    [DataRow(StartupTaskState.EnabledByPolicy, Settings_Privacy_EnabledByPolicy)]
    [DataRow((StartupTaskState)99, Settings_Privacy_Unknown)]
    public void StartupPermission_DoesNotTreatUserOrPolicyBlocksAsEnabled(StartupTaskState status, string expected) =>
        Assert.AreEqual(expected, PrivacyStatusReader.GetStartupStatusKey(status));

    private static string Status(PrivacySettingViewModel model, string id) => model.Items.Single(item => item.Id == id).StatusKey;

    [TestMethod]
    [DataRow(SystemAudioCaptureStatus.Disabled, Text_Off)]
    [DataRow(SystemAudioCaptureStatus.Starting, SystemAudio_Starting)]
    [DataRow(SystemAudioCaptureStatus.Capturing, SystemAudio_Capturing)]
    [DataRow(SystemAudioCaptureStatus.Silent, SystemAudio_Silent)]
    [DataRow(SystemAudioCaptureStatus.NoDevice, SystemAudio_NoDevice)]
    [DataRow(SystemAudioCaptureStatus.Blocked, Settings_Privacy_DeniedBySystem)]
    [DataRow(SystemAudioCaptureStatus.Unavailable, Settings_Privacy_Unknown)]
    public void AudioPermissionAndActualAvailability_AreShownSeparately(SystemAudioCaptureStatus status, string expectedKey) {
        var fixture = Create();
        bool enabled = status != SystemAudioCaptureStatus.Disabled;
        fixture.Audio.SetupGet(value => value.Current).Returns(new SystemAudioSnapshot(enabled, status, "Speakers"));
        fixture.ViewModel.UpdateAudioState();
        var item = fixture.ViewModel.Items.Single(value => value.Id == "Audio");
        Assert.AreEqual(expectedKey, item.StatusKey);
        Assert.AreEqual(enabled ? SystemAudio_Stop : SystemAudio_Allow, item.ActionKey);
        Assert.AreEqual("Speakers", item.Detail);
        Assert.AreEqual(enabled, fixture.Client.Object.Settings.SystemAudioCaptureEnabled);
    }

    [TestMethod]
    public void RepeatedAudioLevels_DoNotReplaceCardsOrInvalidateTheirBindings() {
        var fixture = Create();
        var state = new SystemAudioSnapshot(true, SystemAudioCaptureStatus.Capturing, "Speakers", .2f, .1f);
        fixture.Audio.SetupGet(value => value.Current).Returns(() => state);
        fixture.ViewModel.UpdateAudioState();
        var items = fixture.ViewModel.Items;
        var audio = items.Single(item => item.Id == "Audio");
        int notifications = 0;
        audio.PropertyChanged += (_, _) => notifications++;
        fixture.ViewModel.PropertyChanged += (_, _) => notifications++;
        for (int i = 0; i < 1000; i++) {
            state = state with { Peak = i / 1000f, Revision = (ulong)i };
            fixture.ViewModel.UpdateAudioState();
        }
        Assert.AreSame(items, fixture.ViewModel.Items);
        Assert.AreSame(audio, fixture.ViewModel.Items.Single(item => item.Id == "Audio"));
        Assert.AreEqual(0, notifications);
    }

    [TestMethod]
    public async Task AudioDisable_UsesDedicatedConsentEndpoint_NotGeneralSettingsWriteback() {
        var fixture = Create();
        var state = new SystemAudioSnapshot(true, SystemAudioCaptureStatus.Capturing, "Speakers", .5f, .25f);
        fixture.Audio.SetupGet(value => value.Current).Returns(() => state);
        fixture.Audio.Setup(value => value.SetEnabledAsync(false, It.IsAny<CancellationToken>())).ReturnsAsync(() => {
            state = new(false, SystemAudioCaptureStatus.Disabled);
            return state;
        });
        await fixture.ViewModel.SetAudioEnabledAsync(false);
        Assert.IsFalse(fixture.ViewModel.AudioEnabled);
        Assert.AreEqual(Text_Off, Status(fixture.ViewModel, "Audio"));
        fixture.Audio.Verify(value => value.SetEnabledAsync(false, It.IsAny<CancellationToken>()), Times.Once);
        fixture.Client.Verify(value => value.SaveAsync<ISettings>(), Times.Never);
    }

    private static Fixture Create() {
        var settings = new Settings();
        var client = new Mock<IUserSettingsClient>();
        client.SetupGet(value => value.Settings).Returns(settings);
        client.Setup(value => value.SaveAsync<ISettings>()).Returns(Task.CompletedTask);
        var reader = new Mock<IPrivacyStatusReader>();
        reader.Setup(value => value.ReadLocationStatus()).Returns(Settings_Privacy_Allowed);
        reader.Setup(value => value.ReadStartupStatusAsync()).ReturnsAsync(Settings_Privacy_Registered);
        var notice = new Mock<IAiUseNoticeService>();
        var audio = new Mock<ISystemAudioClient>();
        var audioState = new SystemAudioSnapshot(false, SystemAudioCaptureStatus.Disabled);
        audio.SetupGet(value => value.Current).Returns(audioState);
        audio.Setup(value => value.GetStateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(audioState);
        return new(settings, client, reader, notice, new(client.Object, reader.Object, notice.Object, audio.Object), audio);
    }

    private sealed record Fixture(Settings Settings, Mock<IUserSettingsClient> Client, Mock<IPrivacyStatusReader> Reader,
        Mock<IAiUseNoticeService> Notice, PrivacySettingViewModel ViewModel, Mock<ISystemAudioClient> Audio);
}
