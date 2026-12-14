using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.Common.Utils.IPC;
using VirtualPaper.Common.Utils.Storage.Adapter;
using VirtualPaper.Common.Utils.ThreadContext;
using VirtualPaper.Grpc.Client.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Models.Mvvm;
using VirtualPaper.PlayerWeb.Core.WebView.Windows;
using VirtualPaper.UIComponent.Templates;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.WpSettingsPanel.Utils;
using VirtualPaper.WpSettingsPanel.Views;
using Windows.Storage;
using WinUIEx;

namespace VirtualPaper.WpSettingsPanel.ViewModels {
    public partial class WpSettingsViewModel : ObservableObject, IDisposable {
        public ObservableCollection<IMonitor> Monitors { get; set; } = [];
        private IMonitor? SelectedMonitor => Monitors.ElementAtOrDefault(SelectedMonitorIndex);
        public List<WpArrangeDataModel> WpArrangements { get; set; } = [];

        /// <summary>类型过滤选项列表，绑定到下拉多选 UI。</summary>
        public ObservableCollection<WpTypeFilterItem> TypeFilters { get; } = [];
        private string[] _libraryTags = [];
        public string[] TagSuggestions { get; private set; } = [];
        private bool? _favoritesOnly = false;
        public bool? FavoritesOnly {
            get => _favoritesOnly;
            set {
                if (_favoritesOnly == value) return;
                _favoritesOnly = value;
                OnPropertyChanged();
                UpdateTypeFilterLabel();
                BroadcastFilter();
            }
        }
        private string _tagKeyword = "";
        public string TagKeyword {
            get => _tagKeyword;
            set {
                if (_tagKeyword == (value ?? "")) return;
                _tagKeyword = value ?? "";
                OnPropertyChanged();
                UpdateTagSuggestions();
                UpdateTypeFilterLabel();
                BroadcastFilter();
            }
        }
        private WallpaperSortOrder _sortOrder;
        public WallpaperSortOrder SortOrder {
            get => _sortOrder;
            set { if (_sortOrder == value) return; _sortOrder = value; OnPropertyChanged(); BroadcastFilter(); }
        }

        internal void UpdateTags(IEnumerable<string> tags) {
            var normalized = WallpaperOrganization.NormalizeTags(tags);
            if (_libraryTags.SequenceEqual(normalized)) return;
            _libraryTags = normalized;
            // Inventory refreshes must not replace the user's input or invent a tag for it.
            UpdateTagSuggestions();
        }

