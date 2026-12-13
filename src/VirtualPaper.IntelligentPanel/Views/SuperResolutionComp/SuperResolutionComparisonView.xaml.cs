using System;
using System.IO;
using System.Globalization;
using System.Threading;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Automation;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.IntelligentPanel.Services;
using VirtualPaper.IntelligentPanel.Models;
using VirtualPaper.UIComponent.Utils;

namespace VirtualPaper.IntelligentPanel.Views.SuperResolutionComp;

public sealed partial class SuperResolutionComparisonView : UserControl, IDisposable {
    public SuperResolutionComparisonView(SuperResolutionTaskItem task, bool video) {
        InitializeComponent();
        SourceMetadata.Text = $"{task.SourceResolution} · {task.SourceFileSize} · {task.SourceFileExt}";
        ResultMetadata.Text = $"{task.ResultResolution} · {task.ResultFileSize} · {task.ResultFileExt}";
        if (video && task.Data.SourceFrameRate is { } fps) {
            string format = LanguageUtil.GetI18n(Constants.I18n.Intelligent_Enhance_FrameRateValue);
            SourceMetadata.Text += " · " + string.Format(CultureInfo.CurrentCulture, format, fps);
            ResultMetadata.Text += " · " + string.Format(CultureInfo.CurrentCulture, format, task.Data.OutputFrameRate ?? fps);
        }
        double ratio = task.Data.Width > 0 && task.Data.Height > 0 ? (double)task.Data.Width / task.Data.Height : 16d / 9;
        // 图片和视频共用较大的预览尺寸，Viewbox 等比缩小，弹窗统一按窗口边界限制外框
        Comparison.Width = Math.Min(1100, PreviewViewport.MaxHeight * ratio);
        Comparison.Height = Comparison.Width / ratio;
        // 覆盖层位于分割线左侧：原素材在左，结果在右
        if (video) {
            _playback = new VideoComparisonPlayback();
            _sourceVideo = Video(_playback.SourcePlayer);
            _resultVideo = Video(_playback.ResultPlayer);
            Comparison.BeforeContent = _resultVideo;
            Comparison.AfterContent = _sourceVideo;
            VideoHint.Visibility = VideoControls.Visibility = Visibility.Visible;
            _playback.Changed += PlaybackChanged;
            LanguageUtil.LanguageUpdated += LanguageUpdated;
            Loaded += LoadVideo;
            Unloaded += OnUnloaded;
            _sourcePath = task.SourceFilePath!;
            _resultPath = task.ResultFilePath!;
            RefreshPlayback();
        }
        else {
            Comparison.BeforeImageSource = Image(task.ResultFilePath!, ratio < 1);
            Comparison.AfterImageSource = Image(task.SourceFilePath!, ratio < 1);
        }
    }

    private static MediaPlayerElement Video(Windows.Media.Playback.MediaPlayer player) {
        var element = new MediaPlayerElement {
            AreTransportControlsEnabled = false, IsHitTestVisible = false, Stretch = Stretch.Uniform
        };
        element.SetMediaPlayer(player);
        return element;
    }

    private async void LoadVideo(object sender, RoutedEventArgs args) {
        Loaded -= LoadVideo;
        try { await _playback!.OpenAsync(_sourcePath!, _resultPath!); }
        catch (OperationCanceledException) when (_disposed) { return; }
        catch (ObjectDisposedException) when (_disposed) { return; }
        catch (Exception ex) {
            ArcLog.GetLogger<SuperResolutionComparisonView>().Error(ex);
            if (!_disposed) PlaybackError.IsOpen = true;
        }
        if (!_disposed) RefreshPlayback();
    }

    // 系统媒体事件可从后台线程到达，合并尚未处理的刷新，避免进度事件堆积
    private void PlaybackChanged(object? sender, EventArgs args) {
        if (Interlocked.Exchange(ref _refreshPending, 1) != 0) return;
        if (!DispatcherQueue.TryEnqueue(() => {
            Interlocked.Exchange(ref _refreshPending, 0);
            if (!_disposed) RefreshPlayback();
        })) Interlocked.Exchange(ref _refreshPending, 0);
    }

    private void LanguageUpdated(object? sender, EventArgs args) => PlaybackChanged(sender, args);

    private void RefreshPlayback() {
        if (_playback == null) return;
        PlayPauseButton.IsEnabled = PlaybackPosition.IsEnabled = ResultAudio.IsEnabled = _playback.IsReady && _playback.Error == null && !PlaybackError.IsOpen;
        PlaybackError.IsOpen |= _playback.Error != null;
        bool playing = _playback.IsPlaying;
        PlayPauseIcon.Glyph = playing ? "\uE769" : "\uE768";
        string label = LanguageUtil.GetI18n(playing ? Constants.I18n.Intelligent_Enhance_Pause : Constants.I18n.Intelligent_Enhance_Play);
        ToolTipService.SetToolTip(PlayPauseButton, label);
        AutomationProperties.SetName(PlayPauseButton, label);
        _updatingPosition = true;
        try {
            PlaybackPosition.Maximum = Math.Max(0.1, _playback.Duration.TotalSeconds);
            PlaybackPosition.Value = _playback.Position.TotalSeconds;
        }
        finally { _updatingPosition = false; }
        PlaybackTime.Text = $"{FormatTime(_playback.Position)} / {FormatTime(_playback.Duration)}";
    }

    private static string FormatTime(TimeSpan time) => time.TotalHours >= 1
        ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);

    private void PlayPause_Click(object sender, RoutedEventArgs args) => _playback?.TogglePlayback();
    private void ResultAudio_Click(object sender, RoutedEventArgs args) => _playback?.SetResultAudio(ResultAudio.IsChecked == true);
    private void PlaybackPosition_ValueChanged(object sender, RangeBaseValueChangedEventArgs args) {
        if (!_updatingPosition) _playback?.Seek(TimeSpan.FromSeconds(args.NewValue));
    }
    private void OnUnloaded(object sender, RoutedEventArgs args) => Dispose();

    private static BitmapImage Image(string path, bool portrait) {
        var image = new BitmapImage();
        // 按长边限制解码尺寸，避免高倍率大图在预览时占用过多内存
        if (portrait) image.DecodePixelHeight = 2048;
        else image.DecodePixelWidth = 2048;
        image.UriSource = new Uri(Path.GetFullPath(path));
        return image;
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        Loaded -= LoadVideo;
        Unloaded -= OnUnloaded;
        LanguageUtil.LanguageUpdated -= LanguageUpdated;
        if (_playback != null) _playback.Changed -= PlaybackChanged;
        // 先解除 XAML 对播放器的持有，再释放原生媒体对象及文件句柄
        _sourceVideo?.SetMediaPlayer(null);
        _resultVideo?.SetMediaPlayer(null);
        _playback?.Dispose();
        Comparison.BeforeContent = Comparison.AfterContent = null;
        Comparison.BeforeImageSource = null;
        Comparison.AfterImageSource = null;
    }
    private readonly VideoComparisonPlayback? _playback;
    private readonly MediaPlayerElement? _sourceVideo, _resultVideo;
    private readonly string? _sourcePath, _resultPath;
    private bool _disposed, _updatingPosition;
    private int _refreshPending;
}
