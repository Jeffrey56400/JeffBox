# JeffBox v1.3.0

[中文说明](#中文更新说明) · [English Release Notes](#english-release-notes)

---

## 中文更新说明

v1.3.0 是面向全工程视觉与交互体验的 **Windows 11 Fluent UI 彻底焕新版本**（同时完整兼容 **Windows 10**）：在不引入任何第三方 UI 库的前提下，全面重构窗口壳层材质、5 套 WCAG 校验强调色体系、Win11 双栏设置中心、待办去套娃子任务树与响应式右侧详情抽屉、笔记 Fluent 命令栏与阅读排版，以及启动器搜索顶栏与网格/紧凑列表双视图。全套自动化测试扩展至 **650 个全部通过**，Release 构建零警告。

### 🪟 Windows 11 Fluent 原生壳层与 Windows 10 无缝回退

- **三级自适应窗口材质（`Win11Backdrop`）**：
  - **Win11 22H2+（开启系统透明效果）**：原生调用 DWM `DWMSBT_MAINWINDOW` 启用 **Mica 云母材质**与系统圆角（`DWMWCP_ROUND`），并随系统深浅色与透明开关实时动态同步。
  - **Win11 21H2（或关闭系统透明效果）**：保留原生 DWM 系统圆角与沉浸式暗色边框，外壳无缝切换至低饱和 `ShellBg` 实色底衬。
  - **Windows 10（1809+）**：零报错静默回退至 Fluent 三阶实色分层体系，并自动渲染 `1px` `WindowStroke` 精致窗口描边（最大化时自动归零贴合屏幕边缘，无溢出、无黑边）。
- **一体式分层导航架构**：`44px` 标题栏（圆角品牌徽标、键帽式主热键胶囊、`Segoe Fluent Icons / Segoe MDL2 Assets` 双系统安全码位窗口控制组）与左侧 `56px` 透明导航轨融为一体，`⚙ 设置` 沉底至导航轨底部，激活项配备 `3×16 px` 主题色缓动胶囊指示条；右侧主工作区采用 `12,0,0,0` 左上圆角不透明实色画布（`WorkspaceBorder`），无论底层壁纸如何变化始终确保正文可读性。

### 🎨 5 套 WCAG 校验强调色预设与 Fluent 控件体系

- **多强调色预设与跟随系统 DWM 强调色**：新增 **Fluent 蓝（默认）**、**跟随系统强调色**（自动读取 Windows DWM 强调色并经亮度夹逼算法实时校准深浅主题对比度，读取不可用时平滑回退 Fluent 蓝）、**翡翠绿（Emerald）**、**紫罗兰（Violet）** 与 **琥珀金（Amber）** 5 套强调色，全套令牌在浅色与深色表面均 100% 通过 WCAG AA（`≥ 4.5:1`）对比度测试。
- **轻量微描边与底边聚焦高光控件**：移除虚拟化列表逐卡 `DropShadowEffect` 重阴影，升级为 `1px` 微描边（深色模式采用顶部微高光垂直渐变 `CardBorderBrush`），列表滚动更轻快；全局输入框升级底部 `2px` 聚焦强调色指示线；统一分段切换器、拨动开关、下拉框、日期选择器、热键录入框、硬件监控悬浮窗、主题弹窗与通知横幅的 Fluent 圆角与微动效。

### ⚙️ Win11 双栏设置中心

- **工作区内嵌双栏布局**：告别局促的 `360px` 单列弹窗，升级为覆盖主工作区的 **Win11 双栏设置中心**——左侧提供「**常规 / 快捷键 / 硬件监控 / 数据与关于**」4 大分类锚点导航（窄窗口 `< 560px` 自动折叠为顶部横向分类胶囊栏），右侧采用分组 **Fluent 设置条目卡**连续排布。
- **双向联动与零焦点断层**：点击左栏分类直达对应设置分组，滚动右侧面板自动同步高亮左栏当前分类；所有设置控件始终保持在可见视觉树中，保障完整 Tab 循环与无障碍焦点可达性。

### ✅ 待办：去套娃子任务树与响应式右侧详情抽屉

- **三层紧凑降噪头部**：精简整合页眉工具行（标题日期 + 日历视图 / 全部收起）、一体式 Fluent 快输栏（内嵌优先级切换、自然语言输入框与更多面板开关）以及分段筛选与检索工具栏。
- **去套娃子任务树**：彻底告别“白卡套白卡 + 逐层缩小字号”的拥挤观感——各级子任务保持清晰统一字号（`LevelScale = 1.0`），根任务为 `1px` 微描边卡片，展开的子任务渲染为带左侧 `1.5px` 纵向树形导引线的紧凑圆角悬停行，完整保留勾选、优先级色条、截止与提醒胶囊、同级拖拽重排及右键菜单。
- **响应式右侧滑出详情抽屉**：
  - **宽窗口并排模式（`≥ 860px`）**：详情抽屉停靠右侧并自动推开待办列表，无全屏遮罩阻挡，可一边滚动浏览或点击切换左侧任务，一边编辑备注、截止时间与子任务。
  - **常规/窄窗口浮层模式（`< 860px`）**：自动切换为带轻遮罩的右侧滑出浮层抽屉，点击遮罩、`Esc` 或关闭按钮即可收起。

### 📝 笔记：Fluent 命令栏、三态视图切换器与阅读排版

- **单行清爽 Fluent CommandBar**：将原平铺换行的 10 个按钮重构为左侧高频主操作组（新建 / 打开 / 保存 / 大纲显隐）+ **`⋯ 更多` 浮层菜单**（整齐收纳最近文件、另存为、导出 HTML/PDF、跨文档检索 `Ctrl+Shift+F` 与清理孤儿图片），右侧配备直观的 **`[编辑 | 分屏 | 预览]` 三态分段视图切换器**（窄窗口自动禁用分屏并优雅回退）。
- **阅读器级 Markdown 排版**：单栏预览自动收敛至 `820px` 居中舒适阅读版心（分屏模式自动撑满右侧分栏）；代码块新增**语言题头顶栏与高对比一键复制胶囊按钮**（点击反馈 `✓`）；引用块升级 `Surface2` 柔和底衬与 `3px` 圆角强调色左竖条，优化标题层级分割线与圆角表格表头层次。

### ⚡ 启动器：搜索主导顶栏、`Alt+1..9` 键帽角标与双视图

- **搜索主导顶栏与双视图切换**：将跨分类模糊/拼音搜索框提升为顶栏视觉核心，右侧整合添加、排序、编辑/删除与 **`[⊞ 网格 | ☰ 列表]` 双视图切换按钮**（视图偏好持久化保存）。
- **网格磁贴 + 紧凑列表双形态 & 键帽微角标**：既可使用舒展的圆角微描边大磁贴网格，也可一键切换至 `42px` 高密度**紧凑列表视图**（同屏展示图标、名称与目标路径/参数摘要）；两种视图下前 9 项均展示精致低干扰的 **`Alt+1`..`Alt+9` 键帽微角标**，完整支持单击直启、管理员运行、拖拽调序与跨分类页签投递。

---

## English Release Notes

v1.3.0 delivers a full-project **Windows 11 Fluent UI Overhaul** with **seamless Windows 10 fallback** — built entirely on native .NET 9 + WPF + Win32 DWM with **zero third-party UI libraries**. Every surface has been redesigned: adaptive Mica / solid shell framing, 5 WCAG-verified accent color presets, a Win11 two-column Settings Center, a de-nested Todo subtask tree with a responsive split/overlay detail drawer, a Notes Fluent CommandBar with 3-state view switching and reader typography, and a search-first Launcher with `Alt+1..9` keycap badges and Grid/Compact List dual views. Verified by **650 passing automated tests** and zero Release build warnings.

### 🪟 Windows 11 Fluent Shell & Seamless Windows 10 Fallback

- **Three-tier adaptive backdrop (`Win11Backdrop`)**:
  - **Windows 11 22H2+ (transparency enabled)**: Enables native DWM **Mica** (`DWMSBT_MAINWINDOW`) and rounded window corners (`DWMWCP_ROUND`), updating live on OS theme or transparency changes.
  - **Windows 11 21H2 (or transparency disabled)**: Keeps native rounded corners and immersive dark caption attributes while falling back cleanly to a low-saturation `ShellBg` solid shell.
  - **Windows 10 (1809+)**: Gracefully falls back to a three-tier Fluent solid surface hierarchy with a crisp `1px` `WindowStroke` outer window border (automatically cleared to `0px` when maximized for edge-to-edge alignment).
- **Unified layered navigation shell**: Integrates the `44px` titlebar (rounded brand badge, keycap master-hotkey pill, and dual-OS safe `Segoe Fluent Icons / Segoe MDL2 Assets` pin/minimize/maximize/close controls) with a transparent `56px` left navigation rail (`⚙ Settings` anchored at the bottom and animated `3×16 px` active accent pill indicators), framing an opaque `12,0,0,0` top-left rounded `WorkspaceBorder` canvas.

### 🎨 5 WCAG-Verified Accent Color Presets & Fluent Controls

- **Built-in presets + live Follow System DWM accent**: Choose **Fluent Blue (default)**, **Follow System** (reads Windows DWM accent color live and applies automatic luminance clamping so light and dark surfaces strictly meet WCAG AA `≥ 4.5:1` contrast, falling back to Blue if unavailable), **Emerald**, **Violet**, or **Amber**.
- **1px micro-borders & bottom-accent inputs**: Replaces heavy per-card drop shadows on virtualized lists with `1px` micro-borders (including a subtle top-edge highlight vertical gradient `CardBorderBrush` in Dark mode) for smoother scrolling; adds `2px` bottom accent focus bars across text inputs and unifies segmented controls, toggles, combo boxes, `DateField`, `HotkeyBox`, `HardwareMonitorWindow`, `ThemeDialog`, and banners.

### ⚙️ Win11 Two-Column Settings Center

- **In-workspace two-column layout**: Replaces the narrow `360px` modal popup with an embedded **Win11 Settings Center** featuring 4 left-rail category anchors (**General / Shortcuts / Hardware HUD / Data & About**, collapsing into a compact horizontal pill bar below `560px` width) paired with grouped **Fluent Setting Cards** on the right.
- **Scroll-synced navigation & full focus reachability**: Clicking a category jumps directly to its section while scrolling automatically highlights the active category; all controls remain live in the visual tree for uninterrupted keyboard Tab cycling and accessibility.

### ✅ Todo: De-Nested Subtask Tree & Responsive Right Detail Drawer

- **Compact 3-row header**: Streamlines the title/date action row (Calendar & Collapse All), unified Fluent quick-input card (inline priority selector, natural-language input, and details toggle), and segmented filter/search bar.
- **De-nested subtask tree**: Eliminates nested card-in-card shadows and progressive font shrinking (`LevelScale = 1.0`). Root tasks render as crisp `1px`-bordered Fluent cards while expanded subtasks render as clean, full-legibility hover rows guided by a `1.5px` vertical tree line — preserving inline checkboxes, priority bars, due/reminder chips, drag-to-reorder, and context menus.
- **Responsive split / overlay right detail drawer**:
  - **Wide side-by-side split mode (`≥ 860px`)**: Docks the `372px` detail drawer alongside the task list without a blocking backdrop so you can scroll, check off, or click between tasks freely while editing details.
  - **Compact overlay drawer mode (`< 860px`)**: Automatically switches to a shadowed right slide-over drawer with a light dismiss mask.

### 📝 Notes: Fluent CommandBar, 3-State View Switcher & Reader Typography

- **Single-row Fluent CommandBar**: Consolidates primary actions (**New / Open / Save / Outline toggle**) with an in-tree **`⋯ More` flyout menu** (**Recent files / Save As / Export HTML & PDF / Cross-doc Search `Ctrl+Shift+F` / Clean orphan images**) on the left, paired with a **`[Edit | Split | Preview]` 3-state segmented view switcher** on the right.
- **Reader-grade Markdown typography**: Centers single-pane preview within a comfortable `820px` max reading column (expanding automatically in Split mode); upgrades fenced code blocks with a **language header bar and high-contrast copy pill (`✓` feedback)**, refines blockquotes (`Surface2` fill + `3px` accent bar), heading dividers, and rounded table headers.

### ⚡ Launcher: Search-First Header, `Alt+1..9` Keycap Badges & Dual View

- **Search-first top bar & persisted dual views**: Elevates cross-category fuzzy/Pinyin search into the primary header alongside Add, Sort, Edit/Delete, and a **`[⊞ Grid | ☰ List]` view switcher**.
- **Grid tiles + Compact List rows with keycap badges**: Switch freely between Fluent micro-bordered icon tiles and `42px` high-density **Compact List** rows (showing icon, title, and target path/arguments summary); both views render subtle **`Alt+1`..`Alt+9` keycap badges** on the first 9 visible items and support click-to-launch, Run as administrator, drag-to-reorder, and drag-to-category tabs.

---

### 📦 Download & Verification / 下载与校验

- **`JeffBox.exe`** *(Recommended / 推荐)* — Framework-Dependent single-file exe (~3.23 MB, `3,384,458 B`, requires .NET Desktop Runtime 9.x x64).
- **`JeffBox-SelfContained.exe`** — Compressed self-contained single-file exe (~63.02 MB, `66,079,368 B`, bundles .NET 9 runtime).
- **`JeffBox-SelfContainedFast.exe`** — Uncompressed self-contained single-file exe (~140.40 MB, `147,224,234 B`, fastest self-contained launch, low private RAM).
- **`JeffBox-Setup-1.3.0.exe`** — Per-user Windows installer (`%LOCALAPPDATA%\Programs\JeffBox`, if included in release assets).
- **`SHA256SUMS.txt`** — SHA-256 checksums for all release binaries.
