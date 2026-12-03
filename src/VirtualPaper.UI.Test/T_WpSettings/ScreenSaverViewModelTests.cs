using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils.Pipe.Interfaces;
using VirtualPaper.Common.Utils.Storage.Adapter;
using VirtualPaper.Common.Utils.ThreadContext;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Models;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.UI.Test.Utils;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.WpSettingsPanel.ViewModels;

namespace VirtualPaper.UI.Test.T_WpSettings {
    [TestClass]
    public partial class ScreenSaverViewModelTests {
        private Mock<IUserSettingsClient> _userSettingsClient = null!;
        private Mock<IScrCommandsClient> _scrCommandsClient = null!;
        private Mock<ISettings> _settings = null!;
        private ScreenSaverViewModel _vm = null!;
        private Mock<IPipeServerFactory> _pipeServerFactory = null!;
        private Mock<IStoragePicker> _storagePicker = null!;

        [TestInitialize]
        public void Setup() {
            CrossThreadInvoker.Initialize(new TUiSynchronizationContext());
            _userSettingsClient = new Mock<IUserSettingsClient>();
            _scrCommandsClient = new Mock<IScrCommandsClient>();
            _settings = new Mock<ISettings>();
            _pipeServerFactory = new Mock<IPipeServerFactory>();
            _storagePicker = new Mock<IStoragePicker>();

            _settings.SetupProperty(s => s.IsScreenSaverOn, false);
            _settings.SetupProperty(s => s.IsRunningLock, false);
            _settings.SetupProperty(s => s.WaitingTime, 1);
            _settings.SetupProperty(s => s.ScreenSaverEffect, ScrEffect.None);
            _settings.Setup(s => s.WhiteListScr).Returns(new List<ProcInfo>());

            _userSettingsClient.Setup(u => u.Settings).Returns(_settings.Object);

            _vm = new ScreenSaverViewModel(
                _userSettingsClient.Object,
                _scrCommandsClient.Object,
                _pipeServerFactory.Object,
                _storagePicker.Object);
        }

        [TestCleanup]
        public void Cleanup() {
            _vm.Dispose();
        }

        // ── IsScreenSaverOn setter ────────────────────────────────────

        [TestMethod]
        public void IsScreenSaverOn_WhenSetTrue_CallsScrCommandsStart() {
            _vm.IsScreenSaverOn = true;

            _scrCommandsClient.Verify(s => s.Start(), Times.Once);
        }

        [TestMethod]
        public async Task IsScreenSaverOn_WaitsForPersistedSettingsBeforeStartingCoreTimer() {
            var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _userSettingsClient.Setup(client => client.SaveAsync<ISettings>()).Returns(saved.Task);
            _scrCommandsClient.Setup(client => client.Start()).Callback(() => started.TrySetResult());

            _vm.IsScreenSaverOn = true;

            _scrCommandsClient.Verify(client => client.Start(), Times.Never);
            saved.SetResult();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            _scrCommandsClient.Verify(client => client.Start(), Times.Once);
        }

        [TestMethod]
        public void IsScreenSaverOn_WhenSetFalse_CallsScrCommandsStop() {
            // 先设为 true 再设为 false，确保触发 Stop
            _settings.Object.IsScreenSaverOn = true;
            _vm.IsScreenSaverOn = true; // 先同步内部状态
            _scrCommandsClient.Invocations.Clear();

            _vm.IsScreenSaverOn = false;

            _scrCommandsClient.Verify(s => s.Stop(), Times.Once);
        }

        [TestMethod]
        public void IsScreenSaverOn_WhenValueUnchanged_DoesNotCallSave() {
            _settings.Object.IsScreenSaverOn = false;
            _vm.IsScreenSaverOn = false; // 与 Settings 相同

            _userSettingsClient.Verify(u => u.SaveAsync<ISettings>(), Times.Never);
            _scrCommandsClient.Verify(client => client.Start(), Times.Never);
            _scrCommandsClient.Verify(client => client.Stop(), Times.Never);
        }

