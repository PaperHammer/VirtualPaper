using Moq;
using VirtualPaper.Common;
using VirtualPaper.Common.Utils.Storage.Adapter;
using VirtualPaper.Common.Utils.ThreadContext;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.UI.Test.Utils;
using VirtualPaper.WpSettingsPanel.Utils;
using VirtualPaper.WpSettingsPanel.ViewModels;

namespace VirtualPaper.UI.Test.T_WpSettings {
    [TestClass]
    public class WpSettingsViewModelTests {
        private Mock<IMonitorManagerClient> _monitorManagerClient = null!;
        private Mock<IWallpaperControlClient> _wpControlClient = null!;
        private Mock<IUserSettingsClient> _userSettingsClient = null!;
        private Mock<ISettings> _settings = null!;
        private Mock<IMonitor> _primaryMonitor = null!;
        private Mock<IStoragePicker> _storagePicker = null!;
        private WpSettingsViewModel _vm = null!;

        [TestCleanup]
        public void Cleanup() => _vm?.Dispose();

        [TestInitialize]
        public void Setup() {
            CrossThreadInvoker.Initialize(new TUiSynchronizationContext());
            _monitorManagerClient = new Mock<IMonitorManagerClient>();
            _wpControlClient = new Mock<IWallpaperControlClient>();
            _userSettingsClient = new Mock<IUserSettingsClient>();
            _settings = new Mock<ISettings>();
            _primaryMonitor = new Mock<IMonitor>();
            _storagePicker = new Mock<IStoragePicker>();

            _settings.SetupProperty(s => s.WallpaperArrangement, WallpaperArrangement.Per);
            _userSettingsClient.Setup(u => u.Settings).Returns(_settings.Object);

            _primaryMonitor.Setup(m => m.CloneWithPrimaryInfo()).Returns(_primaryMonitor.Object);
            _primaryMonitor.SetupProperty(m => m.Content);
            _primaryMonitor.SetupProperty(m => m.SystemIndex, 0);
            _primaryMonitor.Setup(m => m.DeviceId).Returns("MONITOR_0");
            _monitorManagerClient.Setup(m => m.PrimaryMonitor).Returns(_primaryMonitor.Object);
        }

        private WpSettingsViewModel CreateVm(IEnumerable<IMonitor>? monitors = null) {
            var list = monitors ?? new[] { _primaryMonitor.Object };
            _monitorManagerClient.Setup(m => m.Monitors).Returns(list.ToList().AsReadOnly());
            return new WpSettingsViewModel(
                _monitorManagerClient.Object,
                _wpControlClient.Object,
                _userSettingsClient.Object,
                _storagePicker.Object);
        }

        // ── SelectedWpArrangementsIndex setter ────────────────────────

        [TestMethod]
        [Description("Setting SelectedWpArrangementsIndex to the same value should NOT raise PropertyChanged")]
        public void SelectedWpArrangementsIndex_WhenValueUnchanged_DoesNotRaisePropertyChanged() {
            _vm = CreateVm();
            // force initial value to 0
            _vm.SelectedWpArrangementsIndex = 0;
            bool raised = false;
            _vm.PropertyChanged += (_, e) => {
                if (e.PropertyName == nameof(_vm.SelectedWpArrangementsIndex)) raised = true;
            };

            _vm.SelectedWpArrangementsIndex = 0;

            Assert.IsFalse(raised,
                "PropertyChanged should NOT fire when the same index is set again");
        }

        [TestMethod]
        [Description("Setting SelectedWpArrangementsIndex to a new value should raise PropertyChanged")]
        public void SelectedWpArrangementsIndex_WhenValueChanged_RaisesPropertyChanged() {
            _vm = CreateVm();
            _vm.SelectedWpArrangementsIndex = 0;
            bool raised = false;
            _vm.PropertyChanged += (_, e) => {
                if (e.PropertyName == nameof(_vm.SelectedWpArrangementsIndex)) raised = true;
            };

            _vm.SelectedWpArrangementsIndex = 1;

            Assert.IsTrue(raised,
                "PropertyChanged should fire when SelectedWpArrangementsIndex changes");
        }

