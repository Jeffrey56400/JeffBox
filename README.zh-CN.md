> **中文说明** · [English](README.md)

# JeffBox

> 一个约 3.2 MB 的单文件 Windows 桌面工具箱 —— 待办 · 笔记 · 快捷启动器，三合一。

![.NET 9](https://img.shields.io/badge/.NET-9-512BD4) ![WPF](https://img.shields.io/badge/UI-WPF-0078D4) ![License](https://img.shields.io/badge/License-Apache--2.0-blue) ![Platform](https://img.shields.io/badge/Platform-Windows-0078D6) ![Dependencies](https://img.shields.io/badge/dependencies-zero-green)

**Todo · Notes · Launcher — three desktop essentials in one lightweight exe.**

| 待办（浅色） | 快捷启动 |
|:-:|:-:|
| ![Todo](docs/screenshots/todo-light.png) | ![Launcher](docs/screenshots/launcher-light.png) |

| 笔记 · 阅读模式 | 笔记 · 深色主题 |
|:-:|:-:|
| ![Notes](docs/screenshots/md-preview.png) | ![Dark](docs/screenshots/md-dark.png) |

## 为什么是 JeffBox

- **一个 exe，双击即用**：.NET 9 + WPF 原生开发，零外部依赖，依赖框架单文件发布仅 **3.23 MB**
- **数据 100% 留在本机**：保存在 `%APPDATA%\JeffBox`（或**便携模式**下的 `<exe目录>\data\`），无账号、无云同步、无遥测、无自动联网更新
- **常驻后台，随叫随到**：托盘常驻 + 五路全局热键（主热键 + 待办 / 笔记 / 启动器直达热键 + 独立硬件监控悬浮窗开关），按窗口遮挡与前后台状态智能呼出/收起
- **性能优先**：3.5MB+ 的 Markdown 文档秒开（流式分块渲染），长待办列表 UI 虚拟化，依赖框架版本空闲私有内存仅 **28.75 MB**
- **Windows 11 Fluent 原生体验（无缝兼容 Win10）**：Win11 启用原生 DWM Mica 云母与系统圆角，Win10 自动回退 Fluent 三阶实色与 `1px` 精致描边；支持**浅色 / 深色 / 跟随系统主题**与 **5 套 WCAG AA 校验强调色预设（含跟随系统 DWM 强调色）**、**Win11 双栏设置中心**、中英双语与标题栏一键**窗口置顶（Pin，`Ctrl+Shift+T`）**

## 功能一览

### ✅ 待办 Todo

- **去套娃任务树与响应式右侧详情抽屉**：支持多级子任务嵌套（上限 16 层防栈溢出保护，持久化展开/折叠与一键全收起），采用统一字号与 `1.5px` 纵向树形导引线紧凑悬停行（零嵌套卡片重阴影）；点击任务滑出右侧详情抽屉（宽窗口 `≥ 860px` 自动进入**并排分栏模式**，窄窗口自动切换浮层遮罩）
- **快速输入自然语言解析**：输入框直接识别行内相对日期与时间（`今天` / `明天 15:00` / `后天` / `下周一..日`）、优先级（`!高` / `!中` / `!低` / `!p3..p1`）与重复周期（`每天` / `每个工作日` / `每周` / `每月`）
- 优先级（无/低/中/高，列表彩条标识）、截止时间、**提前量提醒**（准点 / 提前 5 分钟 / 15 分钟 / 30 分钟 / 1 小时；支持**推迟 15 分钟 / 1 小时 / 明天**、系统休眠唤醒即时补检；最小化或托盘时发系统气泡通知，点击直达详情）
- **周期性重复待办**：每日 / 工作日 / 每周 / 每月，勾选完成后自动生成下一期（保留附件与短月锚日；已编辑的下一期取消完成时走可撤销保护）
- 详情支持 Markdown-lite，**预览态支持点击勾选 `- [ ]` 任务复选框直接回写备注**（保留 `Ctrl+Z` 撤销栈）与**代码块悬停一键复制**，并支持 `Ctrl+V` 粘贴图片（智能区分富文本表格与纯图片剪贴板）
- **拼音与语法检索、排序与快捷筛选**：`Ctrl+F` 支持**中文拼音首字母/子序列匹配**（如 `bxfp` 搜「报销发票」）与空格组合算子（`#标签`、`!高`/`!p3..p0`、`has:img`、`has:sub`）、「**今日 / 近 7 天 / 逾期**」胶囊筛选、按手动 / 优先级 / 截止时间 / 创建时间排序，自动记忆视图状态
- **一键日报 / 周报复盘**：基于任务完成时间（`CompletedAt`）一键汇总已完成与待推进事项，直达笔记页生成结构化复盘 Markdown 或复制到剪贴板
- **月历视图**：当月日程格子直观展示，支持当日明细行内勾选与「＋ 在该日新建」
- 卡片右键菜单（优先级、重复周期、移入父级 / 提升为根任务）、同级拖拽调序、**删除 5 秒撤销（提示条 + `Ctrl+Z`）**与完整键盘工作流（`↑/↓/Space/Enter/Delete/Ctrl+Z/Ctrl+N`）
- 列表 UI 虚拟化、列表级悬停异步图预览与托盘未完成数提示

### 📝 笔记 Notes（Markdown）

- **Fluent 命令栏与三态视图切换**：顶部单行整合高频操作（新建 / 打开 / 保存 / 大纲显隐 + `⋯ 更多` 浮层收纳）与 **`[编辑 | 分屏 | 预览]` 三态分段切换器**；宽窗口支持**分屏实时预览**与**编辑⇄预览双向滚动同步**（自动记忆分屏与预览状态），单栏预览自动收敛至 `820px` 舒适阅读版心，编辑态亦支持直接拖入外部 `.md` / `.txt` 打开
- **交互式预览与阅读器排版**：预览态支持**直接点击 `- [ ]` 任务复选框联动回写源码**（基于局部选区替换保留编辑器 `Ctrl+Z` 撤销历史；只读或 `>2 MB` 文件自动禁用），**代码块配备语言题头顶栏与一键复制胶囊按钮**，引用块采用强调色圆角左竖条；安全白名单拦截可执行脚本相对链接，点击相对 `.md` / `.txt` 链接直接在应用内打开
- 可选 `.md` / `.markdown` 双击文件关联（全新安装默认关闭，可在设置中随时开启，路径随 exe 移动/改名自动自愈）
- 完整语法：标题/表格/CommonMark 多反引号代码围栏（支持横向滚动）/引用/多层缩进任务列表/有序无序列表（多层）/分割线/删除线/==高亮==/脚注/行内与块级数学公式
- 单遍扫描解析 + **预览块虚拟化**（`VirtualizingStackPanel`）与 $O(1)$ 大纲跳转（突破旧 30,000 块上限）；`>2 MB` 超大文件保持轻量只读预览，不撑爆编辑器
- **预览搜索与划词复制**：预览态（含 `>2 MB` 只读文件）支持 `Ctrl+F` 搜索，支持跨块划词选择与复制
- **编码保持与防丢保护**：自动探测并保留原编码与 BOM（UTF-8 无/带 BOM、UTF-16 LE/BE、UTF-32、GB18030）原子写盘；支持未保存草稿自动暂存与启动恢复提示（自动清理 ≥30 天过期草稿）、外部修改检测横幅、剪贴板贴图存至同级 `assets/`，以及手动「清理图片」（安全移入回收站，无回收站卷强制弹窗确认）
- **导出与跨文档检索**：支持单文档导出 HTML（浅/深色内联 CSS + Base64 图片）与打印 / PDF（`FlowDocument`）、文件夹级批量递归导出 HTML 与支持中英文前缀/子串匹配的跨文档全文检索（`Ctrl+Shift+F`，上限 2,000 文件 / 64 MB）

### ⚡ 快捷启动 Launcher

- **搜索主导顶栏、键帽角标与网格/列表双视图**：跨分类搜索框居中直达，支持 **`[⊞ 网格 | ☰ 列表]` 双视图持久化切换**（舒展圆角磁贴或高密度 `42px` 紧凑列表行）；**单击即启动**，前 9 项配备 **`Alt+1..9` 键帽微角标**支持键盘直启，支持右键或 **`Ctrl+Shift+Enter` 以管理员身份运行**、右键**打开文件所在位置**；后台按需异步提取图标（有界 STA 线程池空闲 60s 自动回收，离线网络盘不卡 UI）、支持自定义图标与「恢复默认图标」
- **启动后自动隐藏与 `Ctrl` 保留窗口**：默认启动程序后自动隐藏到托盘（可在设置 → 快捷启动中开关）；**按住 `Ctrl` 点击或按 `Enter` 启动**可临时保留窗口，方便连续启动多个应用
- **跨分类模糊与拼音首字母搜索**：呼出后直接打字即实时匹配名称/路径/拼音首字母，`↑↓` 选择、`Enter` 启动、`Esc` 清空
- **多目标支持**：支持程序、快捷方式、文件、文件夹、含环境变量路径（`%USERNAME%` 等）、网址（`https://`）、系统协议（`ms-settings:`）与 `PATH` 命令，支持配置启动参数与工作目录
- **拖入即添加**、**多分类页签**（`＋` 新建，右键重命名/排序/删除，磁贴拖到页签跨分类移动）、拖动排序或按**启动频次自动排序**（仅在启动成功后计数加一）

### 📊 硬件监控悬浮窗 Hardware Monitor

- **独立无边框、透明、鼠标穿透且始终置顶**：基于原生 Win32 扩展样式（`WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`）与 `WM_NCHITTEST` / `WM_MOUSEACTIVATE` 双重穿透保障，绝不抢占焦点、不遮挡后方点击拖拽、不出现在任务栏或 `Alt+Tab`，主窗口隐藏到托盘后依旧独立常驻桌面；**默认关闭时采用完全懒加载（零额外窗口、零后台采样、0 CPU）**
- **零外部依赖原生硬件遥测（CPU / GPU / 内存 / 显存 / 网速 / 磁盘）**：实时显示 **CPU 占用率与温度**、**GPU 占用率与温度**、**内存（RAM）占用率**、**显存（VRAM）占用率**、**实时下载/上传网速（NET `↓ / ↑`）** 与 **磁盘占用（DISK %）**；纯 .NET 9 + Win32 / COM / PDH / NVML 多级回退采集（CPU 温度：`HWiNFO SM2` → `LHM/OHM WMI` → `Intel ESIF PDH` → 节流原生 PDH `ThermalZone` → `ACPI`；GPU：`NVIDIA NVML` → 通用 `DXGI + WDDM 2.4+ D3DKMT + PDH` + 可选 `AMD ADL`；网速：原生 `iphlpapi.dll` `GetIfTable2` 物理网卡去重统计；磁盘：原生 `pdh.dll` 活动时间百分比 + 磁盘空间回退），无需管理员权限，并在设置页展示实时传感器来源诊断
- **自定义显示项、按需选择性采样与字体缩放**：支持在设置页独立勾选 **CPU / GPU / 内存 / 显存 / 网速 / 磁盘** 6 项指标（至少保留 1 项，横向模式自动维护智能分隔线，且**未勾选指标通过 `HwMetricMask` 完全跳过底层探针，零冗余采样开销**）；支持 **9–22 pt 字体大小**实时等比缩放（同步缩放列宽、内边距与行距，零裁切零抖动）
- **多显示器混合 DPI 精确定位与临时解锁拖动定位**：支持选择任意在线显示器（按设备名记忆，外接屏拔除时自动无缝回退主屏）、7 种停靠锚点（左上 / 顶中 / 右上 / 左下 / 底中 / 右下 / 自定义）、像素级 X/Y 偏移微调（±8 px 步进与直填），以及**一键「解锁拖动定位」**——临时解除鼠标穿透并展示虚线边框（`0%` 纯透明模式下自动补足抓手底衬），直接用鼠标拖到任意屏幕与位置后自动写入目标显示器与自定义坐标，点击「锁定穿透」、双击/右键悬浮窗、按 `Esc` 或关闭设置/最小化/隐藏到托盘均立即 100% 恢复鼠标穿透
- **丰富外观与一键开关**：支持 **0%–95% 背景透明度**（`0%` 纯透明浮字 + 锐利轮廓描边 / 半透明玻璃胶囊）、**横向条 / 竖向卡片**双布局、可调刷新间隔（`1s / 1.5s / 2s / 3s`）、温升/高负载阈值着色与深浅色/跟随系统主题实时联动，并可通过**独立全局快捷键**、托盘右键菜单或设置开关随时启停

### 全局能力

- 轻量原生 Win32 托盘 + WPF 右键菜单（零 WinForms 依赖；左键单击按主热键同款遮挡规则切换显示/隐藏，双击必呼出；右键菜单含工具页直达、硬件监控开关与设置；可切换"关闭即退出"）、**标题栏一键置顶（Pin，`Ctrl+Shift+T`，状态持久化）**、开机自启（与安装向导自启项自动双向同步）、命名管道单实例 IPC（含 `--quit` 优雅刷盘退出）、工具页懒加载
- **可自定义全局热键**：五槽位热键（主热键 + 待办/笔记/启动器直达热键 + 硬件监控悬浮窗开关）；注册失败时三层冲突识别（常见软件知识库 → **按键响应取证** → 系统保留组合拦截）
- **便携模式、手动检查更新与一键移除集成**：支持 exe 同目录 `JeffBox.portable` / `data\` 便携数据目录；设置 → 关于支持用户主动点击「检查更新」（完整 SemVer 2.0 比较）与「移除系统集成」（或命令行 `--unregister` / `--quit`）
- 日期选择器支持**年/月九宫格快速跳转**、**Win11 双栏设置中心**（4 大分类锚点与右侧连续 Fluent 设置卡双向滚动同步）、排队式主题化弹窗（`ThemeDialog`）、**浅色 / 深色 / 跟随系统主题 + 5 套强调色**无缝实时切色、全盘 Tab/焦点可达性与滚动轮转 `crash.log` 诊断日志
- 原生 `PerMonitorV2` + `longPathAware` 清单、多屏混合 DPI 自适应定位与热插拔回退保护、预校验全量 ZIP 备份/恢复及**每日静默滚动自动备份**（`backups\auto-yyyyMMdd.zip`，仅在数据变动时生成并默认保留最近 7 份）

## 快速开始

**方式一：下载发布版（或安装包）**

项目在 `Properties/PublishProfiles/` 下提供三种发布配置（**推荐 `FrameworkDependent`**）：

| 发布配置 | 产物文件名 | 体积 | 空闲私有内存 (`t=10s`) | 冷启动中位数 (5 次) | 适用说明 |
|---|---|---:|---:|---:|---|
| **`FrameworkDependent`** *(推荐)* | `JeffBox.exe` | **3.23 MB** (`3,384,458 B`) | **28.75 MB** | **508 ms** | **推荐大多数用户**：共享系统 .NET Desktop Runtime 9.x，体积最小、私有内存最低、启动最快 |
| **`SelfContainedFast`** | `JeffBox-SelfContainedFast.exe` | 140.40 MB (`147,224,234 B`) | 32.30 MB | 519 ms | 未压缩自包含单文件：自带运行时，避免堆内解压，内存与热盘启动速度接近 FD |
| **`SelfContained`** | `JeffBox-SelfContained.exe` | 63.02 MB (`66,079,368 B`) | 145.65 MB | 1384 ms | 压缩自包含单文件：离线下载体积较小，但运行时解压程序集进私有堆（比 FD 多占 116.9 MB 私有内存）且启动较慢 |

*实测环境：Windows 11 x64，`JEFFBOX_DATA` 隔离沙箱，各测 5 次启动至 `WaitForInputIdle`：`FD` 5 次为 `1079.0 / 501.1 / 495.3 / 523.4 / 508.1 ms`；`SCFast` 为 `1836.7 / 494.8 / 523.1 / 518.9 / 507.2 ms`；`SC` 为 `2107.4 / 1423.5 / 1384.3 / 1321.3 / 1316.2 ms`。*

- **推荐选择 `JeffBox.exe`（`FrameworkDependent`）**：需本机已安装 .NET Desktop Runtime 9.x（未安装时系统会提示安装，或通过下方安装包引导）。
- **安装包（`installer/JeffBox.iss`）**：Inno Setup 脚本默认将 `FrameworkDependent` 版安装到 `%LOCALAPPDATA%\Programs\JeffBox`，创建开始菜单快捷方式，未检测到 .NET 9 Desktop Runtime 时弹窗询问是否前往官方下载页，并在升级安装与卸载前自动通过 `JeffBox.exe --quit` 优雅刷盘退出托盘实例、卸载时调用 `--unregister`（配合原生注册表回退清理）彻底移除集成项。
- **完整性校验**：通过 `scripts/publish.ps1` 构建时会自动生成 `SHA256SUMS.txt` 校验清单（附加 `-RefreshRepoArtifacts` 可同步刷新 `publish\` 与 `publish-sc\`）。

**方式二：从源码构建与发布**

```powershell
git clone https://github.com/Jeffrey56400/JeffBox.git
cd JeffBox

# 调试运行
dotnet run

# 运行单元测试
dotnet test tests/JeffBox.Tests/JeffBox.Tests.csproj

# 使用 PublishProfile 发布单文件 exe
dotnet publish TodoApp.csproj -p:PublishProfile=FrameworkDependent -o out/fd
dotnet publish TodoApp.csproj -p:PublishProfile=SelfContained -o out/sc
dotnet publish TodoApp.csproj -p:PublishProfile=SelfContainedFast -o out/sc-fast

# 或一键打包全部三种版本 + SHA256SUMS.txt（默认输出到 $env:TEMP\jeffbox-publish）
./scripts/publish.ps1
```

要求：.NET SDK 9.0+，Windows 10 1809+。

## 默认快捷键与呼出规则

| 操作 | 默认 | 说明 |
| --- | --- | --- |
| 呼出 / 隐藏窗口 | `Ctrl+Alt+T` | 主热键：隐藏、最小化、非前台或被遮挡 ≥25% 时置前呼出；已在最前且未被遮挡时隐藏到托盘 |
| 直达待办 / 笔记 / 启动器 | 未绑定 | 设置中绑定：未在最前时切页并置前；已在最前但在其他页时切页；已在最前且在当前页时隐藏到托盘（同时收起设置/详情浮层） |
| 开关硬件监控悬浮窗 | 未绑定 | 设置 → 硬件监控悬浮窗中绑定（也可通过托盘右键菜单一键开关）：即时启停独立鼠标穿透桌面监控 HUD |
| 窗口内切换工具页 / 窗口置顶 | `Ctrl+1 / Ctrl+2 / Ctrl+3` 或 `Ctrl+Tab` · `Ctrl+Shift+T` | 在待办 / 笔记 / 启动器之间快速切换；`Ctrl+Shift+T` 切换窗口始终置顶（Pin） |
| 待办：搜索 / 新建 / 导航 / 勾选 / 详情 / 删除 / 撤销 | `Ctrl+F / Ctrl+N / ↑↓ / Space / Enter / Del / Ctrl+Z` | 支持拼音首字母、`#标签`、`!高`、`has:img`、`has:sub` 检索与自然语言快输 |
| 笔记：新建 / 打开 / 保存 / 编辑⇄预览 / 搜索 / 跨文档搜索 | `Ctrl+N / O / S / E / F / Ctrl+Shift+F` | 预览模式支持 `Ctrl+F`、点击勾选任务复选框与代码块悬停复制 |
| 启动器：搜索 / 直启 / 启动 / 管理员运行 / 保留窗口 / 编辑 / 删除 | 直接输入 / `Alt+1..9` / `Enter` / `Ctrl+Shift+Enter` / `Ctrl+单击` 或 `Ctrl+Enter` / `F2` / `Del` | 默认启动后自动隐藏；按住 `Ctrl` 启动可保留窗口；`Esc` 清空搜索 |

## 数据、隐私与便携模式

- **默认存储**：数据保存在 `%APPDATA%\JeffBox`（`todos.json` / `tools.json` / `settings.json` / `attachments\`）。全新安装（`settings.json` 不存在）时界面语言自动跟随系统 UI 语言（`zh*` → 中文，其余 → 英文），且 `.md` 文件关联默认**关闭**。
- **便携模式**：在 `JeffBox.exe` 同目录放置空文件 `JeffBox.portable` 或建立 `data\` 文件夹即可开启便携模式——全部数据保存在 `<exe目录>\data\`，跳过旧版 `TodoApp` 迁移，并在「设置 → 关于」显示 **便携模式** 标识。（环境变量 `JEFFBOX_DATA` 优先级最高，用于沙箱测试隔离。）
- **零后台联网**：无遥测、无自动更新。除你主动打开的链接外，唯一的网络请求是在「设置 → 关于」主动点击 **检查更新**（单次请求 GitHub Releases API，超时 10 秒，发现新版时提示前往下载）。
- **系统集成与彻底清理**：若启用了开机自启、`.md` 关联或右键「打开方式」，移动或重命名 `JeffBox.exe` 后会在启动时自动自愈 `HKCU` 注册表路径；点击设置中的 **移除系统集成** 或执行 `JeffBox.exe --unregister` 可一键清理全部 `HKCU` 注册表项（不删除任何用户数据）。
- **防损坏保护**：全部写入采用「临时文件 + 原子替换」；JSON 损坏时每个文件最多保留 5 份 `.corrupt-*` 备份并进入只读保护（弹出提示确认重置前绝不覆盖原文件）。

## 项目结构

```
JeffBox/
├── app.manifest                            # 原生 PerMonitorV2 DPI 感知与 longPathAware 应用程序清单
├── MainWindow.xaml(.cs) & MainWindow.*.cs  # 按职责拆分的 partial：壳/托盘/热键/设置/硬件监控/备份/IPC/待办/详情/日历/提醒/剪贴板
├── TodoViewModel.cs / TodoQuery.cs / TodoQuickParse.cs # 待办树 VM、拼音/#标签/近7天查询复盘引擎与自然语言快输解析器
├── TodoPreviewLoader.cs                    # 列表级共享悬停异步图片预加载与 LRU 缓存
├── MarkdownLite.cs                         # 单遍 Markdown 解析器与动态主题元素工厂
├── Models/TodoItem.cs                      # 任务树数据模型（重复周期、折叠状态与旧格式迁移）
├── Properties/PublishProfiles/             # FrameworkDependent / SelfContained / SelfContainedFast 发布配置
├── Services/
│   ├── AtomicFile.cs / JsonContext.cs      # 原子替换写盘、过期 .tmp 清理与 System.Text.Json 源生成
│   ├── TodoStorage.cs / LauncherStorage.cs # 防抖异步持久化与 CorruptBackups 保护
│   ├── AppSettings.cs / AppPaths.cs        # 设置单实例、损坏只读保护、便携模式与沙箱路径
│   ├── CorruptBackups.cs / DataBackup.cs   # 损坏备份轮转（保留 5 份）与预校验全量 ZIP 备份恢复
│   ├── SystemIntegration.cs / UpdateChecker.cs # HKCU 路径自愈 / --unregister 与手动检查更新
│   ├── ShutdownCoordinator.cs / WindowZOrder.cs # 可单测关闭状态机、Z 序呼出决策与多屏 DPI 边界计算
│   ├── TrayIcon.cs / SingleInstanceIpc.cs  # Win32 Shell_NotifyIconW 托盘与命名管道单实例 IPC
│   ├── Theme.cs / Win11Backdrop.cs / Loc*.cs # Fluent 设计令牌、5 套强调色预设、Win11 云母/Win10 回退与中英双语词条
│   ├── HotkeyInfo.cs / IconExtract.cs      # 热键冲突知识库与按需可回收 STA 图标 LRU 缓存
│   ├── Pinyin.cs / LauncherTarget.cs       # 零依赖 GB2312 拼音首字母匹配与网址/协议/PATH 解析
│   ├── Md*.cs                              # 笔记编码 IO、草稿恢复、assets 回收站清理、HTML/PDF 导出、有界目录索引
│   ├── HardwareMonitorService.cs / *Probe.cs / MonitorPlacement.cs # 零依赖多级硬件/网速/磁盘遥测引擎（含 HwMetricMask 按需采样）与多屏混合 DPI 停靠/拖动反算定位
│   └── Attachments.cs                      # 待办图片附件（安全文件名校验与孤儿清理）
├── Views/
│   ├── MdToolView.* / MdBlockHost.cs / MdPreviewSelection.cs  # 笔记：虚拟化块预览、分屏对照、跨块划词复制
│   ├── LaunchToolView.*                    # 启动器：磁贴、模糊/拼音搜索、拖拽排序、多分类页签
│   ├── HardwareMonitorWindow.xaml(.cs)     # 独立透明、鼠标穿透、全局置顶硬件监控悬浮窗（字号缩放、智能分隔线、临时解锁拖动、零每帧分配）
│   ├── DateField.* / HotkeyBox.*           # 日期选择（年月九宫格跳转）与低级钩子热键录入框
│   └── ThemeDialog.cs                      # 排队式主题化弹窗
├── scripts/publish.ps1                     # 一键生成 FD / SC / SCFast 与 SHA256SUMS.txt（默认输出到 $env:TEMP）
├── installer/JeffBox.iss                   # Inno Setup 安装脚本（%LOCALAPPDATA%\Programs\JeffBox、卸载 --unregister）
├── .github/workflows/build.yml             # GitHub Actions CI：构建、测试与 PublishProfile 产物上传
└── tests/JeffBox.Tests/                    # xUnit 回归测试套件（JEFFBOX_DATA 沙箱隔离）
```

## 技术亮点

- **单遍 Markdown 解析与块虚拟化**：`MarkdownLite.Parse()` 通过 `ReadOnlySpan<char>` 单遍扫描同时产出块流与大纲索引，`PreviewList` 结合 `VirtualizingStackPanel` 与 `MdBlockHost` 实现大文档流畅虚拟化及 $O(1)$ 大纲跳转
- **去 WinForms 原生托盘与命名管道 IPC**：自写 Win32 `Shell_NotifyIconW` 托盘 + WPF `ContextMenu` 彻底摆脱 WinForms/Drawing 依赖，配合命名管道单实例 IPC 与 `JsonSerializerContext` + `AtomicFile` 防抖原子落盘
- **热键三层冲突诊断与遮挡感知呼出**：`RegisterHotKey` 失败 → 知识库匹配 → **按键响应取证**；呼出时结合前台属主与 Z 序遮挡判定（≥25%）决定置前还是隐藏
- **零依赖中文拼音首字母匹配**：利用 GB2312 一级字区位与 `zh-CN` 拼音序（BCL `CodePagesEncodingProvider`）推算拼音首字母，无任何第三方包即可实现跨分类模糊快启
- **混合 DPI 与剪贴板防御链**：WindowChrome 最大化按目标显示器 `GetSystemMetricsForDpi` 补偿边距；剪贴板贴图优先读取 PNG 原始字节并检测 DIB 假透明与空白图
- **零依赖原生硬件遥测与鼠标穿透悬浮窗**：不引入任何第三方硬件监控库或内核驱动，直接以 `GetSystemTimes` / `GlobalMemoryStatusEx` / `GetIfTable2` / 动态加载 `nvml.dll` / `DXGI` / `D3DKMT` / 原生 `pdh.dll` / `HWiNFO SM2` 多级安全回退采样（支持 `HwMetricMask` 按需跳过隐藏指标并对笔记本 EC 节流保护），悬浮窗通过 `WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` + `WM_NCHITTEST` 实现纯透明鼠标穿透、临时解锁跨屏拖拽与零视觉树分配原地刷新

## Roadmap

- [x] 数据备份与恢复（全量 zip：待办 / 启动器 / 设置 / 附件）
- [x] 待办日历视图（含行内勾选与当日快捷新建）
- [x] 笔记大纲侧栏 + `Ctrl+F` 文内/预览搜索
- [x] 启动器磁贴图标自定义（含恢复默认图标）
- [x] 笔记 HTML / PDF 导出、分屏预览、批量导出与跨文档全文搜索
- [x] 待办关键词搜索/排序/快捷筛选、删除撤销、提醒推迟与周期性重复
- [x] 启动器跨分类模糊/拼音搜索与网址/协议/参数支持
- [x] 便携模式、Inno Setup 安装脚本、CI 自动构建流水线、手动检查更新与 `--unregister` / `--quit` 优雅清理
- [x] v1.2：近 7 天筛选 + 拼音/`#标签`算子检索、自然语言快输、提前量提醒、日报/周报复盘、预览交互复选框与代码复制、窗口置顶 + 跟随系统主题、每日静默滚动备份与启动器 `Alt+1..9` / 管理员运行
- [x] 独立鼠标穿透硬件监控悬浮窗（CPU / GPU 占用率与温度、RAM / VRAM、实时网速与磁盘占用、自定义显示项与按需采样、9–22 pt 字体缩放、临时解锁鼠标拖动定位、多显示器混合 DPI 精确定位、0%–95% 透明度、横/竖布局与独立全局热键）
- [x] v1.3：Windows 11 Fluent UI 彻底焕新与 Win10 无缝回退（原生 Mica 云母 / 实色三阶分层、5 套 WCAG 强调色预设与系统 DWM 强调色夹逼、Win11 双栏设置中心、待办去套娃子任务树与响应式右侧详情抽屉、笔记 Fluent 命令栏 + 三态视图切换 + 阅读排版、启动器搜索顶栏 + `Alt+1..9` 键帽角标 + 网格/紧凑列表双视图）

欢迎在 Issues 提需求与反馈。

## 贡献

欢迎 PR。建议：改动附截图/复现步骤；新功能保持"零依赖 + 全本地"两条底线。

## License

[Apache-2.0](LICENSE) © 2026 Jeffrey56400
