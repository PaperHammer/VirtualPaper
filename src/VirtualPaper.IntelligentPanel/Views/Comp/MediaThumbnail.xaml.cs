using System;
using System.IO;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.DI;
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.ML.SuperResolution.Video;
using Windows.Storage;
using Windows.Storage.Streams;

namespace VirtualPaper.IntelligentPanel.Views.Comp;

public sealed partial class MediaThumbnail : UserControl {
    public string? SourcePath {
        get => (string?)GetValue(SourcePathProperty);
        set => SetValue(SourcePathProperty, value);
    }
    public static readonly DependencyProperty SourcePathProperty = DependencyProperty.Register(
        nameof(SourcePath), typeof(string), typeof(MediaThumbnail), new PropertyMetadata(null, SourcePath_Changed));

    public MediaThumbnail() => InitializeComponent();

    private static void SourcePath_Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args) {
        var view = (MediaThumbnail)sender;
        if (view._isActive) view.LoadThumbnail();
    }

    private void Thumbnail_Loaded(object sender, RoutedEventArgs args) {
        _isActive = true;
        LoadThumbnail();
    }

    private void Thumbnail_Unloaded(object sender, RoutedEventArgs args) {
        _isActive = false;
        _loading?.Cancel();
        Thumbnail.Source = null;
        Placeholder.Visibility = Visibility.Visible;
    }

    private void LoadThumbnail() {
        _loading?.Cancel();
        Thumbnail.Source = null;
        Placeholder.Visibility = Visibility.Visible;
        if (string.IsNullOrWhiteSpace(SourcePath)) return;
        var loading = new CancellationTokenSource();
        _loading = loading;
        _ = LoadThumbnailAsync(SourcePath, loading);
    }

    private async Task LoadThumbnailAsync(string path, CancellationTokenSource loading) {
        var token = loading.Token;
        try {
            for (int attempt = 0; attempt < 2; attempt++) {
                try {
                    using IRandomAccessStream stream = await ReadThumbnailAsync(Path.GetFullPath(path), token);
                    token.ThrowIfCancellationRequested();
                    if (!_isActive || !ReferenceEquals(_loading, loading)) return;
                    var image = new BitmapImage { AutoPlay = false, DecodePixelWidth = 192 };
                    // 解码期间保持图像与控件绑定，完成后再隐藏占位图
                    Thumbnail.Source = image;
                    await image.SetSourceAsync(stream).AsTask(token);
                    // 虚拟化卸载或绑定到其他任务后，旧请求不能覆盖新的缩略图
                    if (!token.IsCancellationRequested && _isActive && ReferenceEquals(_loading, loading))
                        Placeholder.Visibility = Visibility.Collapsed;
                    return;
                }
                catch (Exception ex) when (attempt == 0 && !token.IsCancellationRequested
                    && ex is IOException or COMException or Win32Exception) {
                    // 忙碌时的读取／解码失败只重试一次，不长期保留失败任务或循环刷新
                    await Task.Delay(200, token);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) {
            if (!token.IsCancellationRequested) ArcLog.GetLogger<MediaThumbnail>().Warn($"Could not load task thumbnail: {path} | {ex.Message}");
        }
        finally {
            if (ReferenceEquals(_loading, loading)) _loading = null;
            loading.Dispose();
        }
    }

    private static async Task<IRandomAccessStream> ReadThumbnailAsync(string path, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (VideoEnhancementRules.IsSupportedInput(path)) {
            // 视频解码直接使用路径，在首次等待前取得服务，避免退出后再访问已释放的服务容器
            var service = AppServiceLocator.Services.GetRequiredService<IMediaEnhancementService>();
            byte[] bytes = await service.ReadVideoThumbnailAsync(path, token: token);
            // 让随机访问流持有内存流直到图像解码结束，避免写入器关闭后提前释放底层流
            return new MemoryStream(bytes, writable: false).AsRandomAccessStream();
        }
        var file = await StorageFile.GetFileFromPathAsync(path).AsTask(token);
        // 图片直接读取源文件，由 BitmapImage 限制解码尺寸，不依赖可能返回空结果的系统缩略图缓存
        return await file.OpenReadAsync().AsTask(token);
    }

    private CancellationTokenSource? _loading;
    private bool _isActive;
}
