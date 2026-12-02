using CommandLine;
using System.IO;
using System.Text.Json;
using VirtualPaper.Common.Runtime.PlayerWeb;

namespace VirtualPaper.ScreenSaver {
    public class StartArgs {
        [Option("file-path",
            Required = true,
            HelpText = "The target-file to load.")]
        public string FilePath { get; set; } = string.Empty;

        [Option("wallpaper-type",
            Required = true,
            Default = null,
            HelpText = "The wallaper type.")]
        public string WallpaperType { get; set; } = string.Empty;

        [Option("effect",
            Required = true,
            Default = "none",
            HelpText = "The dynamic effect.")]
        public string DynamicEffect { get; set; } = string.Empty;

        [Option("startup-data", HelpText = "Wallpaper metadata and playback options.")]
        public string? StartupData { get; set; }

        [Option("displays", HelpText = "Connected displays and screen saver display options.")]
        public string? Displays { get; set; }

        [Option("preview", HelpText = "Run without screen saver activation or locking.")]
        public bool IsPreview { get; set; }

        [Option("keep-on-load-failure", HelpText = "Allow the playback mode to try another wallpaper.")]
        public bool KeepOnLoadFailure { get; set; }

        public StartArgsWeb GetPlaybackData() {
            var data = string.IsNullOrWhiteSpace(StartupData)
                ? new StartArgsWeb { FilePath = FilePath, RuntimeType = WallpaperType }
                : JsonSerializer.Deserialize(StartupData, StartArgsWebContext.Default.StartArgsWeb)
                    ?? throw new InvalidDataException("Screen saver startup data is empty.");
            data.IsPreview |= IsPreview;
            return data;
        }
    }
}
