# JeffBox

**[中文说明](README.zh-CN.md)**

> A 450 KB single-file Windows desktop toolbox — Todo · Markdown Notes · App Launcher, three tools in one exe.

![.NET 9](https://img.shields.io/badge/.NET-9-512BD4) ![WPF](https://img.shields.io/badge/UI-WPF-0078D4) ![License](https://img.shields.io/badge/License-Apache--2.0-blue) ![Platform](https://img.shields.io/badge/Platform-Windows-0078D6) ![Dependencies](https://img.shields.io/badge/dependencies-zero-green)

| Todo (light) | Launcher |
|:-:|:-:|
| ![Todo](docs/screenshots/todo-light.png) | ![Launcher](docs/screenshots/launcher-light.png) |

| Notes · reading mode | Notes · dark theme |
|:-:|:-:|
| ![Notes](docs/screenshots/md-preview.png) | ![Dark](docs/screenshots/md-dark.png) |

## Why JeffBox

- **One exe, double-click and go.** Built natively on .NET 9 + WPF, zero external dependencies, ~450 KB as a single-file publish.
- **Your data never leaves your PC.** Everything is stored in `%APPDATA%\JeffBox`. No account, no cloud sync, no telemetry.
- **Always one hotkey away.** Tray-resident with four global hotkey slots — one master hotkey to summon the window, plus one direct hotkey for each tool (Todo / Notes / Launcher).
- **Performance first.** A 3.5 MB+ Markdown document opens instantly (streaming block-by-block rendering); long todo lists are UI-virtualized.
- **Dark / light themes + English / 简体中文 UI**, polished with rounded cards, overlay scrollbars and smooth animations.

## Features

### ✅ Todo

- Task tree: unlimited nesting of subtasks, expanded by default, collapse/expand-all in one click
- Priority (none/low/med/high with color bars), due dates, in-app reminders with **snooze** (15m / 1h / tomorrow)
- **Recurring tasks**: daily, weekdays, weekly, or monthly — automatically creates the next occurrence on completion
- Markdown-lite details with `Ctrl+V` image paste (blank-clipboard detection included)
- **Search, sort & quick filters**: real-time `Ctrl+F` keyword search (titles & details), "Today" / "Overdue" chips, and sorting by manual / priority / due date / created time
- **Calendar view**: monthly grid with inline task check-off and "+ New on this day" quick add
- Card context menu (priority, recurrence, move to parent / promote to root), sibling drag-to-reorder, **5-second undo toast** on delete, and full keyboard workflow (`↑/↓/Space/Enter/Delete/Ctrl+N`)
- UI-virtualized list with single shared on-hover async image preview and tray pending-task counter tooltip

### 📝 Notes (Markdown)

- Typora-style: edit ⇄ preview toggled in the same pane, plus **split-screen live preview** on wide windows and **edit ⇄ preview scroll sync**
- Double-click a `.md` file to open it with JeffBox (optional file association, reversible)
- Full syntax: headings, tables, code blocks (with horizontal scrolling), quotes, task lists, nested lists, `~~strikethrough~~`, `==highlight==`, footnotes, inline & block math
- Single-pass parser + **virtualized block preview** (`VirtualizingStackPanel`) with $O(1)$ outline jumping (no block-count cap); `>2 MB` files open in lightweight read-only preview without loading full text into the editor
- **Preview search & copy**: `Ctrl+F` search in preview mode (including `>2 MB` read-only files) and selectable/copyable text across blocks
- **Encoding-aware & safe**: detects and preserves original encoding & BOM (UTF-8 w/ or w/o BOM / GB18030) with atomic writes, auto-saved unsaved draft recovery, external-change detection banner, and clipboard image paste saved to sibling `assets/`
- **Export & batch search**: export single notes to HTML (light/dark inline CSS & Base64 images) or Print / PDF (`FlowDocument`), recursive folder batch HTML export, and on-demand cross-document full-text search (`Ctrl+Shift+F`)

### ⚡ Launcher

- Tile wall: **single click to launch**, asynchronous background icon extraction (keeps UI responsive even with unreachable UNC/network paths), custom icons + **"reset to default icon"**
- **Cross-category fuzzy & Pinyin search**: start typing right away to match names/paths/Chinese Pinyin initials, `↑↓` select, `Enter` launch, `Esc` clear
- **Rich targets**: apps, shortcuts, files, folders, websites (`https://`), custom protocols (`ms-settings:`), and `PATH` commands, with optional arguments & working directory
- **Drag & drop to add**, **category tabs** (`＋` to create, right-click to rename/sort/delete, drag tiles onto tabs to move), and drag-to-reorder or auto-sort by **launch frequency**
- Remembers the last tab and sort mode; migrates legacy flat data automatically

### Global

- Lightweight native Win32 tray icon + WPF context menu (zero WinForms dependency, switchable to "exit on close"), optional auto-start, named-pipe single-instance IPC (supports opening multiple files in sequence), lazy-loaded tool views
- **Fully customizable hotkeys**: click the box and just press the combo. On failure, three-layer conflict diagnosis — a knowledge base of common defaults (WeChat/QQ/DingTalk/NetEase/Snipaste…), **live response forensics** (names the app that actually reacted to your keypress), then generic guidance. Reserved combos (Alt+F4 etc.) are blocked up front
- Date picker with **year/month 3×3 quick-jump grid**, queued theme-aware dialogs (`ThemeDialog`), dynamic theme switching, and rotating `crash.log` diagnostics
- Window state memory: position/size/maximized, multi-monitor safe
- **Open where your mouse is**: summon the window by hotkey, tray icon or shortcut and it appears on the mouse's monitor (centered) or right beside the cursor — configurable in Settings, off by default
- Recently-opened documents list in Notes and pre-validated full ZIP backup/restore

## Getting started

**Option 1 — grab a release**

Two builds are published for every release:

- **`JeffBox-SelfContained.exe`** (163 MB) — recommended for most users: bundles the .NET runtime, nothing to install, just download and run
- **`JeffBox.exe`** (455 KB) — lightweight build, requires .NET Desktop Runtime 9.x (most Windows 10/11 machines already have it or will be prompted once)

**Option 2 — build from source**

```bash
git clone https://github.com/Jeffrey56400/JeffBox.git
cd JeffBox

# run for debugging
dotnet run

# publish a single-file exe (~450 KB)
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

Requires .NET SDK 9.0+, Windows 10 1809+.

## Default shortcuts

| Action | Default | Notes |
| --- | --- | --- |
| Show / hide window | `Ctrl+Alt+T` | Master hotkey, fully customizable |
| Direct to Todo / Notes / Launcher | unbound | Press any combo in Settings, e.g. `Ctrl+Alt+D` |
| Todo: search / new / navigate / toggle / open / delete | `Ctrl+F / Ctrl+N / ↑↓ / Space / Enter / Del` | |
| Notes: new / open / save / edit⇄preview / find / cross-doc search | `Ctrl+N / O / S / E / F / Shift+F` | `Ctrl+F` also works in preview mode |
| Launcher: search / select / launch / edit / delete | type to search / `↑↓` / `Enter` / `F2` / `Del` | single click launches; `Esc` clears search |

## Data & privacy

- All data lives in `%APPDATA%\JeffBox` (`todos.json` / `tools.json` / `settings.json` / `attachments\`). Delete that folder to wipe everything.
- No network calls, no telemetry, no auto-update. The only outbound behavior is opening links you click.
- Saves are atomic (temp file + replace); corrupt files get a `.corrupt-*` backup and writes are halted instead of overwriting.

## Project layout

```
JeffBox/
├── MainWindow.xaml(.cs) & MainWindow.*.cs  # split partials: shell, tray, hotkeys, settings, backup, IPC, todo, detail, calendar, reminders, clipboard
├── TodoViewModel.cs / TodoQuery.cs         # todo-tree viewmodel + testable pure search/filter/sort logic
├── TodoPreviewLoader.cs                    # shared async hover image preview loader with LRU cache
├── MarkdownLite.cs                         # single-pass Markdown parser & dynamic-theme element factory
├── Models/TodoItem.cs                      # task-tree model (recurrence + legacy format auto-migration)
├── Services/
│   ├── AtomicFile.cs / JsonContext.cs      # temp+replace atomic writes & System.Text.Json source generators
│   ├── TodoStorage.cs / LauncherStorage.cs # debounced async persistence, corruption guard (.corrupt-*)
│   ├── AppSettings.cs / AppPaths.cs        # shared settings singleton, sandbox isolation & legacy migration
│   ├── AppLog.cs / DataBackup.cs           # rotating crash.log diagnostics & pre-validated ZIP backup/restore
│   ├── TrayIcon.cs / SingleInstanceIpc.cs  # Win32 Shell_NotifyIconW tray & named-pipe single-instance IPC
│   ├── Theme.cs / Loc*.cs                  # dynamic theme resources / split i18n dictionaries
│   ├── HotkeyInfo.cs / IconExtract.cs      # hotkey conflict KB & bounded async STA icon LRU cache
│   ├── Pinyin.cs / LauncherTarget.cs       # zero-dependency GB2312 Pinyin initials & URL/protocol/PATH resolver
│   ├── Md*.cs                              # Markdown encoding IO, clipboard assets, draft recovery, HTML/PDF export, folder index
│   └── Attachments.cs                      # todo image attachments (safe filename & orphan guard)
├── Views/
│   ├── MdToolView.* / MdBlockHost.cs / MdPreviewSelection.cs  # notes: virtualized blocks, split preview, cross-block copy
│   ├── LaunchToolView.*                    # launcher: tiles, fuzzy/Pinyin search, drag sorting, category tabs
│   ├── DateField.* / HotkeyBox.*           # date picker (year/month 3x3 jump) & LL-hook hotkey capture box
│   └── ThemeDialog.cs                      # queued theme-aware modal dialogs
└── tests/JeffBox.Tests/                    # xUnit regression suite (sandbox-isolated via JEFFBOX_DATA)
```

## Technical highlights

- **Single-pass Markdown & virtualized blocks** — `MarkdownLite.Parse()` scans lines via `ReadOnlySpan<char>` once to build both the block stream and outline index; `PreviewList` virtualizes blocks via `VirtualizingStackPanel` + `MdBlockHost` with $O(1)$ outline jumping and no 300/30,000-block limit
- **Zero-WinForms native tray & named-pipe IPC** — Win32 `Shell_NotifyIconW` + WPF `ContextMenu` removes the entire WinForms/Drawing dependency, paired with named-pipe single-instance IPC and `AtomicFile` debounced persistence backed by `JsonSerializerContext` source generation
- **Three-layer hotkey conflict diagnosis** — Windows offers no API to query hotkey ownership, so JeffBox combines a defaults knowledge base (checked against running processes) with **live response forensics**: a low-level keyboard hook snapshots the foreground before dispatch and names the app that reacts to your keypress
- **Zero-package Chinese Pinyin matching** — derives Pinyin initials directly from GB2312 / `zh-CN` code-page ordering (using the BCL code-pages provider) for instant cross-category launcher search
- **Custom title bar & clipboard defense chain** — WindowChrome maximization compensates with `SM_CXSIZEFRAME + SM_CXPADDEDBORDER`; clipboard paste tries raw PNG first, checks DIB alpha-loss, and warns on blank images

## Roadmap

- [x] Backup & restore (full-data zip: todos / launcher / settings / attachments)
- [x] Calendar view for todos (with inline check-off & quick-add)
- [x] Notes outline sidebar + `Ctrl+F` in-document & preview search
- [x] Custom tile icons for the launcher (with reset-to-default)
- [x] Notes HTML / PDF export, split-screen preview, batch export & cross-document full-text search
- [x] Todo search/sort/quick filters, undo delete, snooze & recurring tasks
- [x] Launcher cross-category fuzzy / Pinyin search & URL/protocol/arguments support

Feature requests and feedback are welcome in Issues (中文/English).

## Contributing

PRs welcome. Please attach screenshots or repro steps with changes, and keep the two ground rules: zero external dependencies, all data local.

## License

[Apache-2.0](LICENSE) © 2026 Jeffrey56400
