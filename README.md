# JeffBox

**[中文说明](README.zh-CN.md)**

> A local Windows toolbox for tasks, Markdown notes and shortcuts.

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4) ![WPF](https://img.shields.io/badge/UI-WPF-0078D4) ![License](https://img.shields.io/badge/License-Apache--2.0-blue) ![Platform](https://img.shields.io/badge/Platform-Windows-0078D6) ![Dependencies](https://img.shields.io/badge/dependencies-zero-green)

**[Download JeffBox 1.5.0](https://github.com/Jeffrey56400/JeffBox/releases/tag/v1.5.0)** · [Release notes](docs/release-notes-v1.5.0.md) · [Upgrade and recovery](docs/upgrade-1.5.0.md) · [Verification report](docs/verification-v1.5.0.md)

For Windows x64, choose the [offline installer](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/JeffBox-Setup-1.5.0.exe) or [portable Fast ZIP](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/JeffBox-SelfContainedFast.zip). Both include the .NET 10 desktop runtime.

**[Appearance, planning and review](docs/refine-1.4.0.md#english-quick-guide)** · Preview new surfaces, schedule tasks in a different order, align inserted lines, inspect peaks and missing values, and review local speech alternatives.

**[Find commands, compare files and undo changes](docs/polish-1.4.0.md#english-quick-guide)** · Press `Ctrl+F` inside a tool to locate an action, `Ctrl+H` in a note to preview replacements, or Ctrl-select tasks to plan them together.

**[Desk and workflows](docs/studio-1.4.0.md#english-quick-guide)** · In 1.5.0 you can send files from the inbox or drop window to a tool. Choose **Desk** to resume a draft, check available time, restore a project scene or find a setting.

**[Toolbox guide](docs/toolbox-1.4.0.md#english-quick-guide)** · Open the sidebar, tray menu or `Ctrl+K` to reach 20 on-demand tools for job monitoring, delivery and table checks, live references, visual guides, temporary phone transfers and personal records.

Version 1.5.0 includes [Quick inbox, calculations, templates, scheduling and focus review](docs/inbox-1.4.0.md#english-quick-guide) and [linked workspaces, checklist import, time planning, launcher organization and route testing](docs/projects-1.4.0.md#english-quick-guide).

Press `Ctrl+K` to search tasks, notes, shortcuts and workspaces. Click a search filter to keep your query and narrow the results. Click it again to search everything. You can also type `t:`, `n:`, `a:`, `w:` or `>`. Use `q:` to search quick notes and `=` to open the calculator.

Right-click the tray icon and choose Quick search to open the compact window. The global binding is optional. In the main window, `Ctrl+K` still opens full search. Use `Ctrl+Enter` for the selected item's quick action. Save task filters as smart lists, drag a timeline entry to a weekday or the time ruler, and preview launcher spacing or reading styles before applying changes.

| Compact search | Smart lists |
|:-:|:-:|
| ![Compact search](docs/screenshots/v1.4-actions-mini.png) | ![A saved task filter](docs/screenshots/v1.4-actions-filtered.png) |

| Todo (light) | Launcher |
|:-:|:-:|
| ![Schedule preview](docs/screenshots/v1.4-refine-entry.png) | ![Launcher with duplicate shortcuts hidden](docs/screenshots/v1.4-refine-smart.png) |

| Notes · reading mode | Notes · dark theme |
|:-:|:-:|
| ![Notes](docs/screenshots/md-preview.png) | ![Dark](docs/screenshots/md-dark.png) |

## Why JeffBox

- **Single-file builds.** Native WPF on .NET 10, including self-contained builds for offline use.
- **Local storage.** Tasks and preferences live in `%APPDATA%\JeffBox` or the `data\` directory beside the portable executable. No account, cloud sync or telemetry. Automatic update checks are off by default.
- **Tray access.** Assign separate hotkeys to the main window, Todo, Notes, Launcher, Quick search and the hardware overlay.
- **Batch loading and virtualization.** Task statistics are computed in batches. Notes render visible preview blocks and outline rows on demand.
- **Windows appearance.** A Mica backdrop and rounded corners on supported Windows 11 systems, solid surfaces on Windows 10, eight accent options and a custom hex color. Light, dark and system modes are supported.

## Everyday actions in 1.5.0

- Check workspace targets, relink a missing step, skip it for a run, or opt into reusing a matching local application window.
- In Recovery, restore a copy of one task tree, a shortcut category or a saved draft. Review transfer and verification events under update settings.

- Use `Ctrl+Alt+J` to capture a task or an independent local Markdown note. Enter saves, Shift+Enter adds a line and Esc preserves the input for later.
- Complete the next task from the progress card or floating focus bar. Right-click the timer to set a duration. The activity calendar shows recorded completions by day.
- Preview the selected search result, press `F11` in Notes for reading progress and current section highlighting, or jump back to linked tasks.
- The quick bar on the Tabs page hides duplicates by default. You can keep pins visible, show the full bar, or hide it. Right-click a pin to reorder it. Numbers in Focus stay put while you launch apps.
- Type `14:35 Project review` to preview the date, toggle a reminder or keep the original text. A time without a date uses today in the list and Quick capture, or the selected day in Timeline.
- Quick search prioritizes exact matches, shows one result per indexed note and supports `Ctrl+Down` to load more. In the sidebar, search within Pinned or Recent and expand to all apps without retyping.
- Track individual workspace steps. Optional 60-second hardware charts reuse the existing samples.
- Settings includes compact tasks and a low-power mode that turns off animations, Mica and trend charts.

- The recovery center in Settings previews snapshots, exports copies, retries pending saves and restores deferred drafts or deleted tasks. Task trash defaults to seven days and can be disabled.
- Select text in the Notes editor and press `Ctrl+Shift+Enter` to create a task. Open its source note from task details or relink a moved file.
- Create a workspace in Launcher to open several shortcuts in order, set per-item delays and retry only failed steps.
- The hardware overlay displays `DISK` for active time and `USED` when it falls back to the percentage of system drive space consumed.
- Settings offers optional daily checks for stable updates. Download and installation each require confirmation.

## Features

### ✅ Todo

- **Timeline.** Choose Timeline to browse your week, past-due work and unscheduled tasks. Enter `14:35 Project review` to schedule a task for the selected date. Click the task title to edit or the timer icon to start a focus session.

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

- **Quick access.** Select Focus for up to six frequently used shortcuts, with pins first. Resume recent apps, notes or workspaces below. Pause or clear local Launcher history under Settings → General.
- **Category sidebar.** Browse all apps, pins, recent launches and category counts. The sidebar adapts to tabs and a category menu at narrow widths. Choose Tabs to return to the original layout. JeffBox remembers your selection.

- **Grid and list layouts** show the original app icons. A subtle background appears on hover or selection. The grid adapts to window width and the list includes paths and arguments. Switching layouts keeps the current selection. JeffBox remembers your layout.
- **Keyboard launch.** Hold `Alt` to show shortcuts for the first nine visible items, then press a number from 1 to 9. Hovering or selecting a shortcut also reveals its key.
- Click once to open an item. Use the context menu to open its file location, or press `Ctrl+Shift+Enter` to run as administrator. Icons load in the background. You can choose a custom icon or restore the default.
- **Auto-hide & `Ctrl`-keep**: hides window to tray after launching an app by default (toggle in Settings → Launcher); **hold `Ctrl`** while clicking or pressing `Enter` to keep the window open for launching multiple items
- **Cross-category fuzzy & Pinyin search**: start typing right away to match names/paths/Chinese Pinyin initials, `↑↓` select, `Enter` launch, `Esc` clear
- **Rich targets**: apps, shortcuts, files, folders, environment-variable paths (`%USERNAME%`, etc.), websites (`https://`), custom protocols (`ms-settings:`), and `PATH` commands, with optional arguments & working directory
- **Drag & drop to add**, **category tabs** (`＋` to create, right-click to rename/sort/delete, drag tiles onto tabs to move), and drag-to-reorder or auto-sort by **launch frequency** (incremented only after launch succeeds)

### 📊 Hardware Monitor Overlay

- **Standalone, borderless, transparent, click-through & always-on-top**: backed by native Win32 ghost styles (`WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`) plus `WM_NCHITTEST` / `WM_MOUSEACTIVATE` pass-through so it never steals focus, never blocks clicks or drags behind it, stays out of the taskbar and `Alt+Tab`, and remains visible even while JeffBox is hidden in the system tray; **lazy-initialized when off (zero extra windows, zero timers, 0% CPU)**
- **Zero-NuGet native Windows telemetry (CPU / GPU / RAM / VRAM / Net / Disk)**: monitors **CPU usage & temp**, **GPU usage & temp**, **RAM usage**, **VRAM usage**, **live download/upload Network Speed (`↓ / ↑`)**, and **Disk usage %** using pure .NET 10 + Win32 / COM / PDH / NVML with safe multi-tier fallback (CPU temp: `HWiNFO SM2` → `LHM/OHM WMI` → `Intel ESIF PDH` → throttled native PDH `ThermalZone` → `ACPI`; GPU: `NVIDIA NVML` → universal `DXGI + WDDM 2.4+ D3DKMT + PDH` + optional `AMD ADL`; Network: native `iphlpapi.dll` `GetIfTable2` hardware-NIC deduplication; Disk: native `pdh.dll` active time % with `GetDiskFreeSpaceExW` fallback), requiring no admin privileges and surfacing live sensor source diagnostics in Settings
- **Custom visible metrics, selective sampling & scalable font size**: independently toggle **CPU / GPU / RAM / VRAM / Net / Disk** in Settings (with a last-metric guard, smart horizontal separators with zero leading/trailing/double bars, and **`HwMetricMask` selective sampling so unchecked metrics perform zero probing work**); adjust **Font Size (`9–22 pt`)** live with proportional typography, padding, and column width scaling
- **Multi-monitor mixed-DPI placement & temporary drag-unlock repositioning**: pick any connected display by stable device name (seamlessly falling back to the primary monitor if unplugged), choose from 7 anchor presets (`Top Left / Top Center / Top Right / Bottom Left / Bottom Center / Bottom Right / Custom`), fine-tune X/Y pixel offsets (`±8 px` steppers or direct input), or click **"Unlock Drag"** to temporarily lift click-through with a dashed accent outline (and a translucent grab backdrop even at `0%` opacity), drag the overlay directly to any monitor and position to auto-commit target display + custom coordinates, and immediately restore 100% click-through via **"Lock Click-Through"**, double-click / right-click on the overlay, `Esc`, closing Settings, minimizing, or hiding to tray
- **Customizable look & instant toggle**: dial **0%–95% background opacity** (pure transparent floating text with crisp halo outline up to frosted translucent pill), switch **Horizontal bar / Vertical card** layouts and refresh interval (`1s / 1.5s / 2s / 3s`), with threshold warning colors, live Light/Dark/System theme sync, dedicated **global hotkey**, checkable tray menu item, and Settings toggle

### Global

- Lightweight native Win32 tray icon + WPF context menu (zero WinForms dependency, single-click toggle matching master hotkey rules, double-click to open, tool tab shortcuts, Hardware Monitor toggle & Settings in menu, switchable to "exit on close"), **titlebar Always-on-Top pin (`Ctrl+Shift+T`, persisted)**, optional auto-start (synced with installer `autostart` task), named-pipe single-instance IPC (including `--quit` graceful flush & shutdown), lazy-loaded tool views
- Seven configurable global hotkeys with conflict detection and registration diagnostics.
- Portable mode, manual and optional recurring update checks, and system integration removal with `--unregister` and `--quit`.
- Date picker with **year/month 3×3 quick-jump grid**, **Win11 two-column Settings Center** (4 category anchors scroll-synced with grouped Fluent Setting Cards), queued theme-aware dialogs (`ThemeDialog`), **Light / Dark / Follow System + 8 accent presets** live switching, full keyboard/Tab accessibility, and rotating `crash.log` diagnostics
- Native `PerMonitorV2` + `longPathAware` application manifest, multi-monitor & mixed-DPI safe window positioning with monitor-unplug fallback, pre-validated full ZIP backup/restore, and **silent daily rolling auto-backups** (`backups\auto-yyyyMMdd.zip`, retains latest 7 snapshots when data changes)

## Getting started

**Download 1.5.0 for Windows x64**

Choose one build. Use the installer to upgrade an installed copy. For a portable copy, extract the Fast ZIP and run the executable. [Upgrade and backup guide](docs/upgrade-1.5.0.md#english)

[All files](https://github.com/Jeffrey56400/JeffBox/releases/tag/v1.5.0) · [Previous releases](https://github.com/Jeffrey56400/JeffBox/releases) · [1.4.0 release notes](docs/release-notes-v1.4.0.md)

| Profile | File | When to use |
|---|---|---|
| Recommended installer | [`JeffBox-Setup-1.5.0.exe`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/JeffBox-Setup-1.5.0.exe) | Installs the bundled Fast build. No separate runtime download. |
| FrameworkDependent | [`JeffBox.exe`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/JeffBox.exe) | Smallest file. Requires .NET Desktop Runtime 10 x64. |
| SelfContainedFast | [`JeffBox-SelfContainedFast.exe`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/JeffBox-SelfContainedFast.exe) | Includes the runtime, with faster startup than the compressed build. |
| Fast ZIP | [`JeffBox-SelfContainedFast.zip`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/JeffBox-SelfContainedFast.zip) | Smaller download. Extract the same Fast executable before running. |
| SelfContained | [`JeffBox-SelfContained.exe`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/JeffBox-SelfContained.exe) | Includes a compressed runtime for smaller offline downloads. |

- The per-user installer places the Fast executable in `%LOCALAPPDATA%\Programs\JeffBox` and offers optional shortcuts and sign-in startup.
- Installed copies update with the offline installer. Standalone Fast copies prefer `JeffBox-SelfContainedFast.zip`, checking both the archive and its executable against the release digests. They can use the full EXE when the archive is unavailable.
- Release outputs include [`SHA256SUMS.txt`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/SHA256SUMS.txt) and [`latest.json`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/latest.json) for integrity checks and update discovery. Choose just one build or the installer.

**Build and publish from source**

```bash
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

# Build all profiles and generate the update feed
powershell.exe -NoProfile -File ./scripts/publish.ps1
```

Build with the .NET 10 SDK on Windows x64. Tests use isolated data directories and an in-memory clipboard by default.

## Default shortcuts & summon rules

| Action | Default | Notes |
| --- | --- | --- |
| Quick capture | `Ctrl+Alt+J` | Global. Reassign or disable it in Settings. |
| Reading view | `F11` | Toggle in Notes. |
| Quick search | `Ctrl+K` | Use ↑ ↓ to select a result and Enter to open it. The global shortcut is optional. |
| Notes to task | `Ctrl+Shift+Enter` | Select text in the Notes editor first. |
| Show or hide the main window | `Ctrl+Alt+T` | Bring it forward if obscured or inactive. Otherwise hide it. |
| Direct to Todo / Notes / Launcher | unbound | Set in Settings: brings window & tab to front if not in front; switches tab if on another tab; hides to tray if already in front on same tab |
| Toggle Hardware Monitor Overlay | unbound | Set in Settings → Hardware Monitor Overlay (or click the tray menu toggle): instantly shows/hides the standalone click-through HUD |
| Switch tool tabs / Pin window | `Ctrl+1 / Ctrl+2 / Ctrl+3` or `Ctrl+Tab` · `Ctrl+Shift+T` | Switches between Todo / Notes / Launcher; `Ctrl+Shift+T` toggles Always-on-Top pin |
| Todo: search / new / navigate / toggle / open / delete / undo | `Ctrl+F / Ctrl+N / ↑↓ / Space / Enter / Del / Ctrl+Z` | Supports Pinyin initials, `#tag`, `!p3..p0`, `has:img`, `has:sub` & natural-language quick input |
| Notes: new / open / save / edit⇄preview / find / cross-doc search | `Ctrl+N / O / S / E / F / Ctrl+Shift+F` | Preview mode supports `Ctrl+F`, clickable task checkboxes & hover code copy |
| Launcher: search / quick-launch / run / admin / keep open / edit / delete | type to search / `Alt+1..9` / `Enter` / `Ctrl+Shift+Enter` / `Ctrl+Click` or `Ctrl+Enter` / `F2` / `Del` | Single click launches & hides by default; hold `Ctrl` to keep window open; `Esc` clears search |

## Data, privacy & portable mode

- **Default storage**: Data lives in `%APPDATA%\JeffBox` (`todos.json` / `tools.json` / `settings.json` / `attachments\`). On fresh install (`settings.json` absent), UI language follows Windows UI language (`zh*` → Simplified Chinese, others → English) and `.md` file association defaults to **off**.
- **Portable mode**: Place an empty `JeffBox.portable` file or a `data\` folder in the same directory as `JeffBox.exe`. JeffBox will store all data in `<exe-dir>\data\`, skip legacy `TodoApp` migration, and display a **Portable mode** badge in Settings → About. (`JEFFBOX_DATA` env var overrides both for isolated sandboxes.)
- **Update traffic.** Checks are manual by default. If enabled, automatic checks run at least 24 hours apart after a successful check. Sources include the GitHub API, release checksums and the repository's `updates` branch. With mirrors enabled the app may fetch the feed from jsDelivr and retry public binary downloads through gh-proxy.com and ghfast.top. The download must match an independently obtained SHA-256 digest.
- **Backup scope.** Snapshots cover application data, including tasks, shortcuts, settings, drafts, trash and attachments. Back up external notes, their `assets` folders and launcher targets separately.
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
│   ├── SystemIntegration.cs / UpdateChecker.cs # HKCU integration, release checks and verified downloads
│   ├── ShutdownCoordinator.cs / WindowZOrder.cs # testable close state machine, Z-order summon & multi-DPI bounds
│   ├── TrayIcon.cs / SingleInstanceIpc.cs  # Win32 Shell_NotifyIconW tray & named-pipe single-instance IPC
│   ├── Theme.cs / Win11Backdrop.cs / Loc*.cs # Fluent tokens, 8 accent presets, Win11 Mica/Win10 fallback & split i18n dictionaries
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
- [x] v1.4.0 adds the recovery center, trash, Quick search, note backlinks, workspaces, fallback update routes and .NET 10.
- [x] v1.5.0 adds Inbox, Desk, 20 tools and appearance controls, with improvements to scheduling, document comparisons, large launcher categories and alternate update routes.
Feature requests and feedback are welcome in Issues (中文/English).

## Contributing

PRs welcome. Please attach screenshots or repro steps with changes, and keep the two ground rules: zero external dependencies, all data local.

## License

[Apache-2.0](LICENSE) © 2026 Jeffrey56400