        [TestMethod]
        [Description("SelectedWpArrangementsIndex should be initialized from WallpaperArrangement in settings after InitFlyoutData")]
        public void SelectedWpArrangementsIndex_AfterInitFlyoutData_MatchesArrangementSetting() {
            _settings.Object.WallpaperArrangement = WallpaperArrangement.Duplicate;
            _vm = CreateVm();
            _vm.InitFlyoutData();

            Assert.AreEqual((int)WallpaperArrangement.Duplicate, _vm.SelectedWpArrangementsIndex,
                "SelectedWpArrangementsIndex must reflect the current WallpaperArrangement after InitFlyoutData");
        }

        // ── SelectedMonitorIndex setter ───────────────────────────────

        [TestMethod]
        public void SelectedMonitorIndex_WhenValueUnchanged_DoesNotRaisePropertyChanged() {
            _vm = CreateVm();
            bool raised = false;
            _vm.PropertyChanged += (_, e) => {
                if (e.PropertyName == nameof(_vm.SelectedMonitorIndex)) raised = true;
            };

            _vm.SelectedMonitorIndex = 0; // 默认值也是 0

            Assert.IsFalse(raised);
        }

        [TestMethod]
        public void SelectedMonitorIndex_WhenValueChanged_RaisesPropertyChanged() {
            var m1 = MakeMonitor(0);
            var m2 = MakeMonitor(1);
            _vm = CreateVm(new[] { m1.Object, m2.Object });

            bool raised = false;
            _vm.PropertyChanged += (_, e) => {
                if (e.PropertyName == nameof(_vm.SelectedMonitorIndex)) raised = true;
            };

            _vm.SelectedMonitorIndex = 1;

            Assert.IsTrue(raised);
        }

        // ── InitMonitors (Per) ────────────────────────────────────────

        [TestMethod]
        public void InitMonitors_WhenArrangementIsPer_AddsAllMonitors() {
            _settings.Object.WallpaperArrangement = WallpaperArrangement.Per;
            var m1 = MakeMonitor(0);
            var m2 = MakeMonitor(1);

            _vm = CreateVm(new[] { m1.Object, m2.Object });

            Assert.HasCount(2, _vm.Monitors);
        }

        [TestMethod]
        public void InitMonitors_WhenArrangementIsPer_OrdersBySystemIndex() {
            _settings.Object.WallpaperArrangement = WallpaperArrangement.Per;
            var m0 = MakeMonitor(systemIndex: 0);
            var m1 = MakeMonitor(systemIndex: 1);
            // 故意反序传入
            _vm = CreateVm(new[] { m1.Object, m0.Object });

            Assert.AreEqual(0, _vm.Monitors[0].SystemIndex);
            Assert.AreEqual(1, _vm.Monitors[1].SystemIndex);
        }

        [TestMethod]
        [DataRow(WallpaperArrangement.Duplicate)]
        [DataRow(WallpaperArrangement.Expand)]
        public void InitMonitors_WhenArrangementIsNotPer_AddsSinglePrimaryMonitor(
            WallpaperArrangement arrangement) {
            _settings.Object.WallpaperArrangement = arrangement;
            _primaryMonitor.Setup(m => m.CloneWithPrimaryInfo()).Returns(_primaryMonitor.Object);

            _vm = CreateVm();

            Assert.HasCount(1, _vm.Monitors);
        }

        [TestMethod]
        [DataRow(WallpaperArrangement.Duplicate)]
        [DataRow(WallpaperArrangement.Expand)]
        public void InitMonitors_WhenArrangementIsNotPer_SetsContentToArrangementName(
            WallpaperArrangement arrangement) {
            _settings.Object.WallpaperArrangement = arrangement;
            _primaryMonitor.Setup(m => m.CloneWithPrimaryInfo()).Returns(_primaryMonitor.Object);

            _vm = CreateVm();

            Assert.AreEqual(arrangement.ToString(), _vm.Monitors[0].Content);
        }

        // ── InitMonitors 索引恢复 ─────────────────────────────────────