        [TestMethod]
        public void IsScreenSaverOn_WhenValueChanged_CallsSave() {
            _settings.Object.IsScreenSaverOn = false;

            _vm.IsScreenSaverOn = true;

            _userSettingsClient.Verify(u => u.SaveAsync<ISettings>(), Times.Once);
        }

        [TestMethod]
        public void IsScreenSaverOn_WhenSetTrue_ScreenSaverStatuShowsOn() {
            _vm.IsScreenSaverOn = true;

            Assert.AreEqual(
                LanguageUtil.GetI18n(Constants.I18n.Text_On),
                _vm.ScreenSaverStatu);
        }

        [TestMethod]
        public void IsScreenSaverOn_WhenSetFalse_ScreenSaverStatuShowsOff() {
            _vm.IsScreenSaverOn = false;

            Assert.AreEqual(
                LanguageUtil.GetI18n(Constants.I18n.Text_Off),
                _vm.ScreenSaverStatu);
        }

        // ── IsRunningLock setter ──────────────────────────────────────

        [TestMethod]
        public void IsRunningLock_WhenValueChanged_CallsChangeLockStatu() {
            _settings.Object.IsRunningLock = false;

            _vm.IsRunningLock = true;

            _scrCommandsClient.Verify(s => s.ChangeLockStatu(true), Times.Once);
        }

        [TestMethod]
        public void IsRunningLock_WhenValueUnchanged_DoesNotCallSave() {
            _settings.Object.IsRunningLock = false;
            _vm.IsRunningLock = false;

            _userSettingsClient.Verify(u => u.SaveAsync<ISettings>(), Times.Never);
        }

        [TestMethod]
        public void IsRunningLock_WhenValueChanged_CallsSave() {
            _settings.Object.IsRunningLock = false;

            _vm.IsRunningLock = true;

            _userSettingsClient.Verify(u => u.SaveAsync<ISettings>(), Times.Once);
        }

        // ── WaitingTime setter ────────────────────────────────────────

        [TestMethod]
        public void WaitingTime_WhenValueUnchanged_DoesNotCallSave() {
            _settings.Object.WaitingTime = 5;
            _vm.WaitingTime = 5;

            _userSettingsClient.Verify(u => u.SaveAsync<ISettings>(), Times.Never);
        }

        [TestMethod]
        public void WaitingTime_WhenValueChanged_CallsSave() {
            _settings.Object.WaitingTime = 1;

            _vm.WaitingTime = 10;

            _userSettingsClient.Verify(u => u.SaveAsync<ISettings>(), Times.Once);
        }

        [TestMethod]
        public void WaitingTime_WhenValueChanged_UpdatesSettings() {
            _settings.Object.WaitingTime = 1;

            _vm.WaitingTime = 15;

            Assert.AreEqual(15, _settings.Object.WaitingTime);
        }

        // ── SeletedEffectIndx setter ──────────────────────────────────

        [TestMethod]
        public void SeletedEffectIndx_WhenValueUnchanged_DoesNotCallSave() {
            _settings.Object.ScreenSaverEffect = ScrEffect.None; // index = 0
            _vm.SeletedEffectIndx = 0;

            _userSettingsClient.Verify(u => u.SaveAsync<ISettings>(), Times.Never);
        }

        [TestMethod]
        public void SeletedEffectIndx_WhenValueChanged_CallsSave() {
            _settings.Object.ScreenSaverEffect = ScrEffect.None; // index = 0

            _vm.SeletedEffectIndx = 1;

            _userSettingsClient.Verify(u => u.SaveAsync<ISettings>(), Times.Once);
        }

        [TestMethod]
        public void SeletedEffectIndx_WhenValueChanged_UpdatesSettings() {
            _settings.Object.ScreenSaverEffect = ScrEffect.None;

            _vm.SeletedEffectIndx = (int)ScrEffect.Bubble;

            Assert.AreEqual(ScrEffect.Bubble, _settings.Object.ScreenSaverEffect);
        }

