using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using VirtualPaper.Common;
using VirtualPaper.Common.Logging;
using VirtualPaper.Common.Utils.Storage;

namespace VirtualPaper.WpSettingsPanel.Utils;

public sealed record LockScreenRecentImage(string FileName, string Name, string SourceKey) {
    [JsonIgnore]
    public string Path { get; init; } = string.Empty;
}

[JsonSerializable(typeof(List<LockScreenRecentImage>))]
internal partial class LockScreenRecentContext : JsonSerializerContext { }

// 仅保存由应用成功设置过的图片，不采集系统聚焦图片，也不备份 Windows 的背景来源或模式
public sealed class LockScreenRecentStore {
    public LockScreenRecentStore() : this(System.IO.Path.Combine(Constants.CommonPaths.AppDataDir, "LockScreen")) { }
    internal LockScreenRecentStore(string directory) {
        _directory = System.IO.Path.GetFullPath(directory);
        _indexPath = System.IO.Path.Combine(_directory, "recent.json");
    }

    public async Task<IReadOnlyList<LockScreenRecentImage>> ReadAsync(CancellationToken token = default) {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try { return await ReadUnsafeAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async Task RememberAsync(string path) {
        // 与本页可选择的图片格式一致，旧入口的其他系统可读格式不写入此列表
        if (!LockScreenImageFormats.IsSupported(path)) return;
        await _gate.WaitAsync().ConfigureAwait(false);
        string? copiedPath = null;
        try {
            var items = await ReadUnsafeAsync().ConfigureAwait(false);
            string source = System.IO.Path.GetFullPath(path);
            var selected = items.FirstOrDefault(item => source.Equals(item.Path, StringComparison.OrdinalIgnoreCase));
            if (selected != null && ReferenceEquals(selected, items.FirstOrDefault())) return;
            if (selected == null) {
                // 只对路径生成去重标识，不读取图片内容计算哈希，也不把原始绝对路径写入配置
                string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.ToUpperInvariant())));
                string name = System.IO.Path.GetFileName(source);
                string fileName = Guid.NewGuid().ToString("N") + System.IO.Path.GetExtension(source).ToLowerInvariant();
                copiedPath = System.IO.Path.Combine(_directory, fileName);
                Directory.CreateDirectory(_directory);
                // 独立副本保证原素材移动后仍可再次应用，源文件只读且始终不修改
                await using (var input = File.OpenRead(source))
                await using (var output = new FileStream(copiedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
                    await input.CopyToAsync(output).ConfigureAwait(false);
                selected = new(fileName, name, key) { Path = copiedPath };
            }
            var updated = items.Where(item => item.SourceKey != selected.SourceKey).Prepend(selected).Take(Limit).ToList();
            await JsonSaver.SaveAsync(_indexPath, updated, LockScreenRecentContext.Default).ConfigureAwait(false);
            copiedPath = null;
            // 索引提交后只回收本次淘汰的自有副本，绝不删除原素材或配置里的任意路径
            foreach (var removed in items.Where(item => !updated.Any(current => current.FileName == item.FileName))) {
                try { File.Delete(removed.Path); }
                catch (Exception ex) { ArcLog.GetLogger<LockScreenRecentStore>().Warn(ex.Message); }
            }
        }
        finally {
            try { if (copiedPath != null) File.Delete(copiedPath); }
            finally { _gate.Release(); }
        }
    }

    private async Task<List<LockScreenRecentImage>> ReadUnsafeAsync() {
        if (!File.Exists(_indexPath)) return [];
        try {
            if (new FileInfo(_indexPath).Length > 64 * 1024) throw new InvalidDataException("Lock screen history is too large.");
            var items = await JsonSaver.LoadAsync<List<LockScreenRecentImage>>(_indexPath, LockScreenRecentContext.Default).ConfigureAwait(false);
            return (items ?? []).Where(item => item != null && IsOwnedFileName(item.FileName)
                    && !string.IsNullOrWhiteSpace(item.Name) && !string.IsNullOrEmpty(item.SourceKey))
                .Select(item => item with { Path = System.IO.Path.Combine(_directory, item.FileName) })
                .Where(item => File.Exists(item.Path)).DistinctBy(item => item.SourceKey).Take(Limit).ToList();
        }
        catch (Exception ex) {
            ArcLog.GetLogger<LockScreenRecentStore>().Warn($"Lock screen history is unavailable: {ex.Message}");
            return [];
        }
    }

    private static bool IsOwnedFileName(string? name) => !string.IsNullOrEmpty(name)
        && name == System.IO.Path.GetFileName(name)
        && LockScreenImageFormats.IsSupported(name)
        && Guid.TryParseExact(System.IO.Path.GetFileNameWithoutExtension(name), "N", out _);

    internal const int Limit = 5;
    private readonly string _directory;
    private readonly string _indexPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
}
