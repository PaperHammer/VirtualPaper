using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.WallpaperLoop;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.Common.Utils.Storage.Adapter;
using VirtualPaper.Models.Cores;
using VirtualPaper.UIComponent;
using VirtualPaper.UIComponent.Dialogs;
using VirtualPaper.UIComponent.Templates;
using VirtualPaper.UIComponent.Utils;
using VirtualPaper.WpSettingsPanel.Utils;
using VirtualPaper.WpSettingsPanel.Utils.Interfaces;
using VirtualPaper.WpSettingsPanel.ViewModels;
using Windows.Graphics.Imaging;

namespace VirtualPaper.WpSettingsPanel.Views;

public sealed partial class LockScreenPage : ArcPage {
    public override Type ArcType => typeof(LockScreenPage);

    public LockScreenPage() {
        _viewModel = AppServiceLocator.Services.GetRequiredService<LockScreenViewModel>();
        _recents = AppServiceLocator.Services.GetRequiredService<LockScreenRecentStore>();
        InitializeComponent();
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e) {
        if (_lifetime != null) return;
        _lifetime = new CancellationTokenSource();
        _viewModel.PropertyChanged += ViewModel_Changed;
        LanguageUtil.LanguageUpdated += Language_Updated;
        UpdateControls();
        await LoadPreviewAsync();
        await LoadRecentAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) {
        _lifetime?.Cancel(); _lifetime?.Dispose(); _lifetime = null;
        _previewLoad?.Cancel();
        _pickerDialog?.Hide();
        _viewModel.PropertyChanged -= ViewModel_Changed;
        _viewModel.DiscardSelection();
        LanguageUtil.LanguageUpdated -= Language_Updated;
        PreviewImage.Source = null;
        RecentImages.ItemsSource = null;
        PreviewLoading.IsActive = false;
        PreviewLoading.Visibility = Visibility.Collapsed;
    }

