# Initial user configuration

[中文](README.zh-CN.md)

Files in this directory are complete initial user configuration files. Only `*.json` files are copied to the Core build/publish output under `UserDefaults/`; the same payload is included in EXE and MSIX packages.

EXE setup copies missing files into the application's user data directory. Before starting UI consumers, Core also copies missing files from its packaged `UserDefaults/` directory, covering MSIX, local builds and another Windows account using an installed EXE. The destination is `%LOCALAPPDATA%\VirtualPaper`, or the existing isolated data root during acceptance.

Core stages each missing file and publishes it without overwrite; copying failures do not expose a partial configuration. Existing files other than `wallpaper_loops.json` remain unchanged. For a valid wallpaper catalog, startup appends previously unseen default groups by stable ID, preserving existing group settings, wallpaper order and disabled items. Name collisions receive a numeric suffix within the 80-character limit. Empty group lists remain empty. Invalid or unsupported catalogs are retained and logged; they are never replaced with package defaults. Merged catalogs are published atomically.

`KnownDefaultGroupIds` records every default group already considered, including defaults intentionally excluded from an empty catalog. Normal group saves retain these IDs, so deleting a default group does not restore it on the next startup. A later package can add a new default group, but it does not rewrite existing groups or add wallpapers to them. Unknown JSON fields are retained through merging and normal saving. A missing entire file can still be restored on startup.

`wallpaper_loops.json` stores the schema version and all wallpaper groups. Its initial group references the stable UIDs in the built-in wallpaper collection. Group names are user data; the shipped name is editable. It contains no absolute media paths, so moving the wallpaper library does not rewrite the group configuration. The manager reads and saves only the user copy, never the package source.

Wallpaper groups contain only a name, wallpaper UIDs and disabled members. Display selection, layout and playback scheduling are owned by WallpaperControl and are not stored in a group.