        // ── AddToWhiteListScr ─────────────────────────────────────────

        [TestMethod]
        public void AddToWhiteListCommand_CancelledPickerDoesNotSaveOrAddAnApp() {
            _storagePicker.Setup(picker => picker.PickFilesAsync(It.IsAny<nint>(), It.IsAny<string[]>(), false))
                .ReturnsAsync(Array.Empty<Windows.Storage.IStorageItem>());

            _vm.AddToWhiteListCommand!.Execute(null);

            Assert.IsEmpty(_vm.ProcsFiltered);
            Assert.IsEmpty(_settings.Object.WhiteListScr);
            _scrCommandsClient.Verify(client => client.AddToWhiteList(It.IsAny<string>()), Times.Never);
            _userSettingsClient.Verify(client => client.Save<ISettings>(), Times.Never);
        }

        [TestMethod]
        public void AddToWhiteListScr_AddsToProcsFiltered() {
            var proc = new ProcInfo("notepad", @"C:\Windows\notepad.exe", "icon.png");

            _vm.AddToWhiteListScr(proc);

            Assert.HasCount(1, _vm.ProcsFiltered);
            Assert.AreSame(proc, _vm.ProcsFiltered[0]);
        }

        [TestMethod]
        public void AddToWhiteListScr_AddsToInternalWhiteList() {
            var proc = new ProcInfo("notepad", @"C:\Windows\notepad.exe", "icon.png");

            _vm.AddToWhiteListScr(proc);

            Assert.Contains(proc, _vm._whiteListScr);
        }

        [TestMethod]
        public void AddToWhiteListScr_CallsScrCommandsAddToWhiteList() {
            var proc = new ProcInfo("notepad", @"C:\Windows\notepad.exe", "icon.png");

            _vm.AddToWhiteListScr(proc);

            _scrCommandsClient.Verify(s => s.AddToWhiteList("notepad"), Times.Once);
        }

        [TestMethod]
        public void AddToWhiteListScr_CallsUserSettingsSave() {
            var proc = new ProcInfo("notepad", @"C:\Windows\notepad.exe", "icon.png");

            _vm.AddToWhiteListScr(proc);

            _userSettingsClient.Verify(u => u.Save<ISettings>(), Times.Once);
        }

        // ── RemoveFromWhiteScr ────────────────────────────────────────

        [TestMethod]
        public void RemoveFromWhiteScr_RemovesFromProcsFiltered() {
            var proc = new ProcInfo("notepad", @"C:\Windows\notepad.exe", "icon.png");
            _vm.AddToWhiteListScr(proc);

            _vm.RemoveFromWhiteScr(proc);

            Assert.HasCount(0, _vm.ProcsFiltered);
        }

        [TestMethod]
        public void RemoveFromWhiteScr_RemovesFromInternalWhiteList() {
            var proc = new ProcInfo("notepad", @"C:\Windows\notepad.exe", "icon.png");
            _vm.AddToWhiteListScr(proc);

            _vm.RemoveFromWhiteScr(proc);

            Assert.DoesNotContain(proc, _vm._whiteListScr);
        }

        [TestMethod]
        public void RemoveFromWhiteScr_CallsScrCommandsRemoveFromWhiteList() {
            var proc = new ProcInfo("notepad", @"C:\Windows\notepad.exe", "icon.png");
            _vm.AddToWhiteListScr(proc);
            _scrCommandsClient.Invocations.Clear();

            _vm.RemoveFromWhiteScr(proc);

            _scrCommandsClient.Verify(s => s.RemoveFromWhiteList("notepad"), Times.Once);
        }

        [TestMethod]
        public void RemoveFromWhiteScr_CallsUserSettingsSave() {
            var proc = new ProcInfo("notepad", @"C:\Windows\notepad.exe", "icon.png");
            _vm.AddToWhiteListScr(proc);
            _userSettingsClient.Invocations.Clear();

            _vm.RemoveFromWhiteScr(proc);

            _userSettingsClient.Verify(u => u.Save<ISettings>(), Times.Once);
        }