        [TestMethod]
        [DataRow(WallpaperArrangement.Duplicate)]
        [DataRow(WallpaperArrangement.Expand)]
        public void InitMonitors_WithoutPrimaryMonitor_RemainsEmptyUntilReconnected(WallpaperArrangement arrangement) {
            _settings.Object.WallpaperArrangement = arrangement;
            _monitorManagerClient.Setup(m => m.PrimaryMonitor).Returns((IMonitor?)null);

            _vm = CreateVm();

            Assert.IsEmpty(_vm.Monitors);
            _primaryMonitor.Verify(m => m.CloneWithPrimaryInfo(), Times.Never);
            _vm.UpdateAdjustWindowCache();
            _vm.WpAdjustCommand!.Execute(null);
            Assert.IsTrue(_vm.WpAdjustCommand.CanExecute(null), "An absent target must not leave adjustment marked as busy.");

            _monitorManagerClient.Setup(m => m.PrimaryMonitor).Returns(_primaryMonitor.Object);
            _vm.InitFlyoutData();

            Assert.HasCount(1, _vm.Monitors);
            Assert.AreEqual(arrangement.ToString(), _vm.Monitors[0].Content);
        }

        [TestMethod]
        public void InitMonitors_WhenCachedIndexValid_RestoresSelectedMonitorIndex() {
            _settings.Object.WallpaperArrangement = WallpaperArrangement.Per;
            var m0 = MakeMonitor(0);
            var m1 = MakeMonitor(1);
            _vm = CreateVm(new[] { m0.Object, m1.Object });

            _vm.SelectedMonitorIndex = 1;
            // 模拟重新调用（内部会保留 cachedIndex = 1）
            _vm.InitFlyoutData();

            Assert.AreEqual(1, _vm.SelectedMonitorIndex);
        }

        [TestMethod]
        public void InitMonitors_WhenCachedIndexOutOfRange_ResetsToZero() {
            _settings.Object.WallpaperArrangement = WallpaperArrangement.Per;
            var m0 = MakeMonitor(0);
            var m1 = MakeMonitor(1);
            _vm = CreateVm(new[] { m0.Object, m1.Object });

            _vm.SelectedMonitorIndex = 1;

            // 切换到 Duplicate，只剩 1 个 monitor，index=1 越界
            _settings.Object.WallpaperArrangement = WallpaperArrangement.Duplicate;
            _vm.InitFlyoutData();

            Assert.AreEqual(0, _vm.SelectedMonitorIndex);
        }

        // ── RegisterLibraryContents ───────────────────────────────────

        [TestMethod]
        public void RegisterLibraryContents_WhenNewFilterable_Registers() {
            _vm = CreateVm();
            var filterable = new Mock<IFilterable>();
            filterable.SetupProperty(f => f.FilterKeyword, FilterKey.LibraryTitle);

            _vm.RegisterLibraryContents(filterable.Object);

            // 验证注册后 OnFilterChanged 能触发它
            _vm.OnFilterChanged(FilterKey.LibraryTitle, "test");
            filterable.Verify(f => f.ApplyFilter(
                It.Is<FilterContext>(ctx => ctx.TitleKeyword == "test")), Times.Once);
        }

        [TestMethod]
        public void RegisterLibraryContents_WhenSameFilterableRegisteredTwice_OnlyRegistersOnce() {
            _vm = CreateVm();
            var filterable = new Mock<IFilterable>();
            filterable.SetupProperty(f => f.FilterKeyword, FilterKey.LibraryTitle);

            _vm.RegisterLibraryContents(filterable.Object);
            _vm.RegisterLibraryContents(filterable.Object);

            _vm.OnFilterChanged(FilterKey.LibraryTitle, "test");
            filterable.Verify(f => f.ApplyFilter(
                It.Is<FilterContext>(ctx => ctx.TitleKeyword == "test")), Times.Once);
        }

        // ── OnFilterChanged ───────────────────────────────────────────

        [TestMethod]
        public void OnFilterChanged_WhenKeyMatches_CallsApplyFilter() {
            _vm = CreateVm();
            var filterable = new Mock<IFilterable>();
            filterable.SetupProperty(f => f.FilterKeyword, FilterKey.LibraryTitle);
            _vm.RegisterLibraryContents(filterable.Object);

            _vm.OnFilterChanged(FilterKey.LibraryTitle, "keyword");

            filterable.Verify(f => f.ApplyFilter(
                It.Is<FilterContext>(ctx => ctx.TitleKeyword == "keyword")), Times.Once);
        }

