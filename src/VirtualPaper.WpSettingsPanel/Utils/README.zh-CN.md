# 壁纸库索引、查询与导入

[English](README.md) | [简体中文](README.zh-CN.md)

## 数据流

```text
WallpaperLibraryDirectories → WallpaperIndexFile.RebuildIndexAsync
    将 wp_metadata_basic.json 读取为轻量 WallpaperIndexEntry 快照
    ↓
WallpaperIndexService.Query(offset, limit, FilterContext)
    对完整索引筛选、排序，缓存当前查询结果快照
    ↓
LibraryContentsViewModel.LoadPageAsync
    仅为请求的当前页读取完整元数据
    ↓
_libraryWallpapers: Dictionary<UID, IWpBasicData> → LibraryWallpapers
    按 UID 复用已加载对象                             界面可见集合
```

初始化时从配置的库根目录重建内存元数据索引；它不是外部图片目录的持久化扫描清单。完整壁纸对象按需加载；初始化后的筛选覆盖完整索引，包括尚未显示的条目。

## 索引与查询职责

- `WallpaperIndexEntry` 保存 UID、目录／JSON 路径、创建时间、标题、描述、作者、标签、文件类型和缩略图信息。`DisplayName` 按标题、文件名、UID 顺序兜底，不修改保存的元数据。
- `WallpaperIndexService` 在锁内维护 `_index.Items` 和忽略大小写的 `_uidToIndex` 位置映射。`TryGetValue` 返回服务索引位置，不代表界面可见集合中的下标。
- `WallpaperLibraryQuery.Apply` 集中实现筛选和排序。`Query(offset, limit, filter)` 为当前筛选及文化缓存一份结果快照，后续分页直接切片；元数据、个人配置和索引重建会使相关缓存失效。
- `WallpaperIndexFile.RebuildIndexAsync` 并行扫描配置根目录下的直接壁纸子目录，通过 `WpBasicData.LoadAsync` 加载元数据，跳过无法读取或不可用的条目。

## 筛选与分页

`FilterContext` 组合以下条件：

| 字段 | 行为 |
| --- | --- |
| `TitleKeyword` | 在标题、描述、作者、原始／个人标签中匹配忽略大小写的子串 |
| `ActiveTypes` | 接受的文件类型；null 或空集合表示全部 |
| `Tag` | 匹配原始或个人标签中忽略大小写的子串 |
| `FavoritesOnly` | 仅显示用户收藏 |
| `SortOrder` | 最新、最旧、标题或作者；相同排序值用 UID 稳定排序 |

`IFilterable.ApplyFilter(string)` 保留为关键词兼容入口。设置 ViewModel 通过弱引用向已注册消费者广播组合条件。

壁纸库通常每页加载 30 项。`ReloadQueryAsync` 串行执行查询，对关键词／标签变化做 180 ms 防抖，并丢弃被后续输入替代的结果。`LoadPageAsync` 遇到无效元数据也会消耗对应索引偏移并继续补齐页面，避免分页卡在同一缺失文件上；只有当前查询能提交偏移及可见结果。筛选重载失败时保留旧卡片，下次加载先重试新筛选，再继续分页。

筛选条件未变时，元数据刷新保留已加载范围；条件改变则从头加载并触发 `QueryReset`。`ReplaceVisible` 按 UID 和对象引用协调集合，移动保留的卡片，只替换变化的对象。`_libraryWallpapers` 是 UID 字典，无需与元数据索引或可见集合保持相同下标。

## 更新、收藏与个人标签

`UpdateLib` 更新 UID 缓存和元数据索引，再刷新查询。批量导入使用 `UpdateLibAsync` 逐项发布导入通知，列表只刷新一次。删除时从缓存、可见集合和索引移除 UID，然后重载剩余查询。

收藏与个人标签保存在应用数据目录的 `wallpaper_library.json` 中，与壁纸原始标签分离。`UpdateOrganizationAsync` 串行写入，成功落盘后才更新内存；无法读取的个人配置会报错，不会被静默覆盖。搜索和显示组合使用原始标签与个人标签。

元数据或个人标签保存成功后，`RefreshOpenInformation` 更新已打开的预览和详情所持有的信息模型。标签完整换行、不限制字数；作者行位于标签下方，使用本地化前缀，多个姓名以分号分隔。

## 首次导入 Windows 壁纸

`LibraryContents.Page_Loaded` 初始化壁纸库后调用 `ImportWindowsWallpapersAsync`。仅在库页面处于活动状态、加载控件有效且空闲时执行。来源相对于当前 Windows 目录：

- `Web/Wallpaper`
- `Web/touchkeyboard`

自动导入排除 `Web/Wallpaper/Spotlight` 及其子树，也检查解析后的目录别名。类似名称的兄弟目录和其他位置的同名 `Spotlight` 目录不受影响。只导入通过既有文件头检查识别的静态图片，忽略目录元数据和其他类型。

整个操作复用正常导入的扫描、进度／取消遮罩、Core 创建 RPC、库刷新及结果汇总。系统图片复制到用户库；Windows 目录不会加入受管理的库根目录，也不在后台持续监听。手动导入不应用自动导入专用的 Spotlight 排除规则。

`WindowsWallpapersImportAttempted` 在加载流程内、扫描之前通过既有配置 RPC 保存。取消、导入失败、删除导入项及后续升级都不会再次自动触发。标记保存失败时，客户端回退本地标记和本次请求保护。缺少字段的配置初始视为未尝试；两个来源目录都不存在时不记录尝试。旧客户端省略可选字段或回传过时的 false 时，Core 保留已有 true 标记。

## 源码入口

- [查询与排序](WallpaperLibraryQuery.cs)、[索引服务](WallpaperIndexService.cs)、[个人配置持久化](WallpaperIndexService.Organization.cs)
- [筛选契约](IFilterable.cs)、[索引快照](WallpaperIndexEntry.cs)、[初次扫描](WallpaperIndexFile.cs)
- [库 ViewModel](../ViewModels/LibraryContentsViewModel.cs)、[库页面](../Views/LibraryContents.xaml.cs)
- 回归覆盖：`src/VirtualPaper.UI.Test/T_WpSettings/ImportScanTests.cs`、`LibraryContentsViewModelTests.cs` 和 `src/VirtualPaper.Core.Test/T_Workflows/SettingsWorkflowTests.cs`