    private async Task LoadPreviewAsync(string? selectedPath = null) {
        if (_lifetime == null || _viewModel.IsBusy) return;
        _previewLoad?.Cancel();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _previewLoad = cancellation;
        var token = cancellation.Token;
        PreviewLoading.IsActive = true;
        try {
            byte[]? bytes = selectedPath == null ? await _viewModel.ReadCurrentAsync(token)
                : await _viewModel.ReadSelectionAsync(selectedPath, token);
            token.ThrowIfCancellationRequested();
            if (bytes == null) {
                if (selectedPath == null) { PreviewImage.Source = null; EmptyPreview.Visibility = Visibility.Visible; }
                return;
            }
            // 限制解码尺寸；离开页面后不保留系统图片、流或位图
            using var source = new MemoryStream(bytes, writable: false);
            using var imageStream = source.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(imageStream).AsTask(token);
            var size = LockScreenViewModel.GetPreviewDecodeSize(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight);
            imageStream.Seek(0);
            var bitmap = new BitmapImage { DecodePixelWidth = size.Width, DecodePixelHeight = size.Height, AutoPlay = false };
            await bitmap.SetSourceAsync(imageStream).AsTask(token);
            token.ThrowIfCancellationRequested();
            if (selectedPath != null) _viewModel.SelectImage(selectedPath, bytes);
            PreviewImage.Source = bitmap;
            EmptyPreview.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) {
            if (!token.IsCancellationRequested) {
                if (selectedPath == null) {
                    _viewModel.ReportPreviewError(ex);
                    PreviewImage.Source = null; EmptyPreview.Visibility = Visibility.Visible;
                }
                else ShowActionError(ex);
            }
        }
        finally {
            if (ReferenceEquals(_previewLoad, cancellation)) {
                _previewLoad = null;
                if (_lifetime != null) UpdateControls();
            }
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadPreviewAsync();

    private void Preview_SizeChanged(object sender, SizeChangedEventArgs e) {
        // 预览上限为 560×315，窄窗口下保持 16:9 缩小；其他内容区域继续随窗口伸展
        if (e.NewSize.Width > 0 && e.NewSize.Width != e.PreviousSize.Width)
            PreviewSurface.Height = e.NewSize.Width * 9 / 16;
    }

    private async Task LoadRecentAsync() {
        if (_lifetime == null) return;
        var token = _lifetime.Token;
        try {
            var items = await Task.Run(() => _recents.ReadAsync(token), token);
            token.ThrowIfCancellationRequested();
            RecentImages.ItemsSource = items;
            EmptyRecent.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async void Recent_Click(object sender, RoutedEventArgs e) {
        if (_lifetime == null || _picking || _viewModel.IsBusy || sender is not Button { Tag: string path }) return;
        await LoadPreviewAsync(path);
    }

    private void RecentThumbnail_Failed(object sender, ExceptionRoutedEventArgs e) {
        if (_lifetime != null && sender is Image image) WallpaperSourceThumbnailConverter.ShowPlaceholder(image);
    }

    private async void ChooseFile_Click(object sender, RoutedEventArgs e) {
        if (_lifetime == null || _picking || _viewModel.IsBusy) return;
        var token = _lifetime.Token;
        _picking = true; UpdateControls();
        try {
            var picker = AppServiceLocator.Services.GetRequiredService<IStoragePicker>();
            var files = await picker.PickFilesAsync(WindowConsts.WindowHandle, LockScreenImageFormats.Extensions, false);
            token.ThrowIfCancellationRequested();
            if (files?.FirstOrDefault() is { } file) await LoadPreviewAsync(file.Path);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { ShowActionError(ex); }
        finally { _picking = false; if (_lifetime != null) UpdateControls(); }
    }

    private async void ChooseLibrary_Click(object sender, RoutedEventArgs e) {
        if (_lifetime == null || _picking || _viewModel.IsBusy) return;
        var token = _lifetime.Token;
        _picking = true; UpdateControls();
        WallpaperLoopAddPicker? picker = null;
        ArcContentDialog? dialog = null;
        EventHandler? changed = null, completed = null;
        try {
            var index = AppServiceLocator.Services.GetRequiredService<IWallpaperIndexService>();
            await index.Initialized.Task.WaitAsync(token);
            var entries = await Task.Run(() => index.Query(0, int.MaxValue)
                .Where(item => (item.FType is FileType.FImage or FileType.FGif) && LockScreenImageFormats.IsSupported(item.FileName)).ToArray(), token);
            var query = await Task.Run(() => new WallpaperLoopQuery(entries, uid => index.GetOrganization(uid).Favorite), token);
            token.ThrowIfCancellationRequested();
            picker = new WallpaperLoopAddPicker(query, new WallpaperLoopGroup(), singleSelection: true) {
                Width = Math.Min(640, Math.Max(240, XamlRoot.Size.Width - 120)),
                Height = Math.Min(440, Math.Max(180, XamlRoot.Size.Height - 230)),
            };
            dialog = new ArcContentDialog {
                XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Content = picker,
                Title = LanguageUtil.GetI18n("LockScreen_Choose"),
                PrimaryButtonText = LanguageUtil.GetI18n("Text_Confirm"),
                CloseButtonText = LanguageUtil.GetI18n("Text_Cancel"), IsPrimaryButtonEnabled = false,
            };
            _pickerDialog = dialog;
            changed = (_, _) => dialog.IsPrimaryButtonEnabled = picker.CanAdd;
            completed = (_, _) => dialog.Hide();
            picker.CanAddChanged += changed; picker.Completed += completed;
            dialog.PrimaryButtonClick += (_, _) => picker.Confirm();
            await dialog.ShowAsync();
            token.ThrowIfCancellationRequested();
            if (picker.Confirmed && picker.SelectedWallpaperUids.FirstOrDefault() is { } uid) {
                var entry = entries.First(item => item.Uid.Equals(uid, StringComparison.OrdinalIgnoreCase));
                var data = await WpBasicData.LoadAsync(entry.JsonPath).WaitAsync(token);
                token.ThrowIfCancellationRequested();
                if (data == null || data.FType is not (FileType.FImage or FileType.FGif)
                    || !uid.Equals(data.WallpaperUid, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The selected wallpaper is no longer available.");
                await LoadPreviewAsync(data.FilePath);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { ShowActionError(ex); }
        finally {
            if (picker != null) { picker.CanAddChanged -= changed; picker.Completed -= completed; picker.Dispose(); }
            if (dialog != null) dialog.Content = null;
            _pickerDialog = null;
            _picking = false;
            if (_lifetime != null) UpdateControls();
        }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e) {
        if (_lifetime == null || _picking || _previewLoad != null) return;
        var token = _lifetime.Token;
        try {
            // 图片已在选择时预览，成功后只更新基准与历史，不用系统回读覆盖已确认的预览
            if (await _viewModel.ApplyAsync(token) && !token.IsCancellationRequested) await LoadRecentAsync();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async void WindowsSettings_Click(object sender, RoutedEventArgs e) {
        if (_lifetime != null && !_picking) await _viewModel.OpenWindowsSettingsAsync();
    }

    private void ViewModel_Changed(object? sender, PropertyChangedEventArgs e) {
        if (_lifetime == null) return;
        if (e.PropertyName is nameof(LockScreenViewModel.IsBusy) or nameof(LockScreenViewModel.CanApply)
            or nameof(LockScreenViewModel.HasChanges)) UpdateControls();
        if (e.PropertyName == nameof(LockScreenViewModel.MessageKey)) UpdateNotice();
    }

    private void Language_Updated(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() => {
        if (_lifetime != null) UpdateNotice();
    });
    private void UpdateNotice() {
        Notice.Message = string.IsNullOrEmpty(_viewModel.MessageKey) ? string.Empty : LanguageUtil.GetI18n(_viewModel.MessageKey);
        Notice.Severity = _viewModel.IsError ? InfoBarSeverity.Error
            : _viewModel.MessageKey == "InfobarMsg_Success" ? InfoBarSeverity.Success : InfoBarSeverity.Informational;
        Notice.IsOpen = !string.IsNullOrEmpty(_viewModel.MessageKey);
        Notice.Visibility = Notice.IsOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Notice_Closed(InfoBar sender, InfoBarClosedEventArgs args) => Notice.Visibility = Visibility.Collapsed;

    private void UpdateControls() {
        bool enabled = _lifetime != null && !_picking && !_viewModel.IsBusy && _previewLoad == null;
        ChooseImage.IsEnabled = Refresh.IsEnabled = WindowsSettings.IsEnabled = enabled;
        Apply.IsEnabled = enabled && _viewModel.CanApply;
        UnsavedStatus.Visibility = _viewModel.HasChanges ? Visibility.Visible : Visibility.Collapsed;
        RecentImages.IsEnabled = enabled;
        PreviewLoading.IsActive = _lifetime != null && (_previewLoad != null || _viewModel.IsBusy || _picking);
        PreviewLoading.Visibility = PreviewLoading.IsActive ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowActionError(Exception exception) {
        _viewModel.ReportApplyError(exception);
    }

    private readonly LockScreenViewModel _viewModel;
    private readonly LockScreenRecentStore _recents;
    private CancellationTokenSource? _lifetime;
    private CancellationTokenSource? _previewLoad;
    private ArcContentDialog? _pickerDialog;
    private bool _picking;
}