        // ── UpdateScrSettginsAsync ────────────────────────────────────

        [TestMethod]
        public async Task UpdateScrSettginsAsync_LoadsSettingsFromClient() {
            await _vm.UpdateScrSettginsAsync();

            _userSettingsClient.Verify(u => u.LoadAsync<ISettings>(), Times.Once);
        }

        [TestMethod]
        public async Task UpdateScrSettginsAsync_SyncsIsScreenSaverOnFromSettings() {
            _settings.Object.IsScreenSaverOn = true;

            await _vm.UpdateScrSettginsAsync();

            Assert.IsTrue(_vm.IsScreenSaverOn);
        }

        [TestMethod]
        public async Task UpdateScrSettginsAsync_SyncsIsRunningLockFromSettings() {
            _settings.Object.IsRunningLock = true;

            await _vm.UpdateScrSettginsAsync();

            Assert.IsTrue(_vm.IsRunningLock);
        }

        [TestMethod]
        public async Task UpdateScrSettginsAsync_SyncsSeletedEffectIndxFromSettings() {
            _settings.Object.ScreenSaverEffect = ScrEffect.Bubble;

            await _vm.UpdateScrSettginsAsync();

            Assert.AreEqual((int)ScrEffect.Bubble, _vm.SeletedEffectIndx);
        }

        // ── StopListenForClients ──────────────────────────────────────

        [TestMethod]
        public async Task ListenForClients_AfterStop_RecreatesPipeWithoutOverlappingPreviousServer() {
            int active = 0, maximum = 0, created = 0;
            var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _pipeServerFactory.Setup(factory => factory.Create(It.IsAny<string>(), null)).Returns(() => {
                var server = new Mock<IPipeServer>();
                server.Setup(pipe => pipe.WaitForConnectionAsync(It.IsAny<CancellationToken>()))
                    .Returns<CancellationToken>(async token => {
                        int count = Interlocked.Increment(ref active);
                        maximum = Math.Max(maximum, count);
                        if (Interlocked.Increment(ref created) == 1) first.TrySetResult();
                        else second.TrySetResult();
                        await Task.Delay(Timeout.Infinite, token);
                    });
                server.Setup(pipe => pipe.Dispose()).Callback(() => Interlocked.Decrement(ref active));
                return server.Object;
            });
            Task old = _vm.ListenForClients();
            await first.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.AreSame(old, _vm.ListenForClients(), "Duplicate load must share the current listener");
            _vm.StopListenForClients();
            Task restarted = _vm.ListenForClients();
            await second.Task.WaitAsync(TimeSpan.FromSeconds(3));
            _vm.StopListenForClients();
            await Task.WhenAll(old, restarted).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.AreEqual(2, created);
            Assert.AreEqual(1, maximum, "Old pipe must release its name before the next listener starts");
            Assert.AreEqual(0, active);
            _vm.Dispose();
            await _vm.ListenForClients();
            Assert.AreEqual(2, created, "Disposed view model must not create another pipe");
        }

        [TestMethod]
        public void StopListenForClients_WhenCalled_DoesNotThrow() {
            // 验证取消操作本身不抛出
            _vm.StopListenForClients();
        }

        // ── Dispose ───────────────────────────────────────────────────

        [TestMethod]
        public void Dispose_WhenCalledTwice_DoesNotThrow() {
            _vm.Dispose();
            _vm.Dispose(); // 第二次不应抛出
        }

        [TestMethod]
        public void Dispose_CancelsCtsListen() {
            // ListenForClients 内部依赖 _ctsListen，Dispose 后再 Stop 不应出错
            _vm.Dispose();
            _vm.StopListenForClients(); // 不抛出即通过
        }

