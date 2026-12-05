using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using VirtualPaper.Common.Logging;
using VirtualPaper.ML.SuperResolution.Video;
using Windows.Storage;
using Windows.Storage.FileProperties;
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
        if (view.IsLoaded) view.LoadThumbnail();
    }

    private void Thumbnail_Loaded(object sender, RoutedEventArgs args) => LoadThumbnail();

    private void Thumbnail_Unloaded(object sender, RoutedEventArgs args) {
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
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask(token);
            using IRandomAccessStream stream = await ReadThumbnailAsync(file, token);
            var image = new BitmapImage { AutoPlay = false };
            await image.SetSourceAsync(stream).AsTask(token);
            // 虚拟化卸载或绑定到其他任务后，旧请求不能覆盖新的缩略图
            if (!token.IsCancellationRequested && IsLoaded) {
                Thumbnail.Source = image;
                Placeholder.Visibility = Visibility.Collapsed;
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

    private static async Task<IRandomAccessStream> ReadThumbnailAsync(StorageFile file, CancellationToken token) {
        if (VideoSuperResolution.IsSupportedInput(file.Path)) {
            byte[] bytes = await VideoSuperResolution.ReadThumbnailAsync(file.Path, token: token);
            var stream = new InMemoryRandomAccessStream();
            try {
                using (var writer = new DataWriter(stream.GetOutputStreamAt(0))) {
                    writer.WriteBytes(bytes);
                    await writer.StoreAsync().AsTask(token);
                }
                stream.Seek(0);
                return stream;
            }
            catch { stream.Dispose(); throw; }
        }
        return await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 192, ThumbnailOptions.ResizeThumbnail).AsTask(token);
    }

    private CancellationTokenSource? _loading;
}
