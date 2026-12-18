# JeffBox

**[中文说明](README.zh-CN.md)**

> A ~3.2 MB single-file Windows desktop toolbox — Todo · Markdown Notes · App Launcher, three tools in one exe.

![.NET 9](https://img.shields.io/badge/.NET-9-512BD4) ![WPF](https://img.shields.io/badge/UI-WPF-0078D4) ![License](https://img.shields.io/badge/License-Apache--2.0-blue) ![Platform](https://img.shields.io/badge/Platform-Windows-0078D6) ![Dependencies](https://img.shields.io/badge/dependencies-zero-green)

| Todo (light) | Launcher |
|:-:|:-:|
| ![Todo](docs/screenshots/todo-light.png) | ![Launcher](docs/screenshots/launcher-light.png) |

| Notes · reading mode | Notes · dark theme |
|:-:|:-:|
| ![Notes](docs/screenshots/md-preview.png) | ![Dark](docs/screenshots/md-dark.png) |

## Why JeffBox

- **One exe, double-click and go.** Built natively on .NET 9 + WPF, zero external dependencies, **3.23 MB** as a Framework-Dependent single-file publish.
- **Your data never leaves your PC.** Stored locally in `%APPDATA%\JeffBox` (or `<exe-dir>\data\` in **portable mode**). No account, no cloud sync, no telemetry, no auto-update.
- **Always one hotkey away.** Tray-resident with five global hotkey slots (master summon + direct hotkeys for Todo / Notes / Launcher + standalone Hardware Monitor Overlay toggle) using occlusion-aware Z-order detection.
- **Performance first.** A 3.5 MB+ Markdown document opens instantly (streaming block-by-block rendering); long todo lists are UI-virtualized; idle private memory is **28.75 MB** (`FrameworkDependent`).
- **Native Windows 11 Fluent UI (with seamless Win10 fallback)**: native DWM Mica backdrop & rounded corners on Win11 with crisp 3-tier solid layering & `1px` window border on Win10; **Dark / Light / Follow System** themes + **5 WCAG-verified accent color presets (including live Follow System DWM accent)**, **Win11 two-column Settings Center**, English / 简体中文 UI, and titlebar **Always-on-Top pin (`Ctrl+Shift+T`)**.

## Features

### ✅ Todo

- **De-nested subtask tree & responsive right detail drawer**: multi-level nested subtasks (guarded up to 16 levels deep, persisted collapse/expand, one-click collapse/expand-all) rendered as full-legibility compact hover rows with `1.5px` vertical tree guide lines (no nested card-in-card shadows); clicking a task opens a right slide-out detail drawer (**side-by-side split mode** at `≥ 860px` width, overlay drawer on narrower windows)
- **Quick-input natural language parsing**: recognizes inline relative dates/times (`今天` / `明天 15:00` / `后天` / `下周一..日`), priority (`!高` / `!中` / `!低` / `!p3..p1`), and recurrence (`每天` / `每个工作日` / `每周` / `每月`) right from the add bar
- Priority (none/low/med/high with color bars), due dates, **advance reminders** (on time / 5m / 15m / 30m / 1h early) with **snooze** (15m / 1h / tomorrow), sleep/resume wake checks, and tray notification click-to-open
- **Recurring tasks**: daily, weekdays, weekly, or monthly — automatically creates the next occurrence on completion (preserving attachments & short-month anchor days; protects edited next occurrences via undoable delete)
- Markdown-lite details with **interactive `- [ ]` task checkboxes in preview** (toggles `[x]` directly on Notes while preserving `Ctrl+Z` Undo), **code block hover copy**, and `Ctrl+V` image paste (smartly prefers native text paste for rich spreadsheet/office text)
- **Pinyin & operator search, sort & quick filters**: `Ctrl+F` search with **Chinese Pinyin initials/subsequence matching** (e.g. `bxfp` → `报销发票`) and space-separated operators (`#tag`, `!高`/`!p3..p0`, `has:img`, `has:sub`), **"Today / Upcoming (7d) / Overdue"** filter chips, sorting by manual / priority / due date / created time, persisted view state
- **One-click Daily / Weekly Review Markdown**: activates `CompletedAt` timestamps to generate structured daily or weekly review Markdown directly in the Notes tab (or copy to clipboard)
- **Calendar view**: monthly grid with inline task check-off and "+ New on this day" quick add
- Card context menu (priority, recurrence, move to parent / promote to root), sibling drag-to-reorder, **5-second undo toast + `Ctrl+Z` delete undo**, and full keyboard workflow (`↑/↓/Space/Enter/Delete/Ctrl+Z/Ctrl+N`)
- UI-virtualized list with single shared on-hover async image preview and tray pending-task counter tooltip

### 📝 Notes (Markdown)

- **Fluent CommandBar & 3-state view switcher**: single-row CommandBar consolidating primary actions (New / Open / Save / Outline toggle + `⋯ More` flyout) with an **`[Edit | Split | Preview]` 3-state segmented switcher**; **split-screen live preview** on wide windows with **edit ⇄ preview scroll sync** (state persisted), centered `820px` comfortable reading column in single-pane preview, and drag-and-drop `.md` / `.txt` opening
- **Interactive preview & reader typography**: click **`- [ ]` task checkboxes in preview** to toggle `[x]` back into the Markdown source (preserving Editor `Ctrl+Z` Undo history; automatically disabled for read-only or `>2 MB` files), **code-block language header bar + high-contrast copy pill**, accent-bar blockquotes, and strict relative-link extension allowlisting (blocks executables/scripts; opens relative `.md` / `.txt` links directly inside Notes)
- Optional `.md` / `.markdown` double-click file association (off by default on fresh installs; toggle in Settings, paths self-heal on move/rename)
- Full syntax: headings, tables, CommonMark multi-backtick code fences (with horizontal scrolling), quotes, indented task lists, nested lists, `~~strikethrough~~`, `==highlight==`, footnotes, inline & block math
- Single-pass parser + **virtualized block preview** (`VirtualizingStackPanel`) with $O(1)$ outline jumping (no block-count cap); `>2 MB` files open in lightweight read-only preview without loading full text into the editor
- **Preview search & copy**: `Ctrl+F` search in preview mode (including `>2 MB` read-only files) and selectable/copyable text across blocks
- **Encoding-aware & safe**: detects and preserves original encoding & BOM (UTF-8 w/ or w/o BOM, UTF-16 LE/BE, UTF-32, GB18030) with atomic writes, auto-saved unsaved draft recovery, external-change detection banner, clipboard image paste to sibling `assets/`, and manual **Clean Images** (moves unreferenced `assets/` images to the Recycle Bin with `FOF_WANTNUKEWARNING` protection on non-recycle volumes)
- **Export & batch search**: export single notes to HTML (light/dark inline CSS & Base64 images) or Print / PDF (`FlowDocument`), recursive folder batch HTML export, and bounded cross-document full-text search (`Ctrl+Shift+F`, CJK bigrams + ASCII prefix/substring matching, up to 2,000 files / 64 MB)

### ⚡ Launcher

- **Search-first header, keycap badges & Grid/List dual view**: top search bar paired with a persisted **`[⊞ Grid | ☰ List]` view switcher** (Fluent micro-bordered tiles or high-density `42px` Compact List rows); **single click to launch**, **`Alt+1..9` keycap badges** for instant keyboard launch of the 1st–9th visible item, **"Run as administrator"** (context menu or `Ctrl+Shift+Enter`), and **"Open file location"**; asynchronous background icon extraction (bounded on-demand STA pool with 60s idle reclamation, unreachable UNC safe), custom icons + **"reset to default icon"**
- **Auto-hide & `Ctrl`-keep**: hides window to tray after launching an app by default (toggle in Settings → Launcher); **hold `Ctrl`** while clicking or pressing `Enter` to keep the window open for launching multiple items
- **Cross-category fuzzy & Pinyin search**: start typing right away to match names/paths/Chinese Pinyin initials, `↑↓` select, `Enter` launch, `Esc` clear
- **Rich targets**: apps, shortcuts, files, folders, environment-variable paths (`%USERNAME%`, etc.), websites (`https://`), custom protocols (`ms-settings:`), and `PATH` commands, with optional arguments & working directory
- **Drag & drop to add**, **category tabs** (`＋` to create, right-click to rename/sort/delete, drag tiles onto tabs to move), and drag-to-reorder or auto-sort by **launch frequency** (incremented only after launch succeeds)

### 📊 Hardware Monitor Overlay

- **Standalone, borderless, transparent, click-through & always-on-top**: backed by native Win32 ghost styles (`WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`) plus `WM_NCHITTEST` / `WM_MOUSEACTIVATE` pass-through so it never steals focus, never blocks clicks or drags behind it, stays out of the taskbar and `Alt+Tab`, and remains visible even while JeffBox is hidden in the system tray; **lazy-initialized when off (zero extra windows, zero timers, 0% CPU)**
- **Zero-NuGet native Windows telemetry (CPU / GPU / RAM / VRAM / Net / Disk)**: monitors **CPU usage & temp**, **GPU usage & temp**, **RAM usage**, **VRAM usage**, **live download/upload Network Speed (`↓ / ↑`)**, and **Disk usage %** using pure .NET 9 + Win32 / COM / PDH / NVML with safe multi-tier fallback (CPU temp: `HWiNFO SM2` → `LHM/OHM WMI` → `Intel ESIF PDH` → throttled native PDH `ThermalZone` → `ACPI`; GPU: `NVIDIA NVML` → universal `DXGI + WDDM 2.4+ D3DKMT + PDH` + optional `AMD ADL`; Network: native `iphlpapi.dll` `GetIfTable2` hardware-NIC deduplication; Disk: native `pdh.dll` active time % with `GetDiskFreeSpaceExW` fallback), requiring no admin privileges and surfacing live sensor source diagnostics in Settings
- **Custom visible metrics, selective sampling & scalable font size**: independently toggle **CPU / GPU / RAM / VRAM / Net / Disk** in Settings (with a last-metric guard, smart horizontal separators with zero leading/trailing/double bars, and **`HwMetricMask` selective sampling so unchecked metrics perform zero probing work**); adjust **Font Size (`9–22 pt`)** live with proportional typography, padding, and column width scaling
- **Multi-monitor mixed-DPI placement & temporary drag-unlock repositioning**: pick any connected display by stable device name (seamlessly falling back to the primary monitor if unplugged), choose from 7 anchor presets (`Top Left / Top Center / Top Right / Bottom Left / Bottom Center / Bottom Right / Custom`), fine-tune X/Y pixel offsets (`±8 px` steppers or direct input), or click **"Unlock Drag"** to temporarily lift click-through with a dashed accent outline (and a translucent grab backdrop even at `0%` opacity), drag the overlay directly to any monitor and position to auto-commit target display + custom coordinates, and immediately restore 100% click-through via **"Lock Click-Through"**, double-click / right-click on the overlay, `Esc`, closing Settings, minimizing, or hiding to tray
- **Customizable look & instant toggle**: dial **0%–95% background opacity** (pure transparent floating text with crisp halo outline up to frosted translucent pill), switch **Horizontal bar / Vertical card** layouts and refresh interval (`1s / 1.5s / 2s / 3s`), with threshold warning colors, live Light/Dark/System theme sync, dedicated **global hotkey**, checkable tray menu item, and Settings toggle

### Global

- Lightweight native Win32 tray icon + WPF context menu (zero WinForms dependency, single-click toggle matching master hotkey rules, double-click to open, tool tab shortcuts, Hardware Monitor toggle & Settings in menu, switchable to "exit on close"), **titlebar Always-on-Top pin (`Ctrl+Shift+T`, persisted)**, optional auto-start (synced with installer `autostart` task), named-pipe single-instance IPC (including `--quit` graceful flush & shutdown), lazy-loaded tool views
- **Fully customizable hotkeys**: click the box and press any combo. Five slots (master summon + Todo / Notes / Launcher direct hotkeys + Hardware Monitor Overlay toggle) with three-layer conflict diagnosis (common defaults KB, **live response forensics**, and reserved-combo blocking)
- **Portable mode, manual update check & clean unregistration**: supports `JeffBox.portable` / `data\` folder beside the exe, user-initiated **Check for updates** (SemVer 2.0 pre-release aware) in Settings → About, and **Remove integration** / `JeffBox.exe --unregister` / `JeffBox.exe --quit`
- Date picker with **year/month 3×3 quick-jump grid**, **Win11 two-column Settings Center** (4 category anchors scroll-synced with grouped Fluent Setting Cards), queued theme-aware dialogs (`ThemeDialog`), **Light / Dark / Follow System + 5 accent presets** live switching, full keyboard/Tab accessibility, and rotating `crash.log` diagnostics
- Native `PerMonitorV2` + `longPathAware` application manifest, multi-monitor & mixed-DPI safe window positioning with monitor-unplug fallback, pre-validated full ZIP backup/restore, and **silent daily rolling auto-backups** (`backups\auto-yyyyMMdd.zip`, retains latest 7 snapshots when data changes)

## Getting started

**Option 1 — grab a release (or installer)**

Three single-file builds are defined in `Properties/PublishProfiles/` (recommended build first):

| Profile | Artifact | Size | Idle Private RAM (`t=10s`) | Cold Start Median (5 runs) | Notes |
|---|---|---:|---:|---:|---|
| **`FrameworkDependent`** *(Recommended)* | `JeffBox.exe` | **3.23 MB** (`3,384,458 B`) | **28.75 MB** | **508 ms** | Best for most users. Shares system .NET Desktop Runtime 9.x; lowest memory & fastest launch. |
| **`SelfContainedFast`** | `JeffBox-SelfContainedFast.exe` | 140.40 MB (`147,224,234 B`) | 32.30 MB | 519 ms | Uncompressed single-file with bundled .NET 9 runtime. Nearly matches FD memory & warm-cache speed without runtime install. |
| **`SelfContained`** | `JeffBox-SelfContained.exe` | 63.02 MB (`66,079,368 B`) | 145.65 MB | 1384 ms | Compressed single-file with bundled .NET 9 runtime. Smallest offline download, but decompressing assemblies into private heap uses +116.9 MB RAM and slows startup. |

*Benchmarked on Windows 11 x64 (`JEFFBOX_DATA` sandbox, 5 cold runs to `WaitForInputIdle`, `FD` runs: `1079.0 / 501.1 / 495.3 / 523.4 / 508.1 ms`; `SCFast` runs: `1836.7 / 494.8 / 523.1 / 518.9 / 507.2 ms`; `SC` runs: `2107.4 / 1423.5 / 1384.3 / 1321.3 / 1316.2 ms`).*

- **Recommended (`JeffBox.exe`)**: Requires .NET Desktop Runtime 9.x (Windows 10/11 prompts once if missing, or install via the setup script below).
- **Installer (`installer/JeffBox.iss`)**: Inno Setup script that installs `FrameworkDependent` `JeffBox.exe` to `%LOCALAPPDATA%\Programs\JeffBox`, adds Start Menu shortcuts, offers an optional prompt to open the .NET 9 Desktop Runtime download page if missing, gracefully shuts down any running tray instance via `JeffBox.exe --quit` before upgrade or uninstall, and runs `JeffBox.exe --unregister` (with native registry fallback cleanup) on uninstall.
- **Checksums**: Release outputs produced by `scripts/publish.ps1` include `SHA256SUMS.txt` for verifying binaries (pass `-RefreshRepoArtifacts` to also refresh `publish\` and `publish-sc\`).

**Option 2 — build & publish from source**

```powershell
git clone https://github.com/Jeffrey56400/JeffBox.git
cd JeffBox

# Run for debugging
dotnet run

# Run unit tests
dotnet test tests/JeffBox.Tests/JeffBox.Tests.csproj

# Publish single-file exe with PublishProfile
dotnet publish TodoApp.csproj -p:PublishProfile=FrameworkDependent -o out/fd
dotnet publish TodoApp.csproj -p:PublishProfile=SelfContained -o out/sc
dotnet publish TodoApp.csproj -p:PublishProfile=SelfContainedFast -o out/sc-fast

# Or publish all 3 profiles + SHA256SUMS.txt (defaults to $env:TEMP\jeffbox-publish)
./scripts/publish.ps1
```

Requires .NET SDK 9.0+, Windows 10 1809+.

## Default shortcuts & summon rules

| Action | Default | Notes |
| --- | --- | --- |
| Show / hide window | `Ctrl+Alt+T` | Master hotkey: brings to front if hidden, minimized, unfocused, or ≥25% occluded; hides to tray if unobstructed in front |
| Direct to Todo / Notes / Launcher | unbound | Set in Settings: brings window & tab to front if not in front; switches tab if on another tab; hides to tray if already in front on same tab |
| Toggle Hardware Monitor Overlay | unbound | Set in Settings → Hardware Monitor Overlay (or click the tray menu toggle): instantly shows/hides the standalone click-through HUD |
| Switch tool tabs / Pin window | `Ctrl+1 / Ctrl+2 / Ctrl+3` or `Ctrl+Tab` · `Ctrl+Shift+T` | Switches between Todo / Notes / Launcher; `Ctrl+Shift+T` toggles Always-on-Top pin |
| Todo: search / new / navigate / toggle / open / delete / undo | `Ctrl+F / Ctrl+N / ↑↓ / Space / Enter / Del / Ctrl+Z` | Supports Pinyin initials, `#tag`, `!p3..p0`, `has:img`, `has:sub` & natural-language quick input |
| Notes: new / open / save / edit⇄preview / find / cross-doc search | `Ctrl+N / O / S / E / F / Ctrl+Shift+F` | Preview mode supports `Ctrl+F`, clickable task checkboxes & hover code copy |
| Launcher: search / quick-launch / run / admin / keep open / edit / delete | type to search / `Alt+1..9` / `Enter` / `Ctrl+Shift+Enter` / `Ctrl+Click` or `Ctrl+Enter` / `F2` / `Del` | Single click launches & hides by default; hold `Ctrl` to keep window open; `Esc` clears search |

## Data, privacy & portable mode

- **Default storage**: Data lives in `%APPDATA%\JeffBox` (`todos.json` / `tools.json` / `settings.json` / `attachments\`). On fresh install (`settings.json` absent), UI language follows Windows UI language (`zh*` → Simplified Chinese, others → English) and `.md` file association defaults to **off**.
- **Portable mode**: Place an empty `JeffBox.portable` file or a `data\` folder in the same directory as `JeffBox.exe`. JeffBox will store all data in `<exe-dir>\data\`, skip legacy `TodoApp` migration, and display a **Portable mode** badge in Settings → About. (`JEFFBOX_DATA` env var overrides both for isolated sandboxes.)
- **No background network calls**: Zero telemetry, no auto-update. The only network request besides links you open is clicking **Check for updates** in Settings → About (queries GitHub Releases once with a 10-second timeout).
- **System integration & removal**: Enabled auto-start, `.md` association, and "Open With" `HKCU` registry entries self-heal on startup if you move or rename `JeffBox.exe`. Click **Remove integration** in Settings or run `JeffBox.exe --unregister` to remove all `HKCU` integration entries without deleting data.
- **Corruption guard**: Saves are atomic (`temp + replace`); corrupt files keep up to 5 rotating `.corrupt-*` backups per file and enter read-only protection until you confirm a reset, avoiding silent overwrites.

## Project layout

```
JeffBox/
├── app.manifest                            # native PerMonitorV2 DPI awareness & longPathAware manifest
├── MainWindow.xaml(.cs) & MainWindow.*.cs  # split partials: shell, tray, hotkeys, settings, hw-monitor, backup, IPC, todo, detail, calendar, reminders, clipboard
├── TodoViewModel.cs / TodoQuery.cs / TodoQuickParse.cs # todo-tree VM, Pinyin/#tag/upcoming/review query engine & natural-language quick parser
├── TodoPreviewLoader.cs                    # shared async hover image preview loader with LRU cache
├── MarkdownLite.cs                         # single-pass Markdown parser & dynamic-theme element factory
├── Models/TodoItem.cs                      # task-tree model (recurrence, collapsed state & legacy migration)
├── Properties/PublishProfiles/             # FrameworkDependent, SelfContained, SelfContainedFast pubxml
├── Services/
│   ├── AtomicFile.cs / JsonContext.cs      # temp+replace atomic writes, stale .tmp cleanup & STJ source gen
│   ├── TodoStorage.cs / LauncherStorage.cs # debounced async persistence & CorruptBackups guard
│   ├── AppSettings.cs / AppPaths.cs        # settings singleton, read-only corruption guard, portable & sandbox paths
│   ├── CorruptBackups.cs / DataBackup.cs   # rotating .corrupt-* (keep 5) & pre-validated ZIP backup/restore
│   ├── SystemIntegration.cs / UpdateChecker.cs # HKCU self-healing / --unregister & manual GitHub Releases check
│   ├── ShutdownCoordinator.cs / WindowZOrder.cs # testable close state machine, Z-order summon & multi-DPI bounds
│   ├── TrayIcon.cs / SingleInstanceIpc.cs  # Win32 Shell_NotifyIconW tray & named-pipe single-instance IPC
│   ├── Theme.cs / Win11Backdrop.cs / Loc*.cs # Fluent tokens, 5 WCAG accent presets, Win11 Mica/Win10 fallback & split i18n dictionaries
│   ├── HotkeyInfo.cs / IconExtract.cs      # hotkey conflict KB & bounded on-demand STA icon LRU cache
│   ├── Pinyin.cs / LauncherTarget.cs       # zero-dependency GB2312 Pinyin initials & URL/protocol/PATH resolver
│   ├── Md*.cs                              # Markdown encoding IO, draft recovery, assets Recycle Bin cleaner, HTML/PDF export, bounded folder index
│   ├── HardwareMonitorService.cs / *Probe.cs / MonitorPlacement.cs # zero-NuGet telemetry engine (CPU/GPU/RAM/VRAM/Net/Disk + HwMetricMask) & multi-monitor placement/drag reverse-lookup
│   └── Attachments.cs                      # todo image attachments (safe filename & orphan cleanup)
├── Views/
│   ├── MdToolView.* / MdBlockHost.cs / MdPreviewSelection.cs  # notes: virtualized blocks, split preview, cross-block copy
│   ├── LaunchToolView.*                    # launcher: tiles, fuzzy/Pinyin search, drag sorting, category tabs
│   ├── HardwareMonitorWindow.xaml(.cs)     # standalone transparent click-through HUD (font scaling, smart metric toggles, temporary drag-unlock, in-place zero-alloc ticks)
│   ├── DateField.* / HotkeyBox.*           # date picker (year/month 3x3 jump) & LL-hook hotkey capture box
│   └── ThemeDialog.cs                      # queued theme-aware modal dialogs
├── scripts/publish.ps1                     # builds FD / SC / SCFast into parameterized dir (default $env:TEMP) + SHA256SUMS.txt
├── installer/JeffBox.iss                   # Inno Setup per-user installer (%LOCALAPPDATA%\Programs\JeffBox, --unregister)
├── .github/workflows/build.yml             # GitHub Actions CI: build, test & PublishProfile artifact upload
└── tests/JeffBox.Tests/                    # xUnit regression suite (sandbox-isolated via JEFFBOX_DATA)
```

## Technical highlights

- **Single-pass Markdown & virtualized blocks** — `MarkdownLite.Parse()` scans lines via `ReadOnlySpan<char>` once to build both the block stream and outline index; `PreviewList` virtualizes blocks via `VirtualizingStackPanel` + `MdBlockHost` with $O(1)$ outline jumping and no block-count cap
- **Zero-WinForms native tray & named-pipe IPC** — Win32 `Shell_NotifyIconW` + WPF `ContextMenu` removes the entire WinForms/Drawing dependency, paired with named-pipe single-instance IPC and `AtomicFile` debounced persistence backed by `JsonSerializerContext` source generation
- **Three-layer hotkey conflict diagnosis & occlusion-aware summon** — Windows offers no API to query hotkey ownership, so JeffBox combines a defaults knowledge base (checked against running processes) with **live response forensics**; summoning checks foreground ownership and Z-order occlusion (≥25%) before deciding to bring to front or hide
- **Zero-package Chinese Pinyin matching** — derives Pinyin initials directly from GB2312 / `zh-CN` code-page ordering (using the BCL code-pages provider) for instant cross-category launcher search
- **Custom title bar & clipboard defense chain** — WindowChrome maximization compensates with per-monitor `GetSystemMetricsForDpi`; clipboard paste tries raw PNG first, checks DIB alpha-loss, and warns on blank images
- **Zero-NuGet hardware telemetry & click-through overlay** — samples CPU/GPU usage & temperatures, RAM, VRAM, network speed, and disk usage via pure Win32 (`GetSystemTimes`, `GlobalMemoryStatusEx`, `GetIfTable2`), dynamic `nvml.dll`, `DXGI`, `D3DKMT`, native `pdh.dll`, and `HWiNFO SM2` with `HwMetricMask` selective probing, laptop-EC thermal throttling, and no kernel drivers; renders into a `WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` HUD with temporary drag-unlock repositioning and in-place zero-allocation updates

## Roadmap

- [x] Backup & restore (full-data zip: todos / launcher / settings / attachments)
- [x] Calendar view for todos (with inline check-off & quick-add)
- [x] Notes outline sidebar + `Ctrl+F` in-document & preview search
- [x] Custom tile icons for the launcher (with reset-to-default)
- [x] Notes HTML / PDF export, split-screen preview, batch export & cross-document full-text search
- [x] Todo search/sort/quick filters, undo delete, snooze & recurring tasks
- [x] Launcher cross-category fuzzy / Pinyin search & URL/protocol/arguments support
- [x] Portable mode, Inno Setup installer script, CI workflow, manual update check & `--unregister` / `--quit` graceful cleanup
- [x] v1.2: Upcoming (7d) filter + Pinyin/`#tag` operator search, natural-language quick input, advance reminders, Daily/Weekly review Markdown, interactive preview task checkboxes & code copy, Always-on-Top pin + Follow System theme, silent daily rolling auto-backups & Launcher `Alt+1..9` / Run as administrator
- [x] Standalone click-through Hardware Monitor Overlay (CPU/GPU usage & temp, RAM/VRAM, live network speed & disk usage, custom visible metrics with selective probing, 9–22 pt font scaling, temporary drag-unlock repositioning, multi-monitor mixed-DPI placement, 0%–95% opacity, horizontal/vertical layouts & dedicated global hotkey)
- [x] v1.3: Windows 11 Fluent UI Overhaul & Win10 seamless fallback (adaptive Mica / 3-tier solid shell, 5 WCAG-verified accent presets with live Follow System DWM accent clamping, Win11 two-column Settings Center, de-nested Todo subtask tree & responsive split/overlay right detail drawer, Notes Fluent CommandBar + 3-state view switcher + reader typography, Launcher search-first header + `Alt+1..9` keycap badges + Grid/Compact List dual view)

Feature requests and feedback are welcome in Issues (中文/English).

## Contributing

PRs welcome. Please attach screenshots or repro steps with changes, and keep the two ground rules: zero external dependencies, all data local.

## License

[Apache-2.0](LICENSE) © 2026 Jeffrey56400
