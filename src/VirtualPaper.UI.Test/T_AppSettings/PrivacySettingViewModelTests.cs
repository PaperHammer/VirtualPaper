using Moq;
using VirtualPaper.AppSettingsPanel.Utils;
using VirtualPaper.AppSettingsPanel.ViewModels;
using VirtualPaper.Common;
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
    public async Task OpeningAndRefreshing_OnlyReadStatus_NeverRequestConsentOrSave() {
        var fixture = Create();
        Assert.HasCount(7, fixture.ViewModel.Items);
        fixture.Reader.VerifyNoOtherCalls();

        await fixture.ViewModel.RefreshAsync();

        Assert.AreEqual(Settings_Privacy_Allowed, Status(fixture.ViewModel, "Location"));
        Assert.AreEqual(Settings_Privacy_Registered, Status(fixture.ViewModel, "Startup"));
        Assert.AreEqual(Settings_Privacy_NotUsed, Status(fixture.ViewModel, "Audio"));
        Assert.AreEqual(Settings_Privacy_NotAcknowledged, Status(fixture.ViewModel, "Ai"));
        Assert.IsFalse(fixture.ViewModel.Items.Single(item => item.Id == "Audio").CanManage);
        Assert.IsFalse(fixture.ViewModel.Items.Single(item => item.Id == "Web").CanManage);
        fixture.Client.Verify(value => value.SaveAsync<ISettings>(), Times.Never);
        fixture.Notice.Verify(value => value.EnsureAcknowledgedAsync(), Times.Never);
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
        fixture.ViewModel.UpdateItems();
        Assert.AreNotSame(previous, fixture.ViewModel.Items);
        Assert.AreEqual(Settings_Privacy_Allowed, Status(fixture.ViewModel, "Location"));
        fixture.Reader.VerifyNoOtherCalls();
        fixture.Client.Verify(value => value.SaveAsync<ISettings>(), Times.Never);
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

    private static Fixture Create() {
        var settings = new Settings();
        var client = new Mock<IUserSettingsClient>();
        client.SetupGet(value => value.Settings).Returns(settings);
        client.Setup(value => value.SaveAsync<ISettings>()).Returns(Task.CompletedTask);
        var reader = new Mock<IPrivacyStatusReader>();
        reader.Setup(value => value.ReadLocationStatus()).Returns(Settings_Privacy_Allowed);
        reader.Setup(value => value.ReadStartupStatusAsync()).ReturnsAsync(Settings_Privacy_Registered);
        var notice = new Mock<IAiUseNoticeService>();
        return new(settings, client, reader, notice, new(client.Object, reader.Object, notice.Object));
    }

    private sealed record Fixture(Settings Settings, Mock<IUserSettingsClient> Client, Mock<IPrivacyStatusReader> Reader,
        Mock<IAiUseNoticeService> Notice, PrivacySettingViewModel ViewModel);
}