        [TestMethod]
        public void OnFilterChanged_WhenNoFilterableRegistered_DoesNotCallApplyFilter() {
            _vm = CreateVm();
            var filterable = new Mock<IFilterable>();
            filterable.SetupProperty(f => f.FilterKeyword, FilterKey.LibraryTitle);

            _vm.OnFilterChanged(FilterKey.LibraryTitle, "keyword");

            filterable.Verify(f => f.ApplyFilter(It.IsAny<FilterContext>()), Times.Never);
        }

        [TestMethod]
        public void OnFilterChanged_WhenMultipleFilterablesRegistered_AllReceiveFilter() {
            _vm = CreateVm();

            var filterable1 = new Mock<IFilterable>();
            filterable1.SetupProperty(f => f.FilterKeyword, FilterKey.LibraryTitle);

            var filterable2 = new Mock<IFilterable>();
            filterable2.SetupProperty(f => f.FilterKeyword, FilterKey.LibraryTitle);

            _vm.RegisterLibraryContents(filterable1.Object);
            _vm.RegisterLibraryContents(filterable2.Object);

            _vm.OnFilterChanged(FilterKey.LibraryTitle, "hello");

            filterable1.Verify(f => f.ApplyFilter(
                It.Is<FilterContext>(ctx => ctx.TitleKeyword == "hello")), Times.Once);
            filterable2.Verify(f => f.ApplyFilter(
                It.Is<FilterContext>(ctx => ctx.TitleKeyword == "hello")), Times.Once);
        }

        // ── TypeFilter 广播 ────────────────────────────────────────────

        [TestMethod]
        public void BroadcastFilter_WhenNoTypeFilterSelected_ActiveTypesIsNull() {
            _vm = CreateVm();
            _vm.InitFlyoutData();
            var filterable = new Mock<IFilterable>();
            filterable.SetupProperty(f => f.FilterKeyword, FilterKey.LibraryTitle);
            _vm.RegisterLibraryContents(filterable.Object);

            _vm.OnFilterChanged(FilterKey.LibraryTitle, "test");

            filterable.Verify(f => f.ApplyFilter(
                It.Is<FilterContext>(ctx => ctx.ActiveTypes == null)), Times.Once);
        }

        [TestMethod]
        public void BroadcastFilter_WhenTypeFilterSelected_ActiveTypesContainsMappedTypes() {
            _vm = CreateVm();
            _vm.InitFlyoutData();
            var filterable = new Mock<IFilterable>();
            filterable.SetupProperty(f => f.FilterKeyword, FilterKey.LibraryTitle);
            _vm.RegisterLibraryContents(filterable.Object);

            _vm.TypeFilters[0].IsSelected = true;

            _vm.OnFilterChanged(FilterKey.LibraryTitle, "");

            filterable.Verify(f => f.ApplyFilter(
                It.Is<FilterContext>(ctx =>
                    ctx.ActiveTypes != null &&
                    ctx.ActiveTypes.Contains(FileType.FImage))), Times.AtLeastOnce);
        }

        [TestMethod]
        public void BroadcastFilter_WhenMultipleTypeFiltersSelected_ActiveTypesIsUnion() {
            _vm = CreateVm();
            _vm.InitFlyoutData();
            var filterable = new Mock<IFilterable>();
            filterable.SetupProperty(f => f.FilterKeyword, FilterKey.LibraryTitle);
            _vm.RegisterLibraryContents(filterable.Object);

            _vm.TypeFilters[0].IsSelected = true;
            _vm.TypeFilters[1].IsSelected = true;

            _vm.OnFilterChanged(FilterKey.LibraryTitle, "");

            filterable.Verify(f => f.ApplyFilter(
                It.Is<FilterContext>(ctx =>
                    ctx.ActiveTypes != null &&
                    ctx.ActiveTypes.Contains(FileType.FImage) &&
                    ctx.ActiveTypes.Contains(FileType.FGif))), Times.AtLeastOnce);
        }

        // ── TypeFilterLabel ────────────────────────────────────────────

        [TestMethod]
        public void TypeFilterLabel_WhenNoFilterSelected_ShowsBaseLabel() {
            _vm = CreateVm();
            _vm.InitFlyoutData();

            Assert.DoesNotContain("(", _vm.TypeFilterLabel);
        }