        private void UpdateTagSuggestions() {
            string keyword = TagKeyword.Trim();
            var suggestions = _libraryTags.Where(tag => tag.Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (TagSuggestions.SequenceEqual(suggestions)) return;
            TagSuggestions = suggestions;
            OnPropertyChanged(nameof(TagSuggestions));
        }

        public string SearchKeyword => _currentTitleKeyword;

        public void ClearLibraryFilters() {
            _currentTitleKeyword = "";
            OnPropertyChanged(nameof(SearchKeyword));
            _tagKeyword = "";
            _favoritesOnly = false;
            foreach (var item in TypeFilters) item.IsSelected = false;
            OnPropertyChanged(nameof(TagKeyword));
            UpdateTagSuggestions();
            OnPropertyChanged(nameof(FavoritesOnly));
            UpdateTypeFilterLabel();
            BroadcastFilter();
        }

        private string _typeFilterLabel = string.Empty;
        /// <summary>筛选按钮显示文本，包含已启用的类型、标签和收藏条件数量。</summary>
        public string TypeFilterLabel {
            get => _typeFilterLabel;
            private set { _typeFilterLabel = value; OnPropertyChanged(); }
        }

        private int _selectedWpArrangementsIndex = -1;
        public int SelectedWpArrangementsIndex {
            get => _selectedWpArrangementsIndex;
            set {
                if (_selectedWpArrangementsIndex == value) return;

                _selectedWpArrangementsIndex = value;
                OnPropertyChanged();
                UpdateWpArrange(value);
            }
        }

        private int _selectedMonitorIndex = 0;
        public int SelectedMonitorIndex {
            get => _selectedMonitorIndex;
            set {
                if (_selectedMonitorIndex == value) return;

                _selectedMonitorIndex = value;
                OnPropertyChanged();
            }
        }

        public ICommand? AddToLibCommand { get; private set; }
        public ICommand? WpCloseCommand { get; private set; }
        public ICommand? WpDetectCommand { get; private set; }
        public ICommand? WpIdentifyCommand { get; private set; }
        public ICommand? WpAdjustCommand { get; private set; }

        public WpSettingsViewModel(
            IMonitorManagerClient monitorManagerClient,
            IWallpaperControlClient wallpaperControlClient,
            IUserSettingsClient userSettingsClient,
            IStoragePicker storagePicker) {
            _monitorManagerClient = monitorManagerClient;
            _wpControlClient = wallpaperControlClient;
            _userSettingsClient = userSettingsClient;
            _storagePicker = storagePicker;

            InitMonitors();
            InitCommand();
            InitTypeFilters();
            _monitorManagerClient.MonitorChanged += OnMonitorChanged;
            LanguageUtil.LanguageUpdated += OnLanguageUpdated;
        }

        private void OnLanguageUpdated(object? sender, EventArgs args) {
            string[] keys = [Constants.I18n.WpLib_TypeFilter_StaticImage, Constants.I18n.WpLib_TypeFilter_DynamicImage,
                Constants.I18n.WpLib_TypeFilter_Video, Constants.I18n.WpLib_TypeFilter_WebInteractive];
            for (int i = 0; i < TypeFilters.Count; i++) TypeFilters[i].UpdateLabel(LanguageUtil.GetI18n(keys[i]));
            UpdateTypeFilterLabel();
        }

        public void Dispose() {
            if (_isDisposed) return;
            _isDisposed = true;
            _monitorManagerClient.MonitorChanged -= OnMonitorChanged;
            LanguageUtil.LanguageUpdated -= OnLanguageUpdated;
        }

        private void OnMonitorChanged(object? sender, EventArgs args) {
            if (_isDisposed) return;
            object binding = Volatile.Read(ref _monitorBinding);
            // RPC 刷新会替换显示器对象，先取得本次缩略图快照，再更新界面原有的绑定对象
            var thumbnails = _monitorManagerClient.Monitors.Select(m => (m.DeviceId, m.ThumbnailPath)).ToArray();
            CrossThreadInvoker.InvokeOnUIThread(() => {
                // 重开浮窗已经绑定最新对象，旧绑定排队的通知不能再覆盖它
                if (_isDisposed || !ReferenceEquals(binding, _monitorBinding)) return;
                foreach (var monitor in Monitors) {
                    var current = thumbnails.FirstOrDefault(item => item.DeviceId == monitor.DeviceId);
                    if (current.DeviceId != null && monitor.ThumbnailPath != current.ThumbnailPath)
                        monitor.ThumbnailPath = current.ThumbnailPath;
                }
            });
        }

        #region Init
        public void InitFlyoutData() {
            InitWpArrangments();
            InitMonitors(); // 打开时同步显示器和布局；浮窗内的缩略图由通知持续更新
        }

        private void InitCommand() {
            AddToLibCommand = new RelayCommand(async () => {
                await ShowAddToLibDialogAsync();
            });
            WpCloseCommand = new RelayCommand(
                Close,
                () => Interlocked.CompareExchange(ref _canClose, 0, 0) == 1
            );
            WpDetectCommand = new RelayCommand(
                Detect,
                () => Interlocked.CompareExchange(ref _canDetect, 0, 0) == 1
            );
            WpIdentifyCommand = new RelayCommand(
                Identify,
                () => Interlocked.CompareExchange(ref _canIdentify, 0, 0) == 1
            );
            WpAdjustCommand = new RelayCommand(
                Adjust,
                () => Interlocked.CompareExchange(ref _canAdjust, 0, 0) == 1
            );
        }

        private void InitMonitors() {
            Volatile.Write(ref _monitorBinding, new object());
            int cachedIndex = SelectedMonitorIndex;

            _monitors.Clear();
            switch (_userSettingsClient.Settings.WallpaperArrangement) {
                case WallpaperArrangement.Per: {
                        foreach (var monitor in _monitorManagerClient.Monitors) {
                            _monitors.Add(monitor);
                        }
                    }
                    break;
                case WallpaperArrangement.Duplicate:
                case WallpaperArrangement.Expand: {
                        if (_monitorManagerClient.PrimaryMonitor is not { } primaryMonitor) break;
                        var monitor = primaryMonitor.CloneWithPrimaryInfo();
                        monitor.Content = _userSettingsClient.Settings.WallpaperArrangement.ToString();
                        _monitors.Add(monitor);
                    }
                    break;
            }

            Monitors.SetRange(_monitors.OrderBy(m => m.SystemIndex));
            SelectedMonitorIndex = (cachedIndex >= 0 && cachedIndex < _monitors.Count) ? cachedIndex : 0;
        }

        private void InitWpArrangments() {
            WpArrangements.Clear();

            WpArrangements.Add(new WpArrangeDataModel(
                Method: LanguageUtil.GetI18n(Constants.I18n.WpArrange_Per),
                Tooltip: LanguageUtil.GetI18n(Constants.I18n.WpArrange_PerExplain)));
            WpArrangements.Add(new WpArrangeDataModel(
                Method: LanguageUtil.GetI18n(Constants.I18n.WpArrange_Duplicate),
                Tooltip: LanguageUtil.GetI18n(Constants.I18n.WpArrange_DuplicateExplain)));
            WpArrangements.Add(new WpArrangeDataModel(
                Method: LanguageUtil.GetI18n(Constants.I18n.WpArrange_Expand),
                Tooltip: LanguageUtil.GetI18n(Constants.I18n.WpArrange_ExpandExplain)));

            SelectedWpArrangementsIndex = (int)_userSettingsClient.Settings.WallpaperArrangement;
        }

        private void InitTypeFilters() {
            TypeFilters.Add(new WpTypeFilterItem(
                [FileType.FImage],
                LanguageUtil.GetI18n(Constants.I18n.WpLib_TypeFilter_StaticImage)));
            TypeFilters.Add(new WpTypeFilterItem(
                [FileType.FGif, FileType.FImageAI],
                LanguageUtil.GetI18n(Constants.I18n.WpLib_TypeFilter_DynamicImage)));
            TypeFilters.Add(new WpTypeFilterItem(
                [FileType.FVideo],
                LanguageUtil.GetI18n(Constants.I18n.WpLib_TypeFilter_Video)));
            TypeFilters.Add(new WpTypeFilterItem(
                [FileType.FWebZip],
                LanguageUtil.GetI18n(Constants.I18n.WpLib_TypeFilter_WebInteractive)));

            // 初始化标签文本
            _typeFilterLabel = LanguageUtil.GetI18n(Constants.I18n.WpLib_TypeFilter_All);

            // 任一 item 的 IsSelected 变化时重新广播
            foreach (var item in TypeFilters) {
                item.PropertyChanged += (_, args) => {
                    if (args.PropertyName == nameof(WpTypeFilterItem.IsSelected)) OnTypeFilterChanged();
                };
            }
        }
        #endregion

        public void RegisterLibraryContents(IFilterable filterable) {
            // 清理已死亡的引用
            _filterables.RemoveAll(x => !x.TryGetTarget(out _));

            // 检查是否已存在存活的引用
            if (_filterables.Any(x => x.TryGetTarget(out var target) && target == filterable)) return;

            // 添加弱引用
            _filterables.Add(new WeakReference<IFilterable>(filterable));
        }

        public void OnFilterChanged(FilterKey fk, string text) {
            if (fk == FilterKey.LibraryTitle) {
                if (_currentTitleKeyword == text) return;
                _currentTitleKeyword = text;
                OnPropertyChanged(nameof(SearchKeyword));
            }
            BroadcastFilter();
        }

        private void OnTypeFilterChanged() {
            UpdateTypeFilterLabel();
            BroadcastFilter();
        }

        private void UpdateTypeFilterLabel() {
            int count = TypeFilters.Count(f => f.IsSelected == true)
                + (string.IsNullOrWhiteSpace(TagKeyword) ? 0 : 1) + (FavoritesOnly == true ? 1 : 0);
            string baseLabel = LanguageUtil.GetI18n(Constants.I18n.WpLib_TypeFilter_All);
            TypeFilterLabel = count == 0 ? baseLabel : $"{baseLabel} ({count})";
        }

        private void BroadcastFilter() {
            // 收集当前已勾选类型对应的 FileType 集合
            var activeTypes = TypeFilters
                .Where(f => f.IsSelected == true)
                .SelectMany(f => f.FTypes)
                .ToHashSet();

            var context = new FilterContext {
                TitleKeyword = _currentTitleKeyword,
                ActiveTypes = activeTypes.Count > 0 ? activeTypes : null,
                Tag = TagKeyword,
                FavoritesOnly = FavoritesOnly == true,
                SortOrder = SortOrder,
            };

            for (int i = _filterables.Count - 1; i >= 0; i--) {
                if (_filterables[i].TryGetTarget(out var target)) {
                    target.ApplyFilter(context);
                }
                else {
                    _filterables.RemoveAt(i);
                }
            }
        }

        private async Task ShowAddToLibDialogAsync() {
            IReadOnlyList<IStorageItem> files = [];

            var addToLibViewModel = new AddToLibViewModel(_storagePicker);
            var dialog = GlobalDialogUtils.CreateDialogWithoutTitle(
                new AddToLib(addToLibViewModel),
                LanguageUtil.GetI18n(Constants.I18n.Text_Confirm));
            if (dialog == null) return;
            dialog.CloseButtonText = LanguageUtil.GetI18n(Constants.I18n.Text_Cancel);

            addToLibViewModel.OnRequestAddFile += (_, e) => {
                files = e;
                dialog?.Hide();
            };
            addToLibViewModel.OnRequestAddFolder += async (_, e) => {
                var items = await e.GetItemsAsync();
                files = items;

                dialog?.Hide();
            };

            await dialog.ShowAsync();
            if (files.Count == 0) return;

            var libViewModel = AppServiceLocator.Services.GetRequiredService<LibraryContentsViewModel>();
            await libViewModel.DropFilesAsync(files);
        }

        internal async void UpdateWpArrange(int tag) {
            var ctx = ArcPageContextManager.GetContext<WpSettings>();
            var loadingCtx = ctx?.LoadingContext;
            if (loadingCtx == null) return;

            await loadingCtx.RunAsync(
                operation: async token => {
                    try {
                        var type = (WallpaperArrangement)tag;
                        if (type == _userSettingsClient.Settings.WallpaperArrangement) return;
                        var oldType = _userSettingsClient.Settings.WallpaperArrangement;
                        _userSettingsClient.Settings.WallpaperArrangement = type;
                        await _userSettingsClient.SaveAsync<ISettings>();

                        var response = await _wpControlClient.RestartAllWallpapersAsync();
                        if (response.IsFinished != true) {
                            GlobalMessageUtil.ShowError(
                                message: Constants.I18n.Dialog_Content_ApplyError,
                                isNeedLocalizer: true);
                            // 恢复
                            SelectedWpArrangementsIndex = (int)oldType;
                            _userSettingsClient.Settings.WallpaperArrangement = oldType;
                            await _userSettingsClient.SaveAsync<ISettings>();
                            return;
                        }
                    }
                    catch (Exception ex) {
                        ArcLog.GetLogger<WpSettingsViewModel>().Error(ex);
                    }
                    finally {
                        InitMonitors();
                    }
                });
        }

        #region Buttons Command
        public async void Close() => await CloseAsync();

        internal async Task CloseAsync() {
            if (SelectedMonitor is not { } monitor) return;
            if (Interlocked.Exchange(ref _canClose, 0) != 1) return;
            (WpCloseCommand as RelayCommand)?.RaiseCanExecuteChanged();

            await _wpControlClient.CloseWallpaperAsync(monitor);
            monitor.ThumbnailPath = string.Empty;

            Interlocked.Exchange(ref _canClose, 1);
            (WpCloseCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }

        public async void Detect() => await DetectAsync();

        internal async Task DetectAsync(Task? cooldown = null) {
            if (Interlocked.Exchange(ref _canDetect, 0) != 1) return;
            (WpDetectCommand as RelayCommand)?.RaiseCanExecuteChanged();

            InitMonitors();
            GlobalMessageUtil.ShowInfo(
                message: Constants.I18n.Dialog_Content_GetMonitorsAsync,
                key: Constants.I18n.Dialog_Content_GetMonitorsAsync,
                isNeedLocalizer: true,
                extraMsg: $" {Monitors.Count}");
            await (cooldown ?? Task.Delay(3000));

            Interlocked.Exchange(ref _canDetect, 1);
            (WpDetectCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }

        public async void Identify() => await IdentifyAsync();

        internal async Task IdentifyAsync(Task? cooldown = null) {
            if (Interlocked.Exchange(ref _canIdentify, 0) != 1) return;
            (WpIdentifyCommand as RelayCommand)?.RaiseCanExecuteChanged();

            await _monitorManagerClient.IdentifyMonitorsAsync();
            await (cooldown ?? Task.Delay(3000));

            Interlocked.Exchange(ref _canIdentify, 1);
            (WpIdentifyCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }

        internal async void Adjust() {
            if (SelectedMonitor is not { } monitor) return;
            if (Interlocked.Exchange(ref _canAdjust, 0) != 1) return;
            (WpAdjustCommand as RelayCommand)?.RaiseCanExecuteChanged();

            var ctx = ArcPageContextManager.GetContext<WpSettings>();
            var loadingCtx = ctx?.LoadingContext;
            if (loadingCtx == null) return;

            var ctsAdjust = new CancellationTokenSource();
            await loadingCtx.RunAsync(
                operation: async token => {
                    try {
                        if (monitor.ThumbnailPath == string.Empty) {
                            return;
                        }

                        if (_adjusts.TryGetValue(monitor.DeviceId, out var adjust)) {
                            adjust.Activate();
                            return;
                        }

                        string monitorId = monitor.DeviceId;
                        var jsonString = await _wpControlClient.GetPlayerStartArgsByMonitorIdAsync(monitorId, token);
                        var adjustWindow = new AdjustConfig(jsonString);
                        adjustWindow.Closed += OnAdjustWindowClosed;
                        adjustWindow.Applied += (sender, context) => {
                            adjustWindow.Close();
                        };
                        adjustWindow.EffectChanged += (sender, e) => {
                            var ipcMessage = new VirtualPaperGeneralEffect() {
                                EffectValue = e,
                            };
                            _wpControlClient.SendMessageWallpaperAsync(monitorId, ipcMessage);
                        };
                        _adjusts.Add(monitorId, adjustWindow);
                        adjustWindow.Show();
                        adjustWindow.Activate();
                    }
                    catch (Exception ex) {
                        ArcLog.GetLogger<LibraryContentsViewModel>().Error(ex);
                        GlobalMessageUtil.ShowException(ex);
                    }
                }, cts: ctsAdjust);

            Interlocked.Exchange(ref _canAdjust, 1);
            (WpAdjustCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }

        internal void UpdateAdjustWindowCache() {
            if (SelectedMonitor is not { } monitor) return;
            if (_adjusts.TryGetValue(monitor.DeviceId, out var adjust)) {
                adjust.Closed -= OnAdjustWindowClosed;
                adjust.Close();
            }            
            _adjusts.Remove(monitor.DeviceId);
        }

        private void OnAdjustWindowClosed(object sender, WindowEventArgs e) {
            // 窗口可能在目标断开或选择已切换后关闭，按实际窗口查找原目标
            string? monitorId = _adjusts.FirstOrDefault(item => ReferenceEquals(item.Value, sender)).Key;
            if (monitorId == null) return;
            var ipcMessage = new VirtualPaperReloadEffectCmd();
            _wpControlClient.SendMessageWallpaperAsync(monitorId, ipcMessage);
            _adjusts.Remove(monitorId);
        }
        #endregion

        private readonly IList<IMonitor> _monitors = [];
        private readonly IMonitorManagerClient _monitorManagerClient;
        private readonly IWallpaperControlClient _wpControlClient;
        private readonly IUserSettingsClient _userSettingsClient;
        private readonly IStoragePicker _storagePicker;
        private readonly List<WeakReference<IFilterable>> _filterables = [];
        private readonly Dictionary<string, ArcWindow> _adjusts = [];

        private string _currentTitleKeyword = string.Empty;

        private volatile int _canClose = 1;
        private volatile int _canDetect = 1;
        private volatile int _canIdentify = 1;
        private volatile int _canAdjust = 1;
        private volatile bool _isDisposed;
        private object _monitorBinding = new();
    }

    public record WpArrangeDataModel(string Method, string Tooltip);
}
