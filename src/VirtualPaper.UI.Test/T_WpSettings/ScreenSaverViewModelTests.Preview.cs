using Moq;
using VirtualPaper.Models.Cores.Interfaces;

namespace VirtualPaper.UI.Test.T_WpSettings;

public partial class ScreenSaverViewModelTests {
    [TestMethod]
    public async Task Preview_WaitsForCurrentSettings_WithoutChangingAutomaticOrLockOptions() {
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _userSettingsClient.Setup(item => item.SaveAsync<ISettings>()).Returns(saved.Task);
        _scrCommandsClient.Setup(item => item.PreviewAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _settings.Object.IsRunningLock = true;
        _settings.Object.WaitingTime = 8;
        var preview = _vm.PreviewAsync();
        Assert.IsFalse(_vm.CanPreview);
        _scrCommandsClient.Verify(item => item.PreviewAsync(It.IsAny<CancellationToken>()), Times.Never);
        saved.SetResult();
        Assert.IsTrue(await preview);
        Assert.IsTrue(_vm.CanPreview);
        Assert.IsFalse(_settings.Object.IsScreenSaverOn);
        Assert.IsTrue(_settings.Object.IsRunningLock);
        Assert.AreEqual(8, _settings.Object.WaitingTime);
        _scrCommandsClient.Verify(item => item.Start(), Times.Never);
        _scrCommandsClient.Verify(item => item.Stop(), Times.Never);
        _scrCommandsClient.Verify(item => item.PreviewAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task Preview_RepeatedClicks_SendOnlyOneRequest_AndRestoreButtonAfterCompletion() {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _scrCommandsClient.Setup(item => item.PreviewAsync(It.IsAny<CancellationToken>())).Returns(started.Task);
        var preview = _vm.PreviewAsync();
        Assert.IsFalse(await _vm.PreviewAsync());
        Assert.IsFalse(_vm.CanPreview);
        started.SetResult(true);
        Assert.IsTrue(await preview);
        Assert.IsTrue(_vm.CanPreview);
        _userSettingsClient.Verify(item => item.SaveAsync<ISettings>(), Times.Once);
        _scrCommandsClient.Verify(item => item.PreviewAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Preview_SaveOrRpcFailure_PropagatesAndAllowsRetry(bool saveFails) {
        var failure = new InvalidOperationException("Unavailable");
        if (saveFails) _userSettingsClient.Setup(item => item.SaveAsync<ISettings>()).ThrowsAsync(failure);
        else _scrCommandsClient.Setup(item => item.PreviewAsync(It.IsAny<CancellationToken>())).ThrowsAsync(failure);
        Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _vm.PreviewAsync()));
        Assert.IsTrue(_vm.CanPreview);
        if (saveFails) _scrCommandsClient.Verify(item => item.PreviewAsync(It.IsAny<CancellationToken>()), Times.Never);
        _scrCommandsClient.Verify(item => item.Start(), Times.Never);
        _scrCommandsClient.Verify(item => item.Stop(), Times.Never);
    }

    [TestMethod]
    public async Task Preview_RejectedByCore_RestoresButtonWithoutEnablingAutomation() {
        _scrCommandsClient.Setup(item => item.PreviewAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
        Assert.IsFalse(await _vm.PreviewAsync());
        Assert.IsTrue(_vm.CanPreview);
        Assert.IsFalse(_settings.Object.IsScreenSaverOn);
    }

    [TestMethod]
    public async Task Preview_DisposeWhileSaving_DoesNotStartPreview() {
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _userSettingsClient.Setup(item => item.SaveAsync<ISettings>()).Returns(saved.Task);
        var preview = _vm.PreviewAsync();
        _vm.Dispose();
        saved.SetResult();
        Assert.IsFalse(await preview);
        Assert.IsFalse(_vm.CanPreview);
        Assert.IsFalse(await _vm.PreviewAsync());
        _userSettingsClient.Verify(item => item.SaveAsync<ISettings>(), Times.Once);
        _scrCommandsClient.Verify(item => item.PreviewAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