        [TestMethod]
        public void TypeFilterLabel_WhenOneFilterSelected_ShowsCount() {
            _vm = CreateVm();
            _vm.InitFlyoutData();

            _vm.TypeFilters[0].IsSelected = true;

            Assert.Contains("(1)", _vm.TypeFilterLabel);
        }

        [TestMethod]
        public void TypeFilterLabel_WhenTwoFiltersSelected_ShowsCount() {
            _vm = CreateVm();
            _vm.InitFlyoutData();

            _vm.TypeFilters[0].IsSelected = true;
            _vm.TypeFilters[2].IsSelected = true;

            Assert.Contains("(2)", _vm.TypeFilterLabel);
        }

        [TestMethod]
        public void TypeFilterLabel_WhenFavoritesChanges_UpdatesActiveFilterCount() {
            _vm = CreateVm();
            string baseLabel = _vm.TypeFilterLabel;

            _vm.FavoritesOnly = true;
            Assert.Contains("(1)", _vm.TypeFilterLabel);

            _vm.FavoritesOnly = false;
            Assert.AreEqual(baseLabel, _vm.TypeFilterLabel);

            _vm.FavoritesOnly = null;
            Assert.AreEqual(baseLabel, _vm.TypeFilterLabel);
        }

        // ── Detect ────────────────────────────────────────────────────

        [TestMethod]
        public async Task Detect_WhenCalled_CallsInitMonitors() {
            _settings.Object.WallpaperArrangement = WallpaperArrangement.Per;
            var m0 = MakeMonitor(0);
            _monitorManagerClient.Setup(m => m.Monitors).Returns(new List<IMonitor> { m0.Object }.AsReadOnly());
            _vm = new WpSettingsViewModel(
                _monitorManagerClient.Object,
                _wpControlClient.Object,
                _userSettingsClient.Object,
                _storagePicker.Object);

            await _vm.DetectAsync(Task.CompletedTask);

            // Monitors 已被重新填充
            Assert.HasCount(1, _vm.Monitors);
        }

        [TestMethod]
        public async Task Detect_WhenCalledConcurrently_OnlyExecutesOnce() {
            _vm = CreateVm();

            int monitorManagerCallCount = 0;
            _monitorManagerClient.Setup(m => m.Monitors)
                .Callback(() => monitorManagerCallCount++)
                .Returns(new List<IMonitor> { _primaryMonitor.Object }.AsReadOnly());

            var cooldown = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            Task first = _vm.DetectAsync(cooldown.Task);
            Task second = _vm.DetectAsync(cooldown.Task); // 第二次应该被 Interlocked 拦截
            cooldown.SetResult();
            await Task.WhenAll(first, second);

            // 第二次调用在第一次完成前被拦截，只执行了一次
            Assert.AreEqual(1, monitorManagerCallCount);
        }

        // ── Identify ──────────────────────────────────────────────────

        [TestMethod]
        public async Task Identify_WhenCalled_CallsIdentifyMonitorsAsync() {
            _vm = CreateVm();

            await _vm.IdentifyAsync(Task.CompletedTask);

            _monitorManagerClient.Verify(m => m.IdentifyMonitorsAsync(), Times.Once);
        }

        // ── Close ─────────────────────────────────────────────────────

        [TestMethod]
        public async Task Close_WhenCalled_CallsCloseWallpaperAsync() {
            _settings.Object.WallpaperArrangement = WallpaperArrangement.Per;
            var monitor = MakeMonitor(0);
            monitor.SetupProperty(m => m.ThumbnailPath, "some/path");
            _monitorManagerClient
                .Setup(m => m.Monitors)
                .Returns(new List<IMonitor> { monitor.Object }.AsReadOnly());
            _vm = new WpSettingsViewModel(
                _monitorManagerClient.Object,
                _wpControlClient.Object,
                _userSettingsClient.Object,
                _storagePicker.Object);

            await _vm.CloseAsync();

            _wpControlClient.Verify(
                w => w.CloseWallpaperAsync(monitor.Object),
                Times.Once);
        }

