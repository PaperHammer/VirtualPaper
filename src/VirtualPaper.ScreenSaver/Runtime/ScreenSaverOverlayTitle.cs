using System.IO;
using System.Text.Json;
using VirtualPaper.Common.Runtime.PlayerWeb;

namespace VirtualPaper.ScreenSaver.Runtime;

internal sealed class ScreenSaverOverlayTitle {
    public async Task<string> GetAsync(StartArgsWeb data, bool enabled, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (!enabled) { _data = null; _title = string.Empty; return string.Empty; }
        if (ReferenceEquals(_data, data)) return _title;
        string title = await ReadAsync(data, token);
        _title = title;
        _data = data;
        return title;
    }

    private static async Task<string> ReadAsync(StartArgsWeb data, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(data.WpBasicDataFilePath)) {
            try {
                await using var stream = new FileStream(data.WpBasicDataFilePath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                // 额外信息只读小型元数据；异常大文件直接使用文件名，不影响播放
                if (stream.Length <= 1024 * 1024) {
                    using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
                    if (document.RootElement.ValueKind == JsonValueKind.Object
                        && document.RootElement.TryGetProperty("Title", out var property) && property.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(property.GetString()))
                        return property.GetString()!.Trim().ReplaceLineEndings(" ");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) { }
        }
        token.ThrowIfCancellationRequested();
        return Path.GetFileName(data.FilePath) ?? string.Empty;
    }

    private StartArgsWeb? _data;
    private string _title = string.Empty;
}
