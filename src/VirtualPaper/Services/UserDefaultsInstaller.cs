using System.IO;
using System.Text.Json;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Runtime.WallpaperLoop;

namespace VirtualPaper.Services;

/// <summary>Deploy missing files and append supported defaults without replacing the user's groups.</summary>
internal static class UserDefaultsInstaller {
    internal static void Install(string sourceRoot, string destinationRoot) {
        if (!Directory.Exists(sourceRoot)) return;
        foreach (string source in Directory.EnumerateFiles(sourceRoot, "*.json")) {
            string destination = Path.Combine(destinationRoot, Path.GetFileName(source));
            if (!File.Exists(destination)) {
                Directory.CreateDirectory(destinationRoot);
                string staging = Path.Combine(destinationRoot, $".default-{Guid.NewGuid():N}.tmp");
                try {
                    File.Copy(source, staging, overwrite: false);
                    // Publication is atomic; another process's user configuration always wins.
                    try { File.Move(staging, destination, overwrite: false); }
                    catch (IOException) when (File.Exists(destination)) { }
                }
                finally { File.Delete(staging); }
            }
            if (!Path.GetFileName(source).Equals("wallpaper_loops.json", StringComparison.OrdinalIgnoreCase)) continue;
            try { _ = new WallpaperLoopStore(destination).MergeDefaults(source); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException) {
                ArcLog.GetLogger(typeof(UserDefaultsInstaller)).Warn($"Wallpaper group defaults were not merged; the user file was retained: {ex.Message}");
            }
        }
    }
}
