using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media.Imaging;

namespace VirtualPaper.WpSettingsPanel.Utils;

// Decode thumbnail-sized images for realized library cards and picker rows.
public sealed partial class WallpaperSourceThumbnailConverter : IValueConverter {
    public int DecodePixelWidth { get; set; } = 144;

    public object? Convert(object value, Type targetType, object parameter, string language) {
        bool isStatic = parameter is string mode && mode == "Static";
        if (value is not string path || !Uri.TryCreate(path, UriKind.Absolute, out var uri))
            return isStatic ? CreatePlaceholder() : null;
        return new BitmapImage { DecodePixelWidth = DecodePixelWidth, AutoPlay = !isStatic, UriSource = uri };
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();

    public static bool GetTrackTheme(DependencyObject obj) => (bool)obj.GetValue(TrackThemeProperty);
    public static void SetTrackTheme(DependencyObject obj, bool value) => obj.SetValue(TrackThemeProperty, value);

    public static readonly DependencyProperty TrackThemeProperty = DependencyProperty.RegisterAttached(
        "TrackTheme", typeof(bool), typeof(WallpaperSourceThumbnailConverter), new PropertyMetadata(false, OnTrackThemeChanged));

    private static void OnTrackThemeChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) {
        if (sender is not Image image) return;
        if (args.OldValue is true) {
            image.ActualThemeChanged -= OnActualThemeChanged;
            image.UnregisterPropertyChangedCallback(Image.SourceProperty, (long)image.GetValue(SourceChangedTokenProperty));
            image.ClearValue(SourceChangedTokenProperty);
        }
        if (args.NewValue is true) {
            image.ActualThemeChanged += OnActualThemeChanged;
            // Recycled rows can acquire a placeholder after their first load.
            image.SetValue(SourceChangedTokenProperty, image.RegisterPropertyChangedCallback(Image.SourceProperty, OnSourceChanged));
            UpdatePlaceholderTheme(image);
        }
    }

    private static void OnSourceChanged(DependencyObject sender, DependencyProperty property) => UpdatePlaceholderTheme((Image)sender);
    private static void OnActualThemeChanged(FrameworkElement sender, object args) => UpdatePlaceholderTheme((Image)sender);

    private static void UpdatePlaceholderTheme(Image image) {
        if (!IsPlaceholder(image)) return;
        string uri = GetPlaceholderUri(image.ActualTheme);
        if (((SvgImageSource)image.Source).UriSource.AbsoluteUri != uri)
            image.Source = CreatePlaceholder(image.ActualTheme);
    }

    internal static void ShowPlaceholder(Image image) {
        // The placeholder must not retry itself if its packaged resource fails to load.
        if (!IsPlaceholder(image)) image.Source = CreatePlaceholder(image.ActualTheme);
    }

    private static bool IsPlaceholder(Image image) => image.Source is SvgImageSource { UriSource: { } uri }
        && (uri.AbsoluteUri == PlaceholderLightUri || uri.AbsoluteUri == PlaceholderDarkUri);

    private static SvgImageSource CreatePlaceholder(ElementTheme theme = ElementTheme.Light) => new(new Uri(GetPlaceholderUri(theme)));
    private static string GetPlaceholderUri(ElementTheme theme) => theme == ElementTheme.Dark ? PlaceholderDarkUri : PlaceholderLightUri;

    private static readonly DependencyProperty SourceChangedTokenProperty = DependencyProperty.RegisterAttached(
        "SourceChangedToken", typeof(long), typeof(WallpaperSourceThumbnailConverter), new PropertyMetadata(0L));
    private const string PlaceholderLightUri = "ms-appx:///VirtualPaper.WpSettingsPanel/Assets/WallpaperThumbnailPlaceholderLight.svg";
    private const string PlaceholderDarkUri = "ms-appx:///VirtualPaper.WpSettingsPanel/Assets/WallpaperThumbnailPlaceholderDark.svg";
}
