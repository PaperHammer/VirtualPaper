using System.Text.Json.Serialization;

namespace VirtualPaper.Common.Runtime.PlayerWeb {
    public enum WallpaperTransitionEffect { None, Fade, Slide, Zoom }
    public enum WallpaperTransitionEasing { EaseInOut, Linear, EaseIn, EaseOut }

    public sealed record WallpaperTransitionOptions {
        public const int DefaultDurationMs = 500;
        public const int MaximumDurationMs = 5000;

        [JsonPropertyName("effect")]
        public WallpaperTransitionEffect Effect { get; init; } = WallpaperTransitionEffect.Fade;

        [JsonPropertyName("durationMs")]
        public int DurationMs { get; init; } = DefaultDurationMs;

        [JsonPropertyName("easing")]
        public WallpaperTransitionEasing Easing { get; init; } = WallpaperTransitionEasing.EaseInOut;

        public WallpaperTransitionOptions Normalize() => this with {
            Effect = Enum.IsDefined(Effect) ? Effect : WallpaperTransitionEffect.Fade,
            DurationMs = Math.Clamp(DurationMs, 0, MaximumDurationMs),
            Easing = Enum.IsDefined(Easing) ? Easing : WallpaperTransitionEasing.EaseInOut,
        };
    }
}
