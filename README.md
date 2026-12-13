# MyDiskScanner

A disk space analyzer for Windows, in the spirit of WinDirStat, but modern, fast and dark-themed.

![MyDiskScanner main window: folder tree, extension statistics and cushion treemap](images/main-window.png)

## Download

**[Latest release](https://github.com/TiBdotNet/Mydiskscanner/releases/latest)** for Windows 10 and 11.

| File | Type | For |
|---|---|---|
| `MyDiskScanner-<version>-x64-setup.exe` | Installer | Most PCs (Intel / AMD) |
| `MyDiskScanner-<version>-arm64-setup.exe` | Installer | ARM PCs (Snapdragon, Surface Pro X…) |
| `MyDiskScanner-<version>-win-x64.zip` | Portable | Most PCs (Intel / AMD) |
| `MyDiskScanner-<version>-win-arm64.zip` | Portable | ARM PCs |

You don't need .NET installed, whichever version you pick.

**Installer**: run the `setup.exe` and follow the wizard. It:
- installs the app for your account only, without administrator rights, or for all users if you choose;
- adds a Start menu shortcut, and a desktop shortcut if you ask for one;
- adds "Scan with MyDiskScanner" to the right-click menu of folders and drives (optional).

To update, just run the new installer. To uninstall: Settings → Apps.

**Portable**: unzip the archive and run `MyDiskScanner.exe`. Nothing is installed.

On first launch, Windows SmartScreen may show "Windows protected your PC", because the files are not signed. Click "More info", then "Run anyway". The release's `SHA256SUMS.txt` file lets you verify the download:

```powershell
Get-FileHash .\MyDiskScanner-1.2.0-win-x64.zip -Algorithm SHA256
```

## Screenshots

**Drive picker**: pick one drive, several, or all of them, or any folder.

![Drive picker with used and free space for each drive](images/drive-picker.png)

**Clean up**: find what can be deleted to free up space, grouped by category and confidence level.

![Clean up window listing application caches, package manager caches, temporary files and more](images/cleanup.png)

## Features

- **Drive picker**: cards showing used/free space. Select one drive, several or all of them ("All drives", Ctrl+A), or any folder. Double-click a card to scan that drive alone. Multiple drives are scanned in parallel, one thread per disk, and grouped under a common root.
- **Free space**: the "Free space" toolbar button (F6) adds a `<Free space>` tile to each scanned drive, in the tree and the treemap, so you can see how much room is left next to what is used. The choice is remembered.
- **Treemap hover**: the item under the mouse is highlighted and its parent folder gets a dashed outline. After a short pause (0.55 s), a tooltip shows the name, size, share of the total, date and path.
- **Treemap zoom**: double-click a folder. A "Go up / Whole map" bar then appears at the top left of the map (shortcuts: Backspace and Esc).
- **Scan progress** in %, with an estimate of the time remaining.
- **Size on disk and logical size, kept separate**: two columns, plus an "On disk / Logical" toggle that picks the measure used by the map, percentages, sorting and extensions. The choice is remembered, and the default is size on disk. Both sizes come from the same system call (`FILE_FULL_DIR_INFO`: `EndOfFile` and `AllocationSize`). For compressed, sparse or CompactOS files, the app also asks for the exact value (`GetCompressedFileSize`). A logical size much larger than the actual usage is shown in orange.
- **Fast, parallel scanning**: `FileSystemEnumerable` (large buffers, no `FileInfo` allocations), multi-threaded traversal. Can be cancelled at any time (Esc); partial results stay on screen.
- **Virtualized tree**: only visible rows exist on screen. A folder with 250,000 files opens in about 0.2 s, and scrolling stays at about 10 ms per frame.
- **Cushion treemap** (squarified + cushion shading), computed off the UI thread. Its cost depends on the number of pixels, not the number of files.
- **Search by name** (Ctrl+F): finds files and folders in the scan results as you type, without reading the disk again. Several words must all match; `*` and `?` are wildcards (`*.iso`). Results are sorted by size with their total, and the map dims everything else.
- **Per-extension statistics** using the map's colors. Click an extension to highlight it in the map.
- **Actions** (right-click): open, show in Explorer, copy path, PowerShell here, refresh a folder, zoom the map, send to Recycle Bin, delete permanently.
- **Clean up** ("Clean up" button, Ctrl+L): a dedicated window lists what can be deleted to free up space, grouped by category with a confidence level:
  - *Safe* (checked by default): temporary files, browser and application caches (DirectX/NVIDIA/AMD shaders, Teams, Discord, VS Code…), Windows Update, memory dumps and error reports, Recycle Bin, NuGet/npm/Yarn/pip/Gradle/Cargo caches.
  - *To review*: `node_modules`, `bin`/`obj`, `target`, `.vs` next to a project file, old downloads (> 3 months), large log files (> 50 MB), large files not modified for over a year (> 1 GB), Windows.old.
  - *Tip*: `hiberfil.sys` (`powercfg /h off`).

  Suggestions come from the tree that was already scanned (no disk re-read, a few tens of ms for 2.5 million files). Caches are emptied but their folder is kept; files in use are skipped; junctions and symbolic links are removed without ever touching their target. After cleaning, the tree, map and extensions are updated.
- **23 languages, one click away** (globe button): English, French, Spanish, Portuguese, Italian, German, Dutch, Swedish, Norwegian, Danish, Finnish, Polish, Czech, Hungarian, Romanian, Greek, Turkish, Ukrainian, Russian, Arabic (right-to-left interface), Japanese, Simplified Chinese and Korean. The whole interface switches instantly, no restart needed. The Windows language is used by default. Translations are JSON files in `src/MyDiskScanner/Lang/` (a missing key falls back to English).
- **Built-in help** (F1): translated documentation for every feature, with the list of shortcuts.
- **About**: version, license and project support (Bitcoin donation).
- **Dark / light mode** (top-right button). The choice is remembered and follows the Windows theme by default.

## Why WinDirStat chokes on huge folders, and this one doesn't

1. **Flattened, virtualized list**: the tree is a single list of rows with container recycling. Large inserts and removes send a single notification instead of one per row.
2. **Lightweight accessibility peer** (`FastListView`): WPF's standard UI Automation peer creates one object per list item on every layout pass. On 250,000 rows, a scroll jump went from ~8 ms to ~800 ms.
3. **Screen-bounded treemap**: items smaller than one pixel are never walked in detail.
4. **Global error handler**: an unexpected exception shows a message instead of closing the app.

## Keyboard shortcuts

| Key | Action |
|---|---|
| Ctrl+O | New scan |
| F5 | Refresh the selected folder |
| → / ← | Expand / collapse (or go to parent) |
| Enter | Expand or open |
| Del / Shift+Del | Recycle Bin / permanent delete (with confirmation) |
| Ctrl+C / Ctrl+E | Copy path / Explorer |
| Ctrl+L | Clean up window |
| F1 | Help |
| Backspace | Map: go up one level |
| Double-click on the map | Zoom into the folder |
| Esc | Stop the scan / clear highlighting |

## Build and run

Requirements: .NET 10 SDK, Windows 10 or 11.

```powershell
dotnet run --project src/MyDiskScanner -c Release
```

To scan a folder directly:

```powershell
dotnet run --project src/MyDiskScanner -c Release -- "D:\"
```

Self-contained executable (single file):

```powershell
dotnet publish src/MyDiskScanner -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o publish
```

Installer (requires Inno Setup 6.3 or later), after the previous command:

```powershell
iscc /DAppVersion=1.2.0 /DArch=x64 /DPublishDir=..\publish installer\MyDiskScanner.iss
```

## Publishing a new release

Releases are built by GitHub Actions ([`.github/workflows/release.yml`](.github/workflows/release.yml)). Pushing a version tag is all it takes:

```powershell
git tag 1.0.1
git push origin 1.0.1
```

The workflow builds the win-x64 and win-arm64 executables (the app version is taken from the tag), builds the installers with [Inno Setup](https://jrsoftware.org/isinfo.php) ([`installer/MyDiskScanner.iss`](installer/MyDiskScanner.iss)), creates the release, attaches the installers, the zips and `SHA256SUMS.txt`, then writes the release notes from the commits. To publish a tag that was already pushed, run the "Release" workflow manually from the Actions tab and enter the tag.

## License

Free software, released under the GNU GPL v3 license (see [LICENCE.md](LICENCE.md)). Developed by ThinkInBytes.

Support the project (Bitcoin): `bc1qnkz2690kvm93weg0yd93vmd3jskn3mxwme59an`
