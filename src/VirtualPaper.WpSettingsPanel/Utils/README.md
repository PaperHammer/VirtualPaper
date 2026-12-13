# Wallpaper library indexing, queries and imports

[English](README.md) | [简体中文](README.zh-CN.md)

## Data flow

```text
WallpaperLibraryDirectories → WallpaperIndexFile.RebuildIndexAsync
    Read wp_metadata_basic.json into lightweight WallpaperIndexEntry snapshots
    ↓
WallpaperIndexService.Query(offset, limit, FilterContext)
    Filter and sort the complete index; cache the current result snapshot
    ↓
LibraryContentsViewModel.LoadPageAsync
    Resolve full metadata only for the requested page
    ↓
_libraryWallpapers: Dictionary<UID, IWpBasicData> → LibraryWallpapers
    Reuse loaded objects by UID                       Visible collection
```

The index is rebuilt from the configured library roots at initialization. It is an in-memory metadata index, not a persistent catalog of external image folders. Full wallpaper objects are loaded on demand; filtering after initialization covers the complete index, including entries that have not been displayed yet.

## Index and query ownership

- `WallpaperIndexEntry` carries the UID, folder/JSON paths, creation time, title, description, author, tags, file type and thumbnail information. `DisplayName` falls back from title to file name to UID without changing saved metadata.
- `WallpaperIndexService` owns `_index.Items` and the case-insensitive `_uidToIndex` position map under its lock. `TryGetValue` exposes an index position for service lookup, not a position in the visible UI collection.
- `WallpaperLibraryQuery.Apply` implements the shared filtering and sorting rules. `Query(offset, limit, filter)` caches one result snapshot for the current filter and culture; later pages slice it. Metadata, organization and rebuild operations invalidate the relevant caches.
- `WallpaperIndexFile.RebuildIndexAsync` scans the immediate wallpaper directories under the configured roots in parallel. It loads metadata through `WpBasicData.LoadAsync` and skips unreadable or unavailable entries.

## Filtering and pagination

`FilterContext` combines these conditions:

| Field | Behavior |
| --- | --- |
| `TitleKeyword` | Case-insensitive substring search across title, description, author and original/personal tags |
| `ActiveTypes` | Accepted file types; null or an empty set accepts all types |
| `Tag` | Case-insensitive substring of an original or personal tag |
| `FavoritesOnly` | Include only user favorites |
| `SortOrder` | Newest, oldest, title or author; UID breaks ties consistently |

`IFilterable.ApplyFilter(string)` remains the keyword compatibility entry point. The settings ViewModel broadcasts the combined context to registered consumers through weak references.

The library normally loads 30 entries per page. `ReloadQueryAsync` serializes queries, debounces keyword/tag changes by 180 ms and discards superseded results. `LoadPageAsync` consumes index offsets even for invalid metadata and continues filling the page, so one missing file cannot trap pagination. Only the current query commits its offset and visible results. If a filter reload fails, the previous cards remain visible; the next load retries the requested filter before paging the old query.

For the same filter, a metadata refresh preserves the loaded range. A changed filter restarts the range and raises `QueryReset`. `ReplaceVisible` reconciles by UID and object identity, moving retained cards and replacing only changed objects. `_libraryWallpapers` is a UID dictionary: its entries and the visible collection do not have to share the metadata index's positions.

## Updates, favorites and personal tags

`UpdateLib` updates the UID cache and metadata index, then refreshes the query. Batch import uses `UpdateLibAsync` to publish each imported wallpaper while refreshing the list once. Deletion removes the UID from the cache, visible collection and index, then reloads the remaining query.

Favorites and personal tags live in `wallpaper_library.json` under the application data directory, separately from the wallpaper's original tags. `UpdateOrganizationAsync` serializes writes and updates memory only after the file write succeeds. An unreadable preferences file is reported instead of silently overwritten. Source and personal tags are combined for searching and display.

After metadata or personal tags are saved, `RefreshOpenInformation` updates the existing information models of open previews and details. Tags wrap without a character limit; the author row appears below them, with a localized label and semicolon-separated names.

## First Windows wallpaper import

`LibraryContents.Page_Loaded` initializes the library, then calls `ImportWindowsWallpapersAsync`. It runs only while the library is active with an available, idle loading surface. The sources are relative to the current Windows directory:

- `Web/Wallpaper`
- `Web/touchkeyboard`

Automatic import excludes `Web/Wallpaper/Spotlight` and its descendants, including directory aliases resolved into that subtree. Similarly named sibling directories and unrelated `Spotlight` directories remain eligible. Only still-image files recognized by the existing file-header checks are imported; folder metadata and other file types are ignored.

The operation uses the normal import scan, progress/cancel overlay, Core creation RPC, library refresh and result summary. Images are copied into the user library; the Windows folders are not added to the managed library roots or watched in the background. Manual import does not apply the automatic Spotlight exclusion.

`WindowsWallpapersImportAttempted` is saved through the existing settings RPC inside the loading operation, before scanning. Canceling, import failure, deleting imported items and later upgrades do not trigger a second automatic attempt. If saving the marker fails, the client rolls back its local marker and request guard. A configuration without the field is initially unattempted; if neither source directory exists, no attempt is recorded. Core preserves an existing true marker when an old client omits the optional field or submits a stale false value.

## Source entry points

- [Query and sorting rules](WallpaperLibraryQuery.cs), [index service](WallpaperIndexService.cs), [organization persistence](WallpaperIndexService.Organization.cs)
- [Filter contract](IFilterable.cs), [index snapshots](WallpaperIndexEntry.cs), [initial scan](WallpaperIndexFile.cs)
- [Library ViewModel](../ViewModels/LibraryContentsViewModel.cs), [library page](../Views/LibraryContents.xaml.cs)
- Regression coverage: `src/VirtualPaper.UI.Test/T_WpSettings/ImportScanTests.cs`, `LibraryContentsViewModelTests.cs`, and `src/VirtualPaper.Core.Test/T_Workflows/SettingsWorkflowTests.cs`