        [TestMethod]
        public void SourceSelection_PreservesReferencesAndDoesNotControlDesktopPlayback() {
            _settings.SetupProperty(item => item.ScreenSaverSource, new VirtualPaper.Common.Runtime.ScreenSaver.ScreenSaverSourceOptions());
            _vm.SourceIndex = 1;
            _vm.SetSourceWallpaper("wallpaper-id", "Chosen wallpaper");
            Assert.AreEqual("wallpaper-id", _settings.Object.ScreenSaverSource.WallpaperUid);
            Assert.AreEqual("Chosen wallpaper", _vm.SourceWallpaperName);
            _vm.SourceIndex = 2;
            var group = new VirtualPaper.Common.Runtime.WallpaperLoop.WallpaperLoopGroup { Name = "Group", Id = "group-id" };
            _vm.UpdateSourceGroups([group]);
            _vm.SelectedSourceGroup = group;
            _vm.SourceRandom = true;
            Assert.AreEqual("group-id", _settings.Object.ScreenSaverSource.GroupId);
            Assert.AreEqual("wallpaper-id", _settings.Object.ScreenSaverSource.WallpaperUid);
            Assert.IsTrue(_settings.Object.ScreenSaverSource.Random);
            _scrCommandsClient.Verify(item => item.Start(), Times.Never);
            _scrCommandsClient.Verify(item => item.Stop(), Times.Never);
        }

        [TestMethod]
        public void SourceInterval_UsesSecondsInStorageAndIgnoresInvalidNumberInput() {
            _settings.SetupProperty(item => item.ScreenSaverSource, new VirtualPaper.Common.Runtime.ScreenSaver.ScreenSaverSourceOptions());
            _vm.SourceIntervalValue = 3;
            Assert.AreEqual(180, _settings.Object.ScreenSaverSource.IntervalSeconds);
            _vm.SourceIntervalUnitIndex = 2;
            Assert.AreEqual(10800, _settings.Object.ScreenSaverSource.IntervalSeconds);
            _vm.SourceIntervalValue = 100;
            Assert.AreEqual(86400, _settings.Object.ScreenSaverSource.IntervalSeconds);
            _vm.SourceIntervalValue = double.NaN;
            Assert.AreEqual(86400, _settings.Object.ScreenSaverSource.IntervalSeconds);
            _vm.UpdateSourceGroups([]);
            Assert.IsNull(_vm.SelectedSourceGroup);
        }

