namespace VirtualPaper.Common.Utils.Files;

/// <summary>素材标签与个人标签共用拆分、去重和显示排序，不截断标签内容</summary>
public static class WallpaperTags {
    public static string[] Normalize(IEnumerable<string> values) => values
        .SelectMany(value => (value ?? "").Split([';', ',', '；', '，', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        .Select(value => value.Trim()).Where(value => value.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase).ToArray();
}
