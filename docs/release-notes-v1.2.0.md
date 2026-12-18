# JeffBox v1.2.0

[中文说明](#中文更新说明) · [English Release Notes](#english-release-notes)

---

## 中文更新说明

v1.2.0 是自 `v1.1.0` 以来的重要功能与稳定性版本：新增零外部依赖的**独立鼠标穿透硬件监控悬浮窗**、全面升级 **Todo / Notes / Launcher / 外壳**生产力工作流，并补齐多项安全、打包与混合 DPI 稳定性修复。全套自动化测试扩展至 **612 个全部通过**，Release 构建零警告。

### 📊 独立透明鼠标穿透硬件监控悬浮窗

- **原生鼠标穿透常驻桌面**：基于 Win32 `WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` 与 `WM_NCHITTEST` / `WM_MOUSEACTIVATE` 双重穿透保障，不抢焦点、不遮挡点击、不进任务栏与 `Alt+Tab`，主窗口隐藏到托盘后仍独立运行；默认关闭时完全懒加载（零额外窗口、零采样、0 CPU）。
- **零 NuGet 依赖六大实时指标**：支持 **CPU 占用率与温度**、**GPU 占用率与温度**、**内存（RAM）**、**显存（VRAM）**、**实时上传/下载网速（NET `↓ / ↑`）** 及 **磁盘占用（DISK %）**。采用多级安全回退原生探针（`HWiNFO SM2` / `LHM/OHM WMI` / 节流原生 `PDH` / `ACPI`、`NVML` / `DXGI + D3DKMT + PDH` / `AMD ADL`、`iphlpapi.dll` `GetIfTable2` 物理网卡去重统计），无需管理员权限，并在设置页展示实时传感器诊断。
- **自定义显示项、按需采样与字号缩放**：支持 6 项指标独立开关（至少保留 1 项，横向模式智能维护分隔线），未勾选指标通过 `HwMetricMask` 完全跳过底层采样；支持 **9–22 pt 字体大小**等比缩放、**横向条 / 竖向卡片**双布局、**0%–95% 背景透明度**（`0%` 纯透明浮字 + 轮廓描边）与 `1s / 1.5s / 2s / 3s` 刷新间隔。
- **多显示器混合 DPI 与临时解锁拖动定位**：按设备名选择任意在线显示器（拔屏自动回退主屏），支持 7 种停靠锚点与像素偏移微调，并支持一键**「解锁拖动定位」**——临时解除鼠标穿透跨屏拖动到目标位置后自动保存坐标，可通过按钮、双击/右键悬浮窗、`Esc` 或收起窗口立即恢复 100% 鼠标穿透。
- **随时一键开关**：新增第 5 路全局快捷键槽位（硬件监控悬浮窗开关），并同步集成至托盘右键菜单与设置页。

### ⚡ v1.2 生产力升级

- **待办（Todo）**：
  - 新增「**近 7 天（Upcoming）**」快捷筛选胶囊。
  - 搜索升级支持**中文拼音首字母/子序列匹配**与空格组合算子（`#标签`、`!高`/`!high`/`!p3..p0`、`has:img`、`has:sub`）。
  - 新增行内**自然语言快输解析**（`TodoQuickParse`）：自动识别 `今天` / `明天 15:00` / `后天` / `下周一..日`、优先级（`!高` / `!中` / `!低` / `!p3..p1`）与重复周期（`每天` / `每个工作日` / `每周` / `每月`）。
  - 新增**提前量提醒**（准点 / 提前 5 分钟 / 15 分钟 / 30 分钟 / 1 小时）与 **`Ctrl+Z` 删除撤销**。
  - 基于 `CompletedAt` 完成时间支持**一键生成日报 / 周报复盘 Markdown**（直达笔记页或复制到剪贴板）。
- **笔记（Markdown）**：
  - 预览态支持**直接点击 `- [ ]` 任务复选框联动回写源码**（保留编辑器 `Ctrl+Z` 撤销栈；只读及 `>2 MB` 文件自动禁用）。
  - 预览态**代码块右上角悬停一键复制**。
- **应用外壳、主题、备份与启动器**：
  - 标题栏一键**窗口置顶（Pin，`Ctrl+Shift+T`，持久化）**与**跟随 Windows 系统深浅色主题**实时切换。
  - 新增**每日静默滚动本地自动备份**（`backups\auto-yyyyMMdd.zip`，仅在数据变动时生成，默认保留最近 7 份）。
  - 启动器新增右键 / `Ctrl+Shift+Enter` **以管理员身份运行**、右键**打开文件所在位置**及 **`Alt+1..9` 键盘直启前 9 个磁贴**。

### 🛡️ 安全、打包与稳定性修复

- 新增原生 `app.manifest`，启用 **`PerMonitorV2` 混合 DPI 感知**与 **`longPathAware`** 长路径支持。
- 收紧 Markdown 相对链接安全策略：采用可执行脚本黑名单 + 安全扩展名白名单校验，防止误启动脚本/可执行程序。
- 改进 Inno Setup 安装包（`installer/JeffBox.iss`）：升级与卸载前通过 `JeffBox.exe --quit` 优雅刷盘退出运行中实例，并校验 x64 `.NET 9 Desktop Runtime` 安装状态。
- 修复系统休眠/唤醒后待办提醒漏触发问题，补齐详情页关闭及应用退出时的防抖状态刷盘。
- 提升 `TodoJsonContext` 序列化深度上限（`MaxDepth = 256`），修复深层嵌套待办 JSON 序列化/反序列化截断。
- 优化 `MdFolderIndex` 跨文档搜索，补全 ASCII 词项前缀匹配能力。
- 自动化测试套件扩充至 **612 个用例全部通过**。

---

## English Release Notes

v1.2.0 is a major feature and stability release since `v1.1.0`, introducing a zero-dependency **Standalone Click-Through Hardware Monitor Overlay**, broad **Todo / Notes / Launcher / Shell** productivity upgrades, and important security, packaging, and stability fixes. The automated test suite now stands at **612 passing tests** with zero Release build warnings.

### 📊 Standalone Click-Through Transparent Hardware Monitor Overlay

- **Native always-on-top click-through HUD**: Built on Win32 `WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` plus `WM_NCHITTEST` / `WM_MOUSEACTIVATE` pass-through so it never steals focus, never blocks clicks/drags, stays out of the taskbar and `Alt+Tab`, and keeps running while JeffBox is hidden in the tray. Lazy-initialized when disabled (zero extra windows, zero polling, 0% CPU).
- **Zero-NuGet native telemetry across 6 metrics**: Real-time **CPU usage & temp**, **GPU usage & temp**, **RAM**, **VRAM**, **Net upload/download speed (`↓ / ↑`)**, and **Disk usage %** via pure .NET 9 + Win32 / COM / PDH / NVML multi-tier fallback (`HWiNFO SM2` / `LHM/OHM WMI` / throttled native `PDH` / `ACPI`, `NVML` / `DXGI + D3DKMT + PDH` / `AMD ADL`, native `iphlpapi.dll` `GetIfTable2` hardware-NIC deduplication). Requires no admin privileges and exposes live sensor source diagnostics in Settings.
- **Custom metric visibility, selective probing & font scaling**: Independently toggle all 6 metrics (with a last-metric guard, smart horizontal separators, and `HwMetricMask` selective sampling so hidden metrics skip probing completely), scale **9–22 pt font sizes** proportionally, choose **Horizontal / Vertical** layouts, tune **0%–95% background opacity** (with crisp halo outlines at `0%`), and pick refresh intervals (`1s / 1.5s / 2s / 3s`).
- **Multi-monitor mixed-DPI placement & temporary drag-unlock**: Target any connected display by device name (auto-falling back to primary on unplug), align with 7 anchor presets + pixel offsets, or click **"Unlock Drag"** to temporarily lift click-through, drag the HUD across monitors to persist its target display & custom coordinates, and instantly lock click-through back via button, double-click/right-click, `Esc`, or hiding Settings.
- **Instant toggle anywhere**: Dedicated 5th global hotkey slot, checkable tray context-menu item, and Settings toggle.

### ⚡ v1.2 Productivity Upgrades

- **Todo**:
  - New **"Upcoming (7d)"** quick filter chip.
  - Enhanced search with **Chinese Pinyin initials/subsequence matching** and space-separated operators (`#tag`, `!high`/`!高`/`!p3..p0`, `has:img`, `has:sub`).
  - Inline **natural-language quick input (`TodoQuickParse`)** for relative dates/times, priority tokens, and recurrence keywords.
  - **Advance reminders** (on time / 5m / 15m / 30m / 1h early) and **`Ctrl+Z` delete undo**.
  - One-click **Daily / Weekly Review Markdown** generator powered by `CompletedAt` timestamps (opens directly in Notes or copies to clipboard).
- **Markdown Notes**:
  - **Interactive preview `- [ ]` task checkboxes** that toggle `[x]` directly in the source while preserving editor `Ctrl+Z` undo history (disabled automatically on read-only or `>2 MB` files).
  - **Code-block hover copy button** in preview mode.
- **Shell, Themes, Backups & Launcher**:
  - Titlebar **Always-on-Top window pin (`Ctrl+Shift+T`, persisted)** and live **Follow System theme** syncing.
  - **Daily silent rolling local auto-backups** (`backups\auto-yyyyMMdd.zip`, generated only when data changes, retaining the latest 7 snapshots).
  - Launcher **Run as administrator** (context menu / `Ctrl+Shift+Enter`), **Open file location**, and **`Alt+1..9` quick-launch** for the first 9 visible tiles.

### 🛡️ Security, Packaging & Stability Fixes

- Added native `app.manifest` enabling **`PerMonitorV2` DPI awareness** and **`longPathAware`** support.
- Hardened Markdown relative-link handling with an executable/script blocklist and extension allowlist.
- Improved Inno Setup installer (`installer/JeffBox.iss`) with graceful `--quit` flush before upgrade/uninstall and x64 `.NET 9 Desktop Runtime` detection.
- Fixed sleep/resume reminder wake-up checks and guaranteed debounced flush on detail-panel close and application shutdown.
- Increased `TodoJsonContext` `MaxDepth = 256` to handle deeply nested task trees safely.
- Improved `MdFolderIndex` cross-document search with ASCII prefix matching.
- Verified with **612 automated tests passing**.

---

### 📦 Download & Verification / 下载与校验

- **`JeffBox.exe`** *(Recommended / 推荐)* — Framework-Dependent single-file exe (~3.02 MB, requires .NET Desktop Runtime 9.x x64).
- **`JeffBox-SelfContained.exe`** — Compressed self-contained single-file exe (~62.90 MB, bundles .NET 9 runtime).
- **`JeffBox-SelfContainedFast.exe`** — Uncompressed self-contained single-file exe (fastest self-contained launch, low private RAM).
- **`JeffBox-Setup-1.2.0.exe`** — Per-user Windows installer (`%LOCALAPPDATA%\Programs\JeffBox`, if included in release assets).
- **`SHA256SUMS.txt`** — SHA-256 checksums for all release binaries.