        [TestMethod]
        public void SourceLanguageRefresh_PreservesSelectionIntervalAndReferencesWithoutSaving() {
            var options = new VirtualPaper.Common.Runtime.ScreenSaver.ScreenSaverSourceOptions {
                Source = VirtualPaper.Common.Runtime.ScreenSaver.ScreenSaverSource.Group,
                GroupId = "saved-group", WallpaperUid = "saved-wallpaper", IntervalSeconds = 7200, Random = true,
            };
            _settings.SetupProperty(item => item.ScreenSaverSource, options);
            _vm.Dispose();
            _vm = new ScreenSaverViewModel(_userSettingsClient.Object, _scrCommandsClient.Object, _pipeServerFactory.Object, _storagePicker.Object);
            var group = new VirtualPaper.Common.Runtime.WallpaperLoop.WallpaperLoopGroup { Id = options.GroupId, Name = "Saved group" };
            _vm.UpdateSourceGroups([group]);
            _userSettingsClient.Invocations.Clear();
            _vm.PropertyChanged += (_, args) => {
                // 语言热切换重建 ComboBox 条目时，临时索引不能反写已保存的来源和单位
                if (args.PropertyName == nameof(_vm.SourceNames)) _vm.SourceIndex = 0;
                if (args.PropertyName == nameof(_vm.SourceIntervalUnits)) _vm.SourceIntervalUnitIndex = 0;
            };
            typeof(ScreenSaverViewModel).GetMethod("OnLanguageUpdated",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(_vm, [null, EventArgs.Empty]);

            Assert.AreEqual(options, _settings.Object.ScreenSaverSource);
            Assert.AreEqual(2, _vm.SourceIndex);
            Assert.AreEqual(2, _vm.SourceIntervalUnitIndex);
            Assert.AreEqual(2d, _vm.SourceIntervalValue);
            Assert.AreSame(group, _vm.SelectedSourceGroup);
            _vm.UpdateSourceGroups([]);
            Assert.IsNull(_vm.SelectedSourceGroup);
            Assert.AreEqual(options.GroupId, _settings.Object.ScreenSaverSource.GroupId);
            _userSettingsClient.Verify(item => item.SaveAsync<ISettings>(), Times.Never);
            _scrCommandsClient.Verify(item => item.Start(), Times.Never);
        }

        [TestMethod]
        public void DisplaySelection_PreservesDisconnectedIdAndRestoresChoiceAfterReconnectWithoutSaving() {
            _settings.SetupProperty(item => item.ScreenSaverDisplay, new VirtualPaper.Common.Runtime.ScreenSaver.ScreenSaverDisplayOptions());
            var monitor = new VirtualPaper.Models.Cores.Monitor { DeviceId = "side", Content = "2" };
            _vm.UpdateDisplayMonitors([monitor]);
            _vm.DisplayModeIndex = 1;
            _vm.SelectedDisplay = _vm.DisplayChoices.Single(choice => choice.DeviceId == "side");
            Assert.AreEqual("side", _settings.Object.ScreenSaverDisplay.MonitorDeviceId);
            _userSettingsClient.Invocations.Clear();
            _vm.UpdateDisplayMonitors([]);
            Assert.AreEqual("side", _vm.SelectedDisplay!.DeviceId);
            Assert.AreEqual(LanguageUtil.GetI18n("ScreenSaver_DisplayUnavailable"), _vm.SelectedDisplay.Name);
            _vm.UpdateDisplayMonitors([monitor]);
            Assert.AreEqual("side", _vm.SelectedDisplay!.DeviceId);
            Assert.AreEqual(string.Format(LanguageUtil.GetI18n("ScreenSaver_DisplayMonitorFormat"), "2"), _vm.SelectedDisplay.Name);
            _userSettingsClient.Verify(item => item.SaveAsync<ISettings>(), Times.Never);
            _scrCommandsClient.Verify(item => item.Start(), Times.Never);
            _scrCommandsClient.Verify(item => item.Stop(), Times.Never);
        }

        [TestMethod]
        public void DisplayLanguageRefresh_DoesNotResetTargetOrMode() {
            var options = new VirtualPaper.Common.Runtime.ScreenSaver.ScreenSaverDisplayOptions {
                Mode = VirtualPaper.Common.Runtime.ScreenSaver.ScreenSaverDisplayMode.Selected, MonitorDeviceId = "side",
            };
            _settings.SetupProperty(item => item.ScreenSaverDisplay, options);
            _vm.UpdateDisplayMonitors([new VirtualPaper.Models.Cores.Monitor { DeviceId = "side", Content = "2" }]);
            _userSettingsClient.Invocations.Clear();
            _vm.PropertyChanged += (_, args) => {
                if (args.PropertyName == nameof(_vm.DisplayModes)) _vm.DisplayModeIndex = 0;
            };
            typeof(ScreenSaverViewModel).GetMethod("OnLanguageUpdated",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(_vm, [null, EventArgs.Empty]);
            Assert.AreEqual(options, _settings.Object.ScreenSaverDisplay);
            Assert.AreEqual("side", _vm.SelectedDisplay!.DeviceId);
            _userSettingsClient.Verify(item => item.SaveAsync<ISettings>(), Times.Never);
        }

        // ── Effects 集合初始化 ─────────────────────────────────────────

        [TestMethod]
        public void Effects_AfterConstruction_IncludeLegacyAndSixNewChoices() {
            Assert.HasCount(8, _vm.Effects);
            Assert.AreEqual(LanguageUtil.GetI18n("ScreenSaver__effectNone"), _vm.Effects[0]);
            Assert.AreEqual(LanguageUtil.GetI18n("ScreenSaver__effectBubble"), _vm.Effects[1]);
            Assert.AreEqual(LanguageUtil.GetI18n("ScreenSaver__effectMeteors"), _vm.Effects[7]);
        }

    }
}
