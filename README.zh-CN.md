> **中文说明** · [English](README.md)

# JeffBox

> 本地 Windows 工具箱，集待办、Markdown 笔记与快捷启动于一体。

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4) ![WPF](https://img.shields.io/badge/UI-WPF-0078D4) ![License](https://img.shields.io/badge/License-Apache--2.0-blue) ![Platform](https://img.shields.io/badge/Platform-Windows-0078D6) ![Dependencies](https://img.shields.io/badge/dependencies-zero-green)

**[下载 JeffBox 1.5.0](https://github.com/Jeffrey56400/JeffBox/releases/tag/v1.5.0)** · [版本说明](docs/release-notes-v1.5.0.md) · [升级与恢复](docs/upgrade-1.5.0.md) · [验收记录](docs/verification-v1.5.0.md)

Windows x64 推荐使用[离线安装包](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/JeffBox-Setup-1.5.0.exe)。免安装可选 [Fast 版](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/JeffBox-SelfContainedFast.zip)。两者均自带 .NET 10 桌面运行时。

**[外观、排期和校对指南](docs/refine-1.4.0.md)** · 可预览五种底色和面板样式。排期会尝试调整任务顺序，文件快看会对齐插入和删除的行，离线转写可以试听后采纳本机备选。同步更新了磁盘、任务与硬件趋势视图。

**[查找、核对和撤销指南](docs/polish-1.4.0.md)** · 在工具页按 `Ctrl+F` 找按钮，笔记里按 `Ctrl+H` 预览替换。“时间与容量”支持多选待办一起试排，指南也列出了 20 项工具的常用操作。

**[工作台与连续操作指南](docs/studio-1.4.0.md)** · 1.5.0 可从收件箱或桌面投递资料，接着核对报价、制作图解或打包交付。工具箱右上角的“工作台”可返回未完成的编辑、查看空档、恢复项目现场或查找设置。

**[工具箱使用指南](docs/toolbox-1.4.0.md)** · 从主窗口侧栏、托盘或 `Ctrl+K` 搜索进入。20 项按需加载的工具可跟踪长任务、核对文件与表格、钉住窗口局部、制作图文说明、临时与手机互传，也能管理票据和借还。

1.5.0 还提供[速记收件箱、即时计算、项目模板、排期与专注周报](docs/inbox-1.4.0.md)，并包含[项目工作区、清单提取、计划用时、启动项整理和线路检查](docs/projects-1.4.0.md)。

按 `Ctrl+Alt+J` 全局速记，按 `Ctrl+K` 搜索任务、笔记、启动项与工作区并预览选中项。点击搜索框下方的范围可直接筛选，再点一次恢复全部结果。也可输入 `t:`、`n:`、`a:`、`w:` 或 `>`。可用 `q:` 找速记、用 `=` 直接计算。全局搜索热键可在设置中单独绑定。

托盘右键 →「统一搜索」默认使用迷你窗，Esc 可直接收起。全局搜索热键由你选定。主窗内仍用 `Ctrl+K` 打开完整窗口。选中任务后按 `Ctrl+Enter` 快速完成或重新打开。新增智能清单、时间线拖动、工作区预检、外观预览、更新线路详情和按项恢复。[查看完整用法](docs/upgrade-1.4.0.md#搜索快捷操作)

| 迷你搜索 | 智能清单 |
|:-:|:-:|
| ![托盘搜索](docs/screenshots/v1.4-actions-mini.png) | ![按关键词和状态自动筛选](docs/screenshots/v1.4-actions-filtered.png) |

| 待办（浅色） | 快捷启动 |
|:-:|:-:|
| ![输入时预览日程](docs/screenshots/v1.4-refine-entry.png) | ![常用栏自动去重示例](docs/screenshots/v1.4-refine-smart.png) |

| 笔记 · 阅读模式 | 笔记 · 深色主题 |
|:-:|:-:|
| ![Notes](docs/screenshots/md-preview.png) | ![Dark](docs/screenshots/md-dark.png) |

## 为什么是 JeffBox

- **单文件运行**。使用 .NET 10 与 WPF，应用本身无需第三方运行时包。提供自带 .NET 的离线版本。
- **本地数据**。待办与配置保存在 `%APPDATA%\JeffBox`，便携模式保存在程序旁的 `data\`。无账号、云同步或遥测，自动检查更新默认关闭。
- **托盘常驻**。可为主窗口、待办、笔记、启动器、统一搜索、速记和硬件监控分别指定全局热键。
- **批量加载和虚拟化**。待办按批统计，笔记按需创建可见预览块和大纲条目。
- **Windows 原生外观**。Win11 可用云母材质和系统圆角，Win10 使用实色分层与 1px 描边。支持浅色、深色、跟随系统、8 套强调色和自定义十六进制色值。

## 1.5.0 常用操作

| 场景 | 操作 |
|---|---|
| 全局速记 | `Ctrl+Alt+J`，或点标题栏的笔。可保存待办或独立 Markdown 笔记，`Esc` 暂存。 |
| 今日安排 | 查看下一项和完成环，点击勾号完成或撤销。右键计时按钮设置时长，点击启动或暂停番茄钟。 |
| 专注与复盘 | 点击待办页右上角的专注条按钮收起主窗，旁边的方格按钮打开年度热力图。 |
| 阅读 | 笔记中按 `F11`，滚动时显示进度并突出当前章节。点关联待办按钮可返回任务。 |
| 常用快捷方式 | 默认隐藏当前分类已有的应用。分类页点「常用栏」切换到完整显示、保留固定项或隐藏。右键已固定项可调整固定顺序。 |
| 先看时间再保存 | 输入 `14:35 项目评审` 后，列表和速记显示今天，时间线显示所选日期。可切换提醒或按原文保存。 |
| 找回靠后的结果 | 统一搜索优先展示精确匹配。点「更多结果」或按 `Ctrl+↓` 继续加载。查笔记时每个文件只占一行。 |
| 硬件趋势 | 设置 → 硬件监控 → 最近 60 秒趋势。默认关闭。 |
| 恢复数据 | 打开设置 → 数据与关于 → 数据恢复中心。可查看快照、导出副本、重试保存、找回暂存草稿和删除过的任务。 |
| 找回任务 | 删除后可立即按 `Ctrl+Z`。回收站默认保留 7 天，在恢复中心可以关闭后续回收。 |
| 从会议笔记创建任务 | 编辑模式选中文字，按 `Ctrl+Shift+Enter`，或从更多菜单转成待办。任务详情可以回到原文或重新关联移动过的文件。 |
| 批量启动 | 在启动器中打开工作区，组合已有快捷方式，设置次序和每项延迟。可停止后续启动或只重试失败项。 |
| 磁盘读数 | 悬浮窗 `DISK` 表示活动时间，探针不可用时 `USED` 表示系统盘已用容量。 |
| 检查新版 | 打开设置 → 数据与关于 → 检查更新。可开启每日检查或关闭备用线路。下载和安装各需确认。 |

## 功能一览

### ✅ 待办 Todo

- **今日时间线**。在待办右上角点「时间线」，按周查看每天的日程、逾期和未排期事项。输入 `14:35 项目评审` 安排到选中日期。点击任务标题打开详情，右侧计时按钮可以开始专注。[查看操作与截图](docs/upgrade-1.4.0.md#今日时间线)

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

- **专注启动**。点「专注」显示最多六个常用应用，按固定顺序优先展示。连续启动时数字位置保持稳定。可在下方继续上次打开的应用、笔记和工作区，也可以在「设置 → 常规」暂停或清空本机的快捷启动记录。
- **限定搜索范围**。在「已固定」或「最近启动」中搜索只返回该范围的应用。点「搜全部」保留关键词并切回全局搜索。
- **分类侧栏**。点「侧栏」可浏览全部应用、固定项、最近启动和分类数量。窄窗口自动改用横向标签和范围菜单。点「分类」回到原有布局。[查看启动器截图](docs/upgrade-1.4.0.md#快捷启动与工作区)

- **网格和列表** 共用应用原图标，悬停或选中时显示底色。网格按窗口宽度自动排列，列表同时显示路径与参数。切换视图保留选中项，关闭后记住布局。
- **键盘启动**。按住 `Alt` 查看当前前 9 项的序号，按 `Alt+1` 到 `Alt+9` 直接启动。悬停或选中单项时也能看到它的快捷键。
- 单击启动。右键可以打开文件位置，或使用 `Ctrl+Shift+Enter` 以管理员身份运行。图标在后台按需提取，可自定义或恢复默认图标。
- **启动后自动隐藏与 `Ctrl` 保留窗口**：默认启动程序后自动隐藏到托盘（可在设置 → 快捷启动中开关）；**按住 `Ctrl` 点击或按 `Enter` 启动**可临时保留窗口，方便连续启动多个应用
- **跨分类模糊与拼音首字母搜索**：呼出后直接打字即实时匹配名称/路径/拼音首字母，`↑↓` 选择、`Enter` 启动、`Esc` 清空
- **多目标支持**：支持程序、快捷方式、文件、文件夹、含环境变量路径（`%USERNAME%` 等）、网址（`https://`）、系统协议（`ms-settings:`）与 `PATH` 命令，支持配置启动参数与工作目录
- **拖入即添加**、**多分类页签**（`＋` 新建，右键重命名/排序/删除，磁贴拖到页签跨分类移动）、拖动排序或按**启动频次自动排序**（仅在启动成功后计数加一）

### 📊 硬件监控悬浮窗 Hardware Monitor

- **独立无边框、透明、鼠标穿透且始终置顶**：基于原生 Win32 扩展样式（`WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`）与 `WM_NCHITTEST` / `WM_MOUSEACTIVATE` 双重穿透保障，绝不抢占焦点、不遮挡后方点击拖拽、不出现在任务栏或 `Alt+Tab`，主窗口隐藏到托盘后依旧独立常驻桌面；**默认关闭时采用完全懒加载（零额外窗口、零后台采样、0 CPU）**
- **零外部依赖原生硬件遥测（CPU / GPU / 内存 / 显存 / 网速 / 磁盘）**：实时显示 **CPU 占用率与温度**、**GPU 占用率与温度**、**内存（RAM）占用率**、**显存（VRAM）占用率**、**实时下载/上传网速（NET `↓ / ↑`）** 与 **磁盘占用（DISK %）**；纯 .NET 10 + Win32 / COM / PDH / NVML 多级回退采集（CPU 温度：`HWiNFO SM2` → `LHM/OHM WMI` → `Intel ESIF PDH` → 节流原生 PDH `ThermalZone` → `ACPI`；GPU：`NVIDIA NVML` → 通用 `DXGI + WDDM 2.4+ D3DKMT + PDH` + 可选 `AMD ADL`；网速：原生 `iphlpapi.dll` `GetIfTable2` 物理网卡去重统计；磁盘：原生 `pdh.dll` 活动时间百分比 + 磁盘空间回退），无需管理员权限，并在设置页展示实时传感器来源诊断
- **自定义显示项、按需选择性采样与字体缩放**：支持在设置页独立勾选 **CPU / GPU / 内存 / 显存 / 网速 / 磁盘** 6 项指标（至少保留 1 项，横向模式自动维护智能分隔线，且**未勾选指标通过 `HwMetricMask` 完全跳过底层探针，零冗余采样开销**）；支持 **9–22 pt 字体大小**实时等比缩放（同步缩放列宽、内边距与行距，零裁切零抖动）
- **多显示器混合 DPI 精确定位与临时解锁拖动定位**：支持选择任意在线显示器（按设备名记忆，外接屏拔除时自动无缝回退主屏）、7 种停靠锚点（左上 / 顶中 / 右上 / 左下 / 底中 / 右下 / 自定义）、像素级 X/Y 偏移微调（±8 px 步进与直填），以及**一键「解锁拖动定位」**——临时解除鼠标穿透并展示虚线边框（`0%` 纯透明模式下自动补足抓手底衬），直接用鼠标拖到任意屏幕与位置后自动写入目标显示器与自定义坐标，点击「锁定穿透」、双击/右键悬浮窗、按 `Esc` 或关闭设置/最小化/隐藏到托盘均立即 100% 恢复鼠标穿透
- **丰富外观与一键开关**：支持 **0%–95% 背景透明度**（`0%` 纯透明浮字 + 锐利轮廓描边 / 半透明玻璃胶囊）、**横向条 / 竖向卡片**双布局、可调刷新间隔（`1s / 1.5s / 2s / 3s`）、温升/高负载阈值着色与深浅色/跟随系统主题实时联动，并可通过**独立全局快捷键**、托盘右键菜单或设置开关随时启停

### 全局能力

- 轻量原生 Win32 托盘 + WPF 右键菜单（零 WinForms 依赖；左键单击按主热键同款遮挡规则切换显示/隐藏，双击必呼出；右键菜单含工具页直达、硬件监控开关与设置；可切换"关闭即退出"）、**标题栏一键置顶（Pin，`Ctrl+Shift+T`，状态持久化）**、开机自启（与安装向导自启项自动双向同步）、命名管道单实例 IPC（含 `--quit` 优雅刷盘退出）、工具页懒加载
- 所有七个全局热键均可自定义。录制时检查槽位冲突，注册失败会显示原因。
- 便携模式、手动和定期更新检查、移除系统集成，支持 `--unregister` 和 `--quit`。
- 日期选择器支持**年/月九宫格快速跳转**、**Win11 双栏设置中心**（4 大分类锚点与右侧连续 Fluent 设置卡双向滚动同步）、排队式主题化弹窗（`ThemeDialog`）、**浅色 / 深色 / 跟随系统主题 + 8 套强调色**无缝实时切色、全盘 Tab/焦点可达性与滚动轮转 `crash.log` 诊断日志
- 原生 `PerMonitorV2` + `longPathAware` 清单、多屏混合 DPI 自适应定位与热插拔回退保护、预校验全量 ZIP 备份/恢复及**每日静默滚动自动备份**（`backups\auto-yyyyMMdd.zip`，仅在数据变动时生成并默认保留最近 7 份）

## 快速开始

**下载 1.5.0 · Windows x64**

只需选择一个版本。安装版优先使用安装包升级。首次使用免安装版时，解压 Fast ZIP 后直接运行其中的程序。[升级与备份指南](docs/upgrade-1.5.0.md)

[全部附件](https://github.com/Jeffrey56400/JeffBox/releases/tag/v1.5.0) · [历史版本](https://github.com/Jeffrey56400/JeffBox/releases) · [1.4.0 版本说明](docs/release-notes-v1.4.0.md)

| 构建配置 | 文件 | 适用场景 |
|---|---|---|
| 推荐安装包 | [`JeffBox-Setup-1.5.0.exe`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/JeffBox-Setup-1.5.0.exe) | 自带 .NET 10，安装后运行 Fast 版。 |
| FrameworkDependent | [`JeffBox.exe`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/JeffBox.exe) | 体积最小，需安装 .NET Desktop Runtime 10 x64。 |
| SelfContainedFast | [`JeffBox-SelfContainedFast.exe`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/JeffBox-SelfContainedFast.exe) | 自带运行时，无需安装 .NET，优先考虑启动速度。 |
| Fast 压缩包 | [`JeffBox-SelfContainedFast.zip`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/JeffBox-SelfContainedFast.zip) | 解压后得到同一份 Fast 程序，下载体积更小。 |
| SelfContained | [`JeffBox-SelfContained.exe`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/JeffBox-SelfContained.exe) | 自带压缩运行时，离线下载体积较小。 |

- 默认安装在 `%LOCALAPPDATA%\Programs\JeffBox`。安装向导提供快捷方式和登录自启选项。希望免安装时，下载一个自带运行时的 EXE 即可。
- 安装版通过新版离线安装包升级。免安装 Fast 版优先下载 `JeffBox-SelfContainedFast.zip`，校验压缩包和内部 EXE。旧版清单缺少压缩包时仍可使用完整 EXE。发布目录包含 [`SHA256SUMS.txt`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/SHA256SUMS.txt) 和 [`latest.json`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.5.0/latest.json)。

**从源码构建与发布**

```bash
git clone https://github.com/Jeffrey56400/JeffBox.git
cd JeffBox

# Run locally
dotnet run

# Run tests
dotnet test tests/JeffBox.Tests/JeffBox.Tests.csproj

# Publish single-file builds
dotnet publish TodoApp.csproj -p:PublishProfile=FrameworkDependent -o out/fd
dotnet publish TodoApp.csproj -p:PublishProfile=SelfContained -o out/sc
dotnet publish TodoApp.csproj -p:PublishProfile=SelfContainedFast -o out/sc-fast

# Build all profiles and generate the update feed
powershell.exe -NoProfile -File ./scripts/publish.ps1
```

源码构建需要 Windows x64 和 .NET 10 SDK。可用 `dotnet --version` 确认当前 SDK。测试默认在隔离数据目录中运行，剪贴板使用内存测试对象。

## 默认快捷键与呼出规则

| 操作 | 默认 | 说明 |
| --- | --- | --- |
| 快速记录 | `Ctrl+Alt+J` | 全局可用，可在设置中修改或停用。 |
| 沉浸阅读 | `F11` | 进入或退出阅读模式。 |
| 统一搜索 | `Ctrl+K` | 用 ↑ ↓ 选择结果，按 Enter 打开，按 Ctrl+Enter 执行选中项的快捷操作。托盘可单独打开迷你窗。 |
| 笔记转待办 | `Ctrl+Shift+Enter` | 在笔记编辑区选中文字后触发。 |
| 呼出 / 隐藏窗口 | `Ctrl+Alt+T` | 在前台且未被明显遮挡时隐藏，否则置前。 |
| 直达待办 / 笔记 / 启动器 | 未绑定 | 设置中绑定：未在最前时切页并置前；已在最前但在其他页时切页；已在最前且在当前页时隐藏到托盘（同时收起设置/详情浮层） |
| 开关硬件监控悬浮窗 | 未绑定 | 设置 → 硬件监控悬浮窗中绑定（也可通过托盘右键菜单一键开关）：即时启停独立鼠标穿透桌面监控 HUD |
| 窗口内切换工具页 / 窗口置顶 | `Ctrl+1 / Ctrl+2 / Ctrl+3` 或 `Ctrl+Tab` · `Ctrl+Shift+T` | 在待办 / 笔记 / 启动器之间快速切换；`Ctrl+Shift+T` 切换窗口始终置顶（Pin） |
| 待办：搜索 / 新建 / 导航 / 勾选 / 详情 / 删除 / 撤销 | `Ctrl+F / Ctrl+N / ↑↓ / Space / Enter / Del / Ctrl+Z` | 支持拼音首字母、`#标签`、`!高`、`has:img`、`has:sub` 检索与自然语言快输 |
| 笔记：新建 / 打开 / 保存 / 编辑⇄预览 / 搜索 / 跨文档搜索 | `Ctrl+N / O / S / E / F / Ctrl+Shift+F` | 预览模式支持 `Ctrl+F`、点击勾选任务复选框与代码块悬停复制 |
| 启动器：搜索 / 直启 / 启动 / 管理员运行 / 保留窗口 / 编辑 / 删除 | 直接输入 / `Alt+1..9` / `Enter` / `Ctrl+Shift+Enter` / `Ctrl+单击` 或 `Ctrl+Enter` / `F2` / `Del` | 默认启动后自动隐藏；按住 `Ctrl` 启动可保留窗口；`Esc` 清空搜索 |

## 数据、隐私与便携模式

- **默认存储**：数据保存在 `%APPDATA%\JeffBox`（`todos.json` / `tools.json` / `settings.json` / `attachments\`）。全新安装（`settings.json` 不存在）时界面语言自动跟随系统 UI 语言（`zh*` → 中文，其余 → 英文），且 `.md` 文件关联默认**关闭**。
- **便携模式**：在 `JeffBox.exe` 同目录放置空文件 `JeffBox.portable` 或建立 `data\` 文件夹即可开启便携模式——全部数据保存在 `<exe目录>\data\`，跳过旧版 `TodoApp` 迁移，并在「设置 → 关于」显示 **便携模式** 标识。（环境变量 `JEFFBOX_DATA` 优先级最高，用于沙箱测试隔离。）
- **更新网络行为**。默认只在手动检查时联网。开启自动检查后，成功检查间隔至少 24 小时。检查使用 GitHub API、发布页校验清单和仓库的 `updates` 分支。启用备用线路时可访问 jsDelivr，并在下载直连失败后尝试 gh-proxy.com、ghfast.top。中继只提供公开文件。程序会以独立获取的 SHA-256 核对下载，校验失败不安装。
- **备份范围**。数据目录中的待办、启动器、设置、草稿、回收记录及附件纳入备份。外部笔记、同目录的 `assets` 和启动器目标文件需单独保存。升级前请保留旧版副本。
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
│   ├── SystemIntegration.cs / UpdateChecker.cs # HKCU 路径自愈 / --unregister 与多路更新
│   ├── ShutdownCoordinator.cs / WindowZOrder.cs # 可单测关闭状态机、Z 序呼出决策与多屏 DPI 边界计算
│   ├── TrayIcon.cs / SingleInstanceIpc.cs  # Win32 Shell_NotifyIconW 托盘与命名管道单实例 IPC
│   ├── Theme.cs / Win11Backdrop.cs / Loc*.cs # Fluent 设计令牌、8 套强调色预设、Win11 云母/Win10 回退与中英双语词条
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
- [x] v1.4.0 集成恢复中心、任务回收站、统一搜索、笔记转待办与回链、工作区、多路更新和 .NET 10。
- [x] v1.5.0 增加收件箱、工作台、20 项工具和外观微调，改进排期、文稿对比、大分类启动器及备用更新线路。
欢迎在 Issues 提需求与反馈。

## 贡献

欢迎 PR。建议：改动附截图/复现步骤；新功能保持"零依赖 + 全本地"两条底线。

## License

[Apache-2.0](LICENSE) © 2026 Jeffrey56400
