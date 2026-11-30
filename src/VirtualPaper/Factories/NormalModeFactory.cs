using System.IO;
using System.Text.Json;
using VirtualPaper.Common;
using VirtualPaper.Cores.WpControl.PlayModes;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Utils;
using static VirtualPaper.Common.Errors;

namespace VirtualPaper.Factories {
    public sealed class NormalModeFactory : IWallpaperPlayModeFactory<WallpaperPlayRequest>, IWallpaperPlayModeRestorer {
        public Task<IWallpaperPlayMode> CreateAsync(WallpaperPlayRequest request, CancellationToken token = default) {
            token.ThrowIfCancellationRequested();
            return Task.FromResult<IWallpaperPlayMode>(new NormalMode(request.Data, request.IsFromPreview));
        }

        public Task<IWallpaperPlayMode> RestoreAsync(JsonElement parameters, WallpaperModeRestoreContext target, CancellationToken token = default) {
            token.ThrowIfCancellationRequested();
            var layout = parameters.Deserialize(WallpaperLayoutContext.Default.WallpaperLayout)
                ?? throw new InvalidDataException("Wallpaper layout is empty.");
            var data = GetRestoredPlayerData(layout, target, token)
                ?? throw new WallpaperNotFoundException("Wallpaper metadata is unavailable.");
            return CreateAsync(new(data), token);
        }

        private static IWpPlayerData? GetRestoredPlayerData(IWallpaperLayout layout, WallpaperModeRestoreContext target, CancellationToken token) {
            var metadata = WallpaperUtil.GetWallpaperByFolder(layout.FolderPath, layout.MonitorContent, layout.RType);
            // Older shared-layout records could name Duplicate/Expand while their runtime remained under the primary display.
            if (!metadata.RuntimeData.IsAvailable() && layout.MonitorContent != target.MonitorContent)
                metadata = WallpaperUtil.GetWallpaperByFolder(layout.FolderPath, target.MonitorContent, layout.RType);
            token.ThrowIfCancellationRequested();
            if (!metadata.IsAvailable()) return null;

            string content = target.Arrangement == WallpaperArrangement.Per ? target.MonitorContent : target.Arrangement.ToString();
            var runtime = metadata.RuntimeData;
            if (runtime.MonitorContent != content) {
                string folder = Path.Combine(metadata.BasicData.FolderPath, content, runtime.RType.ToString());
                string path = Path.Combine(folder, Constants.Field.WpRuntimeDataFileName);
                if (File.Exists(path)) runtime = WpRuntimeData.Load(path);
                else {
                    runtime = runtime.Clone();
                    runtime.FolderPath = metadata.BasicData.FolderPath;
                    runtime.MonitorContent = content;
                    Directory.CreateDirectory(folder);
                    runtime.WpEffectFilePathUsing = CopyRuntimeEffect(runtime.WpEffectFilePathUsing, folder, Constants.Field.WpEffectFilePathUsing);
                    runtime.WpEffectFilePathTemporary = CopyRuntimeEffect(runtime.WpEffectFilePathTemporary, folder, Constants.Field.WpEffectFilePathTemporary);
                    runtime.Save();
                }
            }
            token.ThrowIfCancellationRequested();
            if (!runtime.IsAvailable()) return null;
            metadata.RuntimeData = runtime;
            return metadata.GetPlayerData();
        }

        private static string CopyRuntimeEffect(string source, string folder, string fileName) {
            if (string.IsNullOrEmpty(source)) return source;
            string target = Path.Combine(folder, fileName);
            if (!File.Exists(target)) File.Copy(source, target);
            return target;
        }
    }
}