        [TestMethod]
        public async Task Close_WhenCalled_ClearsThumbnailPath() {
            _settings.Object.WallpaperArrangement = WallpaperArrangement.Per;
            var monitor = MakeMonitor(0);
            monitor.SetupProperty(m => m.ThumbnailPath, "some/path");
            _monitorManagerClient.Setup(m => m.Monitors).Returns(new List<IMonitor> { monitor.Object }.AsReadOnly());
            _vm = new WpSettingsViewModel(
                _monitorManagerClient.Object,
                _wpControlClient.Object,
                _userSettingsClient.Object,
                _storagePicker.Object);

            await _vm.CloseAsync();

            Assert.AreEqual(string.Empty, _vm.Monitors[0].ThumbnailPath);
        }

        [TestMethod]
        [DataRow(-1)]
        [DataRow(0)]
        [DataRow(2)]
        public async Task Close_WithoutSelectedMonitor_IsIgnoredAndCanBeRetried(int selectedIndex) {
            _vm = CreateVm([]);
            _vm.SelectedMonitorIndex = selectedIndex;

            await _vm.CloseAsync();

            _wpControlClient.Verify(w => w.CloseWallpaperAsync(It.IsAny<IMonitor>()), Times.Never);
            Assert.IsTrue(_vm.WpCloseCommand!.CanExecute(null));

            var monitor = MakeMonitor(0);
            monitor.Object.ThumbnailPath = "preview";
            _vm.Monitors.Add(monitor.Object);
            _vm.SelectedMonitorIndex = 0;
            await _vm.CloseAsync();

            _wpControlClient.Verify(w => w.CloseWallpaperAsync(monitor.Object), Times.Once);
            Assert.AreEqual(string.Empty, monitor.Object.ThumbnailPath);
        }

        [TestMethod]
        public async Task Close_WhenSelectionChangesDuringRpc_UpdatesOnlyTheOriginalMonitor() {
            var original = MakeMonitor(0);
            original.Object.ThumbnailPath = "original-preview";
            var replacement = MakeMonitor(1);
            replacement.Object.ThumbnailPath = "replacement-preview";
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _wpControlClient.Setup(w => w.CloseWallpaperAsync(original.Object)).Returns(completion.Task);
            _vm = CreateVm([original.Object]);

            var closing = _vm.CloseAsync();
            try {
                _vm.Monitors.Clear();
                _vm.Monitors.Add(replacement.Object);
            }
            finally { completion.TrySetResult(); }
            await closing;

            _wpControlClient.Verify(w => w.CloseWallpaperAsync(original.Object), Times.Once);
            Assert.AreEqual(string.Empty, original.Object.ThumbnailPath);
            Assert.AreEqual("replacement-preview", replacement.Object.ThumbnailPath);
            Assert.IsTrue(_vm.WpCloseCommand!.CanExecute(null));
        }

        // ── Commands IsNotNull ────────────────────────────────────────

        [TestMethod]
        [DataRow(nameof(WpSettingsViewModel.AddToLibCommand))]
        [DataRow(nameof(WpSettingsViewModel.WpCloseCommand))]
        [DataRow(nameof(WpSettingsViewModel.WpDetectCommand))]
        [DataRow(nameof(WpSettingsViewModel.WpIdentifyCommand))]
        [DataRow(nameof(WpSettingsViewModel.WpAdjustCommand))]
        public void Command_IsNotNull_AfterConstruction(string commandName) {
            _vm = CreateVm();
            var prop = typeof(WpSettingsViewModel).GetProperty(commandName);
            Assert.IsNotNull(prop?.GetValue(_vm), $"{commandName} 为 null");
        }

        // ── UpdateAdjustWindowCache ───────────────────────────────────

        [TestMethod]
        [Description("UpdateAdjustWindowCache should not throw when no adjust window is open for the current monitor")]
        public void UpdateAdjustWindowCache_WhenNoAdjustWindowOpen_DoesNotThrow() {
            _vm = CreateVm();
            // Simply assert no exception is raised; the adjust window dictionary is empty
            _vm.UpdateAdjustWindowCache();
        }

        [TestMethod]
        [Description("UpdateAdjustWindowCache can be called multiple times safely without side effects")]
        public void UpdateAdjustWindowCache_CalledMultipleTimes_DoesNotThrow() {
            _vm = CreateVm();
            _vm.UpdateAdjustWindowCache();
            _vm.UpdateAdjustWindowCache();
        }

