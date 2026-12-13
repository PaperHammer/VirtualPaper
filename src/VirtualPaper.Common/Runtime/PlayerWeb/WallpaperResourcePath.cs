using System.Security.Cryptography;
using System.Text;
using VirtualPaper.Common.Utils.Files;

namespace VirtualPaper.Common.Runtime.PlayerWeb;

public readonly record struct WallpaperResourcePath(string Root, string HostName, string Url) {
    public static WallpaperResourcePath Create(string libraryRoot, string filePath) {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot));
        string relative = FileUtil.GetContainedRelativePath(root, filePath, nameof(filePath));
        string host = GetHostName(root);
        string path = string.Join('/', relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]).Select(Uri.EscapeDataString));
        return new(root, host, $"https://{host}/{path}");
    }

    // 每个库使用独立域名，切换库时旧页面的相对资源仍可继续加载
    public static string GetHostName(string libraryRoot) {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot));
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..16];
        return $"wallpaper-{hash}.localhost";
    }
}
