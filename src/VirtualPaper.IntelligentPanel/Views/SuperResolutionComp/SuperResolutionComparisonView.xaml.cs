using System;
using System.IO;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using VirtualPaper.Common;
using VirtualPaper.IntelligentPanel.Models;
using VirtualPaper.UIComponent.Utils;

namespace VirtualPaper.IntelligentPanel.Views.SuperResolutionComp;

public sealed partial class SuperResolutionComparisonView : UserControl {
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
        PreviewViewport.MaxHeight = video ? 660 : 480;
        Comparison.Width = Math.Min(video ? 1100 : 760, PreviewViewport.MaxHeight * ratio);
        Comparison.Height = Comparison.Width / ratio;
        if (video) Loaded += (_, _) => {
            PreviewViewport.MaxHeight = Math.Min(660, Math.Max(120, (XamlRoot?.Size.Height ?? 900) - 280));
            Comparison.Width = Math.Min(1100, PreviewViewport.MaxHeight * ratio);
            Comparison.Height = Comparison.Width / ratio;
        };
        // 覆盖层位于分割线左侧：原图在左，结果在右
        Comparison.BeforeImageSource = Image(task.ResultPreviewPath!, ratio < 1);
        Comparison.AfterImageSource = Image(task.SourcePreviewPath!, ratio < 1);
        VideoHint.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
    }

    private static BitmapImage Image(string path, bool portrait) {
        var image = new BitmapImage();
        // 按长边限制解码尺寸，避免高倍率大图在预览时占用过多内存
        if (portrait) image.DecodePixelHeight = 2048;
        else image.DecodePixelWidth = 2048;
        image.UriSource = new Uri(Path.GetFullPath(path));
        return image;
    }

    public void ClearImages() {
        Comparison.BeforeImageSource = null;
        Comparison.AfterImageSource = null;
    }
}