        // ── 辅助方法 ─────────────────────────────────────────────────

        [TestMethod]
        public void LibraryOrganizationFilters_AreBroadcastTogetherAndClearPreservesSort() {
            _vm = CreateVm();
            var filterable = new Mock<IFilterable>();
            _vm.RegisterLibraryContents(filterable.Object);
            _vm.FavoritesOnly = true;
            _vm.TagKeyword = "nature";
            _vm.SortOrder = WallpaperSortOrder.Title;
            _vm.TypeFilters[0].IsSelected = true;
            _vm.OnFilterChanged(FilterKey.LibraryTitle, "forest");

            Assert.AreEqual("forest", _vm.SearchKeyword);

            Assert.Contains("(3)", _vm.TypeFilterLabel);

            filterable.Verify(item => item.ApplyFilter(It.Is<FilterContext>(filter => filter.FavoritesOnly
                && filter.Tag == "nature" && filter.SortOrder == WallpaperSortOrder.Title
                && filter.TitleKeyword == "forest" && filter.ActiveTypes!.Contains(FileType.FImage))), Times.Once);

            _vm.ClearLibraryFilters();

            Assert.AreEqual("", _vm.SearchKeyword);

            Assert.DoesNotContain("(", _vm.TypeFilterLabel);

            filterable.Verify(item => item.ApplyFilter(It.Is<FilterContext>(filter => !filter.FavoritesOnly
                && filter.Tag == "" && filter.TitleKeyword == "" && filter.ActiveTypes == null
                && filter.SortOrder == WallpaperSortOrder.Title)), Times.AtLeastOnce);
        }

        [TestMethod]
        public void UpdatingTags_PreservesInputWithoutAddingItToSuggestions() {
            _vm = CreateVm();
            _vm.UpdateTags(["nature", "night"]);
            _vm.TagKeyword = "nat";
            CollectionAssert.AreEqual(new[] { "nature" }, _vm.TagSuggestions);

            _vm.UpdateTags(["night"]);

            Assert.AreEqual("nat", _vm.TagKeyword);
            Assert.IsEmpty(_vm.TagSuggestions);
            _vm.ClearLibraryFilters();
            Assert.AreEqual("", _vm.TagKeyword);
            CollectionAssert.AreEqual(new[] { "night" }, _vm.TagSuggestions);
        }

        [TestMethod]
        public void TagInput_MatchesSuggestionsAndBroadcastsWithoutRequiringASelection() {
            _vm = CreateVm();
            var filterable = new Mock<IFilterable>();
            _vm.RegisterLibraryContents(filterable.Object);
            _vm.UpdateTags(["森林夜景", "城市夜景", "Calm Nature", "nature", "NATURE"]);

            _vm.TagKeyword = "夜";
            CollectionAssert.AreEquivalent(new[] { "森林夜景", "城市夜景" }, _vm.TagSuggestions);
            filterable.Verify(item => item.ApplyFilter(It.Is<FilterContext>(filter => filter.Tag == "夜")), Times.Once);

            _vm.TagKeyword = " NAT ";
            CollectionAssert.AreEquivalent(new[] { "Calm Nature", "nature" }, _vm.TagSuggestions);
            _vm.TagKeyword = "missing";
            Assert.IsEmpty(_vm.TagSuggestions);
            _vm.TagKeyword = "  ";
            Assert.HasCount(4, _vm.TagSuggestions);
            filterable.Verify(item => item.ApplyFilter(It.Is<FilterContext>(filter => filter.Tag == "  ")), Times.Once);
        }

        private static Mock<IMonitor> MakeMonitor(int systemIndex) {
            var m = new Mock<IMonitor>();
            m.SetupProperty(x => x.SystemIndex, systemIndex);
            m.SetupProperty(x => x.Content, string.Empty);
            m.SetupProperty(x => x.ThumbnailPath, string.Empty);
            m.SetupProperty(x => x.DeviceId, $"monitor_{systemIndex}");
            m.Setup(x => x.CloneWithPrimaryInfo()).Returns(m.Object);
            return m;
        }
    }
}
