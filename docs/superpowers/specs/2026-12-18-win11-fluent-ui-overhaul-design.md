# JeffBox Windows 11 Fluent UI 彻底焕新设计规格书（兼容 Windows 10）

- **日期**：2026-12-18
- **范围级别**：完整工程（Full Project UI Overhaul）
- **目标平台**：Windows 11（原生 Mica 云母 + DWM 圆角）与 Windows 10 1809+（Fluent 三阶实色分层 + 1px 精致窗口描边）
- **技术栈约束**：`.NET 9` (`net9.0-windows`) + 原生 `WPF` + 原生 Win32 (`dwmapi.dll` / `user32.dll`)，**零第三方 NuGet 依赖**

---

## 1. 背景与设计意图（Intent & The Why）

JeffBox 在演进至 v1.2 后，功能已覆盖树形待办（自然语言快输、日历、复盘、提醒）、流式 Markdown 笔记（分屏、大纲、跨文档检索、导出）、快捷启动器（多分类、拼音检索、`Alt+1..9` 直启）与独立硬件监控悬浮窗。但现有界面仍保留早期小工具的堆叠痕迹：

1. **窗口壳层割裂**：左侧 `52px` 深灰导航条与标题栏硬切，缺少现代桌面应用的层级包裹感；标题栏按钮混用普通字符（`—` / `✕`）与图标字体。
2. **表面与阴影体系陈旧**：卡片无描边、每张待办卡片挂载独立 `DropShadowEffect`（浅色偏厚重、深色下黑色阴影几乎不可见，且增加虚拟化列表渲染开销）；子任务采用“父白卡套子白卡 + `ScaleTransform` 逐层缩小字号”，多级展开时臃肿且字号失衡。
3. **头部与工具栏信息过载**：待办页顶部堆叠 4 层控件占去近 40% 高度；笔记页顶部 `WrapPanel` 平铺 10 个同色胶囊文字按钮，缺乏主次分组。
4. **浮层交互局促**：五路热键与十几项硬件监控配置全部塞进 `360px` 宽的单列滚动弹窗；待办详情以居中遮罩锁死整个窗口，无法边看任务列表边编辑备注或子任务。

**本次焕新的核心意图**：以 **Windows 11 Fluent Design** 为视觉主轴，对 JeffBox 进行从窗口壳层、材质令牌、控件模板到工具栏、子任务树、双栏设置中心与响应式详情抽屉的**彻底焕新**；同时在 **Windows 10**（或关闭系统透明效果的环境）下通过实色分层与 1px 边框实现零违和、零报错的优雅回退，彻底洗去“早期拼凑小工具”观感，打造像系统原生精品组件一样克制、利落的高频效率工具箱。

---

## 2. 目标、非目标与反目标（Goals, Non-Goals & Anti-Goals）

### 2.1 目标（Goals）
- **双系统原生壳层**：Win11 22H2+ 启用原生 DWM Mica 云母壳层与系统圆角；Win11 21H2 启用系统圆角与沉浸式边框；Win10 自动回退 Fluent 三阶实色分层与 `1px` 窗口外框描边。
- **一体式分层导航架构**：标题栏与左侧 `56px` 导航轨融为一体（外层 Base Layer），右侧主工作区包裹于带左上圆角（`12,0,0,0`）与 `1px` 描边的内嵌画布（Workspace Layer），`⚙ 设置` 沉底至左侧导航轨底部。
- **全面 Fluent 控件与色彩升级**：用 `1px` 微描边（深色模式顶边微高光）替代列表卡片重阴影；输入框引入聚焦态底部 `2px` 强调色指示线；分段器支持平滑滑动底块；支持 **跟随系统强调色 + 精选内置强调色预设**，且全套令牌通过 WCAG AA（`≥ 4.5:1`）对比度校验。
- **核心页面结构焕新**：
  - **待办页**：头部压缩降噪 + 子任务树“去套娃化”（父卡内纵向导引线 + 紧凑悬停行，取消字号缩放与嵌套卡片阴影）+ **响应式右侧滑出详情抽屉**（宽窗口并排推开、窄窗口浮层遮罩）。
  - **设置中心**：覆盖主工作区的 **Win11 双栏设置页**（左侧 4 大分类锚点导航 + 右侧分组横向设置条目卡）。
  - **笔记页**：顶部收敛为 **Fluent 命令栏**（高频图标短词按钮 + `⋯` 更多收纳浮层 + 右侧 `[编辑 | 分屏 | 预览]` 三态切换器），升级代码块顶栏、引用块与阅读行宽排版。
  - **启动器**：Fluent 微描边磁贴 + `Alt+1..9` 键帽微角标 + **`[大磁贴 ⇄ 紧凑列表]`** 双视图切换。
  - **硬件监控悬浮窗与公共弹窗**：统一圆角、微描边与状态点细节，保持零每帧分配。
- **双语与无障碍完整覆盖**：所有新增/调整文案同步覆盖 `zh` / `en` 词条，全部可交互控件具备 `Focusable`、`FocusVisualStyle` 与 `AutomationProperties.Name`。

### 2.2 非目标（Non-Goals）
- 不改动底层业务数据格式与核心算法（`todos.json`、`tools.json` 结构兼容，`TodoQuery`、`TodoQuickParse`、`MarkdownLite.Parse`、`HardwareMonitorService`、`SingleInstanceIpc` 核心逻辑不变，`settings.json` 仅以向后兼容默认值新增 UI 偏好字段）。
- 不新增联网、账号或跨设备同步功能。

### 2.3 反目标 / 红线（Anti-Goals）
- **严禁引入任何第三方 UI 库**（如 `WPF-UI`、`HandyControl`、`ModernWpf` 等），严守零外部依赖与框架依赖单文件 `~3MB` 量级。
- **严禁牺牲性能与内存基线**：不得破坏待办列表与 Markdown 预览的 `VirtualizingStackPanel` 虚拟化；不得在 `HardwareMonitorWindow` 每秒采样刷新路径中引入视觉树重建或每帧 GC 分配。
- **严禁在 Win10 下产生渲染瑕疵**：不得出现透明黑边、最大化溢出屏幕、缺失图标方块（豆腐块）或 DWM API 异常崩溃。
- **严禁破坏 WCAG 对比度与现有自动化回归能力**：所有主题与强调色组合必须满足 `≥ 4.5:1` 文本对比度。

---

## 3. 工程约束与现有代码/测试契约（Constraints & Invariants）

1. **图标字体双系统兼容契约**：
   - 全局 `IconFont` 为 `Segoe Fluent Icons, Segoe MDL2 Assets`。
   - 所有 UI 使用的字体图标码位**必须同时存在于 Win11 `Segoe Fluent Icons` 与 Win10 `Segoe MDL2 Assets`** 中。已验证安全共享码位清单：
     - 导航与标题栏：待办 `\uE73A`、笔记 `\uE70B`、启动器 `\uE71D`、设置 `\uE713`、置顶未激活 `\uE718` / 已置顶 `\uE840`、最小化 `\uE921`、最大化 `\uE922` / 还原 `\uE923`、关闭 `\uE8BB`、返回 `\uE72B`。
     - 工具栏与通用操作：新建/加号 `\uE710`、打开 `\uE8E5`、保存 `\uE74E`、更多 `\uE712`、搜索 `\uE721`、日历 `\uE787`、大纲/列表 `\uE8FD`、网格 `\uF0E2`（或 `\uE80A`）、复制 `\uE8C8`、打勾 `\uE73E`、删除 `\uE74D`、编辑 `\uE70F`、展开箭头 `\uE76C` / `\uE70D`、上下查找 `\uE74A` / `\uE74B`、清除关闭 `\uE711`、文件夹 `\uE8B7`、排序 `\uE8CB`、导出/分享 `\uEDE1`（或 `\uE72D`）、常规 `\uE770` / 热键 `\uE765` / 硬件监控 `\uE9D9` / 数据与关于 `\uE946`。
2. **`System.Text.Json` 源生成契约**：
   - `AppSettings` 由 `Services/JsonContext.cs` (`AppSettingsContext`) 源生成序列化。在 `AppSettings` 上新增的公开属性（如 `AccentColor`、`LauncherViewMode`）必须是基础类型（`string`）并带安全默认值，确保旧版 `settings.json` 反序列化平滑升级、未知/非法值自动归一化。
3. **现有 `Theme.cs` 与 `ThemeContrastTests` 兼容契约**：
   - 保留 `Theme.Palette` 与 `Theme.ColorPalette` 中全部既有资源键名称（`Bg`、`Card`、`SegCheckedBg`、`Surface2`、`Pill`、`Line`、`HoverBg`、`ChipBg`、`CalEmptyBg`、`CalTaskBg`、`TrackOff`、`ScrollThumb`、`TextMain`、`TextBody`、`TextSub`、`TextFaint`、`Accent`、`AccentHover`、`AccentPress`、`OnAccent`、`AccentDisabledBg`、`AccentDisabledFg`、`Danger*`、`Success`、`DueChip*`、`Overdue*`、`SubPill*`、`HighlightBg`、`FocusRing`、`OverlayMask`、`ShadowColor`、`AccentShadowColor`）。
   - 调整色值后，所有既有表面与文本组合在浅色与深色模式下仍须 `100%` 满足 `ThemeContrastTests` 的 `≥ 4.5:1` 断言及 `CalTaskBg` 亮度高于 `CalEmptyBg` 的断言。
4. **现有 UI 命名控件与焦点契约（保障 40+ 个 xUnit 测试平滑演进）**：
   - **`MainWindow`**：保留 `RootGrid`、`PinBtn`、`SettingsBtn`（类型仍为 `Button`，移至左侧导航轨底部）、`NavTodo`、`NavMd`、`NavLaunch`、`ToolHost`、`TodoView`、`SettingsOverlay`（`Grid`）、`DetailOverlay`（`Grid`）、`MoveOverlay`、`BannerHost`、`FirstRunGuideCard`、`UndoToast`（在 `RootGrid.Children` 中索引必须继续排在 `DetailOverlay` 之后）、`NewDetailsPanel`（保留 `MaxHeight="320"`）以及设置与详情内部所有既有业务控件 `x:Name`。
   - **设置中心焦点可达性铁律**：`SettingsOverlay` 打开（`ShowSettings()`）后，**右侧所有分类的设置控件必须同时处于视觉树可见状态（`Visibility.Visible`）**——双栏设置采用 **「左侧分类锚点栏 + 右侧连续分组滚动区（点击锚点平滑定位 + 滚动自动高亮左栏）」**，而非把非当前页设为 `Visibility.Collapsed`。原因：既符合现代桌面设置一气呵成的浏览习惯，又保证任何外部调用（如测试或跳转逻辑在 `ShowSettings()` 后直接对 `HkHwMonitor` 或 `OpenPosCombo` 调用 `.Focus()`）都能立即获得键盘焦点。
   - **`MdToolView`**：保留全部 18 个工具栏/操作按钮的 `x:Name`（`NewBtn`、`OpenBtn`、`RecentBtn`、`SaveBtn`、`SaveAsBtn`、`ExportBtn`、`SearchDocsBtn`、`CleanAssetsBtn`、`SplitBtn`、`ModeBtn` 等）作为 `MdToolView` XAML 命名域内的 `Button` 实例，均保持 `Focusable="True"`、非空 `FocusVisualStyle` 与 `AutomationProperties.Name`；当分屏激活（`MdSplit == true`）时，`SplitBtn.Foreground` 仍为绑定 `OnAccent` 颜色的 `SolidColorBrush`。

---

## 4. 技术路径对比与选型（Approaches）

在对话阶段评估了三种实现路径，**用户已确认选择路径 1**：

| 维度 | 路径 1（已选）：原生 Win32 DWM 适配 + 演进 `Theme.cs` 令牌 + 契约兼容 XAML 重构 | 路径 2：挂载 .NET 9 WPF 官方内置 `Fluent.xaml` + 局部覆盖 | 路径 3：主窗口开启 `AllowsTransparency="True"` 纯 XAML 自绘圆角与半透明 |
|---|---|---|---|
| **Win11 / Win10 表现** | Win11 获真 Mica 云母 + 原生 DWM 圆角；Win10 自动回退三阶实色 + `1px` 外框描边，最大化无溢出 | 控件样式偏通用，与自定义壳层和现有卡片风格割裂 | Win10 也有圆角，但**丢失 Win11 原生窗口贴靠分屏（Snap Layouts）和系统窗口动画** |
| **性能与体积** | 零外部依赖，体积基本不变（`~3MB`），去除了列表卡片重阴影后滚动更省 GPU | 资源字典庞大，冷启动解析与内存开销上升 | 大窗口分层透明合成在大文档/长列表滚动时明显掉帧 |
| **主题切换与测试兼容** | 完美继承 `Theme.cs` 冻结画刷毫秒级热切换，100% 兼容 `ThemeContrastTests` 与 40+ 回归测试 | 硬编码系统资源键与 `Theme.cs` / `ThemeContrastTests` 直接冲突，切色易闪烁 | 需额外处理边缘阴影裁切与混合 DPI 命中测试 |

---

## 5. 详细设计方案（Detailed Specification）

> 标记约定：**[用户拍板]** 为用户在对话中明确决定的方向；**[已确认提案]** 为设计讨论中提出并经用户确认的方案；**[实现者裁量]** 为留给实现阶段的细节空间。

### 5.1 窗口壳层与 Win11/Win10 双系统材质（`Services/Win11Backdrop.cs` + `MainWindow`）

- **[用户拍板] 视觉基调与双系统支持**：采用 Windows 11 Fluent 气质，同时完整兼容 Windows 10。
- **[已确认提案] 三级材质自适应策略**（新增 `Services/Win11Backdrop.cs`，纯 `dwmapi.dll` P/Invoke，提供内部测试钩子以便单测模拟各 OS 版本）：
  1. **Tier A — Windows 11 22H2+（Build ≥ 22621）且系统开启透明效果（`EnableTransparency != 0`）**：
     - 调用 `DwmSetWindowAttribute` 设置：
       - `DWMWA_USE_IMMERSIVE_DARK_MODE (20)` = `Theme.IsDark ? 1 : 0`
       - `DWMWA_WINDOW_CORNER_PREFERENCE (33)` = `DWMWCP_ROUND (2)`
       - `DWMWA_SYSTEMBACKDROP_TYPE (38)` = `DWMSBT_MAINWINDOW (2)`（Mica 云母）
     - `HwndSource.CompositionTarget.BackgroundColor = Colors.Transparent`，`WindowChrome.GlassFrameThickness = new Thickness(-1)`，主窗口根底色设为透明，使标题栏与左侧导航轨直接透出原生 Mica 云母材质；系统主题切换或 `EnableTransparency` 变更（`WM_SETTINGCHANGE`）时实时动态重刷。
  2. **Tier B — Windows 11 21H2（Build 22000..22620）或 Win11 关闭透明效果**：
     - 设置 `DWMWA_USE_IMMERSIVE_DARK_MODE` 与 `DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND`；
     - `WindowChrome.GlassFrameThickness = new Thickness(0)`，外层壳背景使用实色 `ShellBg`（带云母冷暖倾向的低饱和底色）。
  3. **Tier C — Windows 10（Build < 22000）**：
     - 不调用不支持的 DWM 属性（或对返回值做静默容错）；
     - `WindowChrome.GlassFrameThickness = new Thickness(0)`，外层壳使用实色 `ShellBg`，并在窗口最外层渲染 `1px` `WindowFrameBorder`（`BorderBrush="{DynamicResource WindowStroke}"`，窗口最大化时自动设 `BorderThickness="0"` 贴合屏幕边缘）。
- **[已确认提案] 一体式分层壳层结构**：
  - **默认窗口尺寸**：新安装默认尺寸升级为 `Width="680" Height="720"`，`MinWidth="480" MinHeight="540"`（已有 `settings.json` 保存过 `WinW/WinH` 的用户保持其记忆尺寸）。
  - **标题栏（高 `44px`）**：左侧为圆角品牌徽标（`24×24` 渐变/主色圆角块 + 精致勾号 `Path`）+ `JeffBox` 标题 + 键帽式热键徽章（`HotkeyPill`：`1px` 细描边 `CornerRadius="5"`）；右侧为统一 `Segoe Fluent Icons` 窗口控制组：`PinBtn`（`\uE718` / `\uE840`）、`MinBtn`（`\uE921`）、`MaxBtn`（`\uE922` / `\uE923`）、`WinCloseBtn`（`\uE8BB`，悬停 `#C42B1C` 红底白字）。
  - **左侧导航轨（宽 `56px`）**：背景透明（直接承接外层壳 Mica 或 `ShellBg`，彻底取消原深灰通顶色带）；顶部排列 `NavTodo`、`NavMd`、`NavLaunch` 三个 `44×40` 圆角导航项，**底部沉底放置 `SettingsBtn`（`⚙ \uE713`）**。
  - **导航激活指示条（Active Pill Indicator）**：每个选中导航项（或当 `SettingsOverlay` 打开时的 `SettingsBtn`）渲染 `SubtleFill` 圆角底衬 + 左侧居中 `3px × 16px` 主题色胶囊竖条（带 `140ms` 高度与透明度缓动）。
  - **内嵌圆角主工作区画布（`WorkspaceBorder`，位于 `Grid.Row="1" Grid.Column="1"`）**：
    - `Background="{DynamicResource Bg}"`（始终保持不透明实色！确保无论底层 Mica 壁纸如何变化，工作区内所有文字与卡片 100% 满足 WCAG 4.5:1 对比度）；
    - `CornerRadius="12,0,0,0"`，`BorderThickness="1,1,0,0"`，`BorderBrush="{DynamicResource Line}"`；最大化时底部/右侧无外露间隙。

### 5.2 Fluent 设计令牌、表面微描边与强调色体系（`Services/Theme.cs` & `App.xaml`）

- **[已确认提案] 三阶中性色与微描边（Light / Dark）**：
  - **浅色模式**：
    - `ShellBg`: `#EEF1F6`（外层壳实色回退）
    - `Bg`: `#F7F8FB`（工作区主画布）
    - `Card`: `#FFFFFF`（一级卡片表面）
    - `Surface2`: `#F1F3F9`（次级输入/内嵌块表面）
    - `Pill`: `#E9ECF4`（分段轨/胶囊底）
    - `Line`: `#E1E5F0`（常规 `1px` 卡片/分割描边）
    - `WindowStroke`: `#CFD5E4`（Win10 窗口 `1px` 外框描边）
  - **深色模式**：
    - `ShellBg`: `#14161D`（外层壳实色回退）
    - `Bg`: `#1A1D24`（工作区主画布）
    - `Card`: `#232732`（一级卡片表面）
    - `Surface2`: `#2A2F3C`（次级输入/内嵌块表面）
    - `Pill`: `#2C3140`（分段轨/胶囊底）
    - `Line`: `#363C4D`（常规 `1px` 描边）
    - `WindowStroke`: `#3A4052`（Win10 窗口 `1px` 外框描边）
    - 新增 `CardBorderBrush`（浅色为均匀 `#E2E6F0`，深色为从顶部 `#434A5E` 到底部 `#2F3545` 的垂直线性渐变画刷，呈现纯正 Win11 深色卡片顶边微高光质感）。
- **[已确认提案] 多强调色预设与跟随系统强调色**：
  - `AppSettings` 新增 `public string AccentColor { get; set; } = "blue";`，可选值：
    - `"blue"`（默认 Fluent 蓝）、`"system"`（读取 Windows 系统 `HKCU\Software\Microsoft\Windows\DWM\AccentColor` 或 `ImmersiveColorSet` 强调色，**经自动亮度夹逼算法校准**以确保在浅/深全部表面对比度严格 `≥ 4.5:1`，读取失败时回退 `"blue"`）、`"emerald"`（翡翠绿）、`"violet"`（紫罗兰）、`"amber"`（琥珀棕金）。
  - 所有内置预设与系统色夹逼输出必须通过单测验证 `Accent` / `AccentHover` / `AccentPress` / `OnAccent` / `AccentDisabled*` 全矩阵满足 `ThemeContrastTests` 全部阈值。
- **[已确认提案] 全局 Fluent 控件模板规范**：
  - **圆角尺度统一**：主工作区左上角 `12px`；浮层弹窗/抽屉 `12px`；列表卡片/设置条目卡/磁贴 `8px`；按钮/输入框/下拉框/菜单项 `6px`~`7px`。
  - **列表卡片去重阴影**：`CardStyle` 移除逐卡 `DropShadowEffect`，改用 `BorderBrush="{DynamicResource CardBorderBrush}" BorderThickness="1"` + 悬停平滑切换描边与底色；仅悬浮在空中的弹窗（`ContextMenu`、`ComboBox` 下拉、`PreviewPopup`、`BannerCard`、`ThemeDialog`、窄屏浮层抽屉）保留 `DropShadowEffect`。
  - **Fluent 底边高光输入框**：`MainInput`、`SearchInput`、`LaunchInput`、`NotesBox`、`HwNumericInput` 统一为 `1px` 四周描边 + 底部内嵌 `2px` 指示条（常态透明或深灰，键盘聚焦时切换为 `Accent`）。
  - **开关、下拉框、日期与热键框**：统一 `1px` `Line` 描边、`32px` 标准控件高度与悬停态微提亮（`HoverBg`）。

### 5.3 待办页（TodoView）、去套娃子任务树与右侧响应式详情抽屉

- **[用户拍板 + 已确认提案] 头部三层紧凑布局**：
  1. **第 1 层（页眉工具行）**：左侧横向或紧凑双行排布 `今日待办`（`20pt SemiBold`）与日期星期副文本；右侧放置带图标的 `[📅 日历]`（`CalendarViewBtn`）与 `[全部收起]`（`ToggleAllBtn`）按钮。
  2. **第 2 层（一体式 Fluent 快输栏）**：外层为一个统一的 `Card` 容器（`CornerRadius="8"`, `BorderThickness="1"`, 聚焦时底部 `2px` `Accent` 线），内部左侧内嵌 `PriorityBtn`（圆点+短文本）、中间为无边框透明 `InputBox`、右侧内嵌 `DetailsToggleBtn`（`更多`），容器外右侧或内侧紧贴主操作按钮 `AddBtn`（`＋ 添加`）。展开的 `NewDetailsPanel` 保持 `MaxHeight="320"`，内部字段采用紧凑网格排版。
  3. **第 3 层（分段与检索工具栏）**：左侧为圆角胶囊分段器（`FilterAll / FilterActive / FilterDone`），右侧为 `SearchBox` + `QuickTodayBtn / QuickUpcomingBtn / QuickOverdueBtn` 筛选胶囊 + `SortCombo`（窄宽窗口下通过自适应 Grid/Wrap 优雅排布，不挤压搜索框最小输入宽度）。
- **[已确认提案] 子任务树“去套娃化”渲染**：
  - 数据层与递归 `ItemsControl`（`TodoViewModel.Children`）保持 100% 不变。
  - `LevelScaleConverter` 调整为恒返回 `1.0`（不再随层级缩小字号导致深层子任务模糊难读；若已有单测断言 `LevelScaleConverter`，按新设计同步更新该转换器单测）。
  - `TodoCard` 模板根据 `Level`（`Level == 0` 根任务 vs `Level > 0` 子任务）切换视觉形态：
    - **`Level == 0`（根卡片）**：`Background="{DynamicResource Card}"`，`BorderBrush="{DynamicResource CardBorderBrush}"`，`BorderThickness="1"`，`CornerRadius="8"`，悬停时边框微亮；若存在展开的子任务，子任务列表区域上方有微弱间距并在左侧绘制柔和树形连接导引线。
    - **`Level > 0`（子任务行）**：`Background="Transparent"`，`BorderThickness="0"`，`CornerRadius="6"`，紧凑内边距（`Padding="8,5"`，`Margin` 按层级左缩进），左侧配 `1.5px` 纵向导引色条（`Line` 画刷），鼠标悬停该行时整行浮现 `HoverBg` 底色；勾选框、优先级细点/竖条、截止胶囊、展开箭头、悬停删除按钮、拖拽重排指示线（`DropLineTop` / `DropLineBottom`）及右键菜单全部原地生效。
- **[用户拍板] 响应式右侧滑出详情抽屉（`DetailOverlay`）**：
  - `DetailOverlay` 位于工作区 `Grid.Row="1" Grid.Column="1"`（在 `RootGrid.Children` 中保持位于 `UndoToast` 之前）。
  - 内部 `OverlayCard` 改为停靠右侧的抽屉面板（`HorizontalAlignment="Right"`, `VerticalAlignment="Stretch"`, `Width="372"`, `CornerRadius="10,0,0,10"`, 左侧与顶部/底部 `1px` `CardBorderBrush` 描边，打开时通过 `TranslateTransform.X` 从 `32 -> 0` 配合 `Opacity` 做 `160ms` `CubicEase` 滑入）。
  - **双模式响应式行为**（断点数阈值 `860px`）：
    - **宽屏并排模式（`MainWindow.ActualWidth ≥ 860` 且当前在待办页）**：`OverlayMask` 设为 `Opacity="0"` 且 `IsHitTestVisible="False"`，`TodoView` 动态设置右侧让位边距 `Margin="0,0,372,0"`，`OverlayCard` 不带重阴影而以 `1px` 左分割线作为并排分栏侧边栏——用户可在左侧自由滚动、勾选或直接点击另一条任务即时切换抽屉内容。
    - **常规/窄屏浮层模式（`MainWindow.ActualWidth < 860`）**：`TodoView` 保持全宽 `Margin="0"`，`OverlayMask` 启用轻遮罩（`IsHitTestVisible="True"`，点击遮罩关闭抽屉），`OverlayCard` 带左侧投影浮于列表之上，`Esc` 或右上角 `✕` 收起抽屉。

### 5.4 Win11 双栏设置中心（`SettingsOverlay`）

- **[用户拍板 + 已确认提案] 工作区内嵌双栏设置中心**：
  - 点击左侧导航轨底部的 `SettingsBtn`（`⚙`）切换打开/关闭 `SettingsOverlay`（占满 `Grid.Row="1" Grid.Column="1"` 工作区画布，与工作区同圆角 `12,0,0,0`，底色 `Bg`，保持 `KeyboardNavigation.TabNavigation="Cycle"`）。
  - **顶栏**：左侧 `[← 返回]` 按钮（复用或关联 `SettingsCloseBtn`，`Esc` 同样关闭并恢复打开前焦点）+ `设置` 大标题。
  - **双栏主体（宽 `≥ 560px` 时左右双栏；极窄窗口 `< 560px` 时左栏自动折叠为顶部横向分类胶囊条）**：
    - **左栏（宽 `152px`）**：4 个带 Fluent 图标与左侧 `3px` 激活竖条的分类导航按钮：
      1. **常规（General）**：语言、外观模式（浅色/深色/跟随系统）、**强调色（跟随系统 + 4 套内置色圆点选择器）**、关闭行为、开机自启、呼出位置、快捷启动自动隐藏、MD 文件关联。
      2. **快捷键（Shortcuts）**：主热键、待办/笔记/启动器直达热键（`HkMain`, `HkTodo`, `HkMd`, `HkLaunch`）。
      3. **硬件监控（Hardware HUD）**：悬浮窗总开关、悬浮窗热键（`HkHwMonitor`）、目标显示器、停靠锚点矩阵、坐标偏移与「解锁拖动定位」、透明度滑块、字号滑块、6 项指标开关胶囊、横/竖布局、刷新间隔与传感器状态诊断条。
      4. **数据与关于（Data & About）**：导出备份 / 导入恢复（含每日自动备份说明）、移除系统集成、版本与便携模式徽章、检查更新。
    - **右栏（连续分组滚动区）**：全部 4 组设置采用 **Win11 Settings 标准条目卡（Fluent Setting Card）**——每组有小节标题，每项为 `Card` 圆角横条（左侧标题 + 辅助灰字说明，右侧控件右对齐；复杂项如停靠位置/硬件指标采用上下结构卡片）。点击左侧分类平滑滚动至对应分组顶部；手动滚动右栏时通过滚动位置自动同步左侧当前高亮分类；**所有控件始终处于 `Visibility.Visible` 树中**，零焦点断层。

### 5.5 笔记页（MdToolView）Fluent 命令栏与阅读排版升级

- **[已确认提案] 顶部命令栏重构（`Views/MdToolView.xaml`）**：
  - 告别 10 个同色胶囊换行堆叠，重构为单行清爽的 **Fluent CommandBar**：
    - **左侧高频主操作组**（图标 + 精简文本，幽灵/轻底悬停按钮）：`NewBtn`（`\uE710 新建`）、`OpenBtn`（`\uE8E5 打开`）、`SaveBtn`（`\uE74E 保存`）、`OutlineToggleBtn`（`\uE8FD 大纲`，在大纲可用时一键显隐左侧大纲栏），以及 `MoreCommandsBtn`（`\uE712 更多 ▾`）。
    - **`⋯ 更多` 弹出菜单（`MoreCommandsPopup`）**：位于 `MdToolView` XAML 视觉树内的圆角 Fluent 浮层卡片，整齐收纳次级高频度较低的操作：`RecentBtn`（最近文件）、`SaveAsBtn`（另存为）、`ExportBtn`（导出 HTML/PDF）、`SearchDocsBtn`（跨文档检索 `Ctrl+Shift+F`）及分割线后的 `CleanAssetsBtn`（清理孤儿图片）——所有既有 `Button` 的 `x:Name`、事件与无障碍属性 100% 保留。
    - **右侧三态分段视图切换器**：胶囊轨道内并排 `[EditModeBtn (编辑) | SplitBtn (分屏) | ModeBtn (预览)]`。当前激活态呈现 `Accent` 背景 + `OnAccent` 前景文字（满足 `SplitBtn` 激活态 `OnAccent` 前景测试契约，且点击任一态直观直达，同时保留 `ModeBtn_Click` 切换逻辑兼容）。
  - **次行轻量状态条**：左侧显示文件路径（未保存时前置醒目圆点指示），右侧显示 `Ctrl+F` 文内搜索浮条（打开时）或轻量字数/行数统计摘要。
- **[已确认提案] Markdown 渲染质感升级（`MarkdownLite.cs`）**：
  - **舒适阅读版心**：单栏预览模式下，内容列表最大阅读宽度收敛至舒适版心（如 `MaxWidth="820"` 居中对齐，分屏模式下自动撑满右侧分栏）。
  - **代码块精致顶栏**：代码块外框采用 `Surface2` 底色 + `1px` `Line` 圆角边框；顶部带紧凑题头栏（左侧显示代码围栏语言名如 `csharp` / `powershell`，未标语言时显示 `code`；右侧常驻/悬停高对比度复制胶囊按钮，点击后短暂显示 `✓` 状态）。
  - **引用块、表格与标题**：引用块增加柔和 `Surface2` 底衬 + `3px` 圆角 `Accent` 左竖条；一级/二级标题优化行距与底部分割细线；表格外包圆角边框并区分表头底色。

### 5.6 启动器（LaunchToolView）Fluent 磁贴、键帽角标与双视图

- **[已确认提案] 搜索主导顶栏与双视图切换（`Views/LaunchToolView.xaml`）**：
  - **顶栏整合**：将跨分类模糊/拼音搜索框提升为顶栏视觉核心（左侧搜索图标、聚焦底部 `2px` `Accent` 线），右侧紧凑排布 `[＋ 添加]`（`AddBtn`）、`[排序]`（`SortBtn`）、`[编辑]` / `[删除]` 及 **`[⊞ 网格 | ☰ 列表]`** 视图切换按钮（持久化到 `AppSettings.LauncherViewMode`，默认 `"grid"`）。
  - **分类页签栏**：采用 Fluent 底部指示条/圆角胶囊页签样式，拖拽磁贴悬停页签时高亮 `Accent` 描边。
  - **网格磁贴视图（`grid`）**：`106×100` 圆角卡片（`Card` + `1px` `CardBorderBrush`），悬停时边框切换高亮色并微提亮底色；前 9 个磁贴右上角显示精致低干扰键帽微角标 `Alt+1`..`Alt+9`（`Pill` 底 + `TextFaint` 等宽小字）。
  - **紧凑列表视图（`list`）**：每项为 `42px` 高的全宽圆角行（`24×24` 图标 + 主标题 + 右侧灰字目标路径/协议摘要 + 最右侧 `Alt+1..9` 键帽角标），适合容纳大量工具的高密度分类，支持同样的单击启动、拖拽排序与右键菜单。

### 5.7 硬件监控悬浮窗与公共组件统一打磨

- **`HardwareMonitorWindow`**：保持 `SurfaceBorder`（`BitmapCache`）与 `ContentBorder` 双层零分配架构不变；非 `0%` 透明模式下采用更细腻的 Fluent 半透明亚克力感内高光边框与圆角胶囊（`CornerRadius="8"`），各指标组标签（`CPU`/`GPU`/`RAM`/`VRAM`/`NET`/`DISK`）与数值之间优化字重对比度与等宽对齐。
- **`ThemeDialog`、`DateField`、`HotkeyBox`、`BannerCard`、`UndoToast`**：统一圆角（`8px`~`12px`）、`1px` `CardBorderBrush` 描边与 `CubicEase` 缩放/位移微动效；`BannerCard` 升级为现代 Fluent 渐变/高对比通知横幅，确保深浅主题下按钮清晰易读。

---

## 6. 留给实现者的决策空间（Left to the Builder）

以下实现细节不影响产品功能与核心视觉决策，由实现者在编码与测试阶段自主择优处理：

1. **动画参数微调**：切页微位移淡入、抽屉滑入、导航指示条伸缩的具体时长（建议 `120ms`–`180ms` 区间）与缓动函数（`CubicEase` / `QuarticEase`），且在无窗口句柄的纯单元测试环境下应能瞬时或无阻塞完成。
2. **XAML 样式组织形式**：可将新增/重构的 Fluent 控件样式保留在 `App.xaml` / `MainWindow.xaml` 或拆分为 `Styles/*.xaml` 合并资源字典，前提是 `Application.Current.FindResource(...)` 对所有既有公开样式键（`AddBtn`、`DangerBtn`、`ChipBtn`、`GhostBtn`、`SegButton`、`SlimScrollBar` 等）保持根级可解析。
3. **Win11 最大化按钮 Snap Layouts 命中挂钩**：若通过 `WM_NCHITTEST` 对 `MaxBtn` 返回 `HTMAXBUTTON` 在部分 DPI 或鼠标捕获边界下影响 WPF `Click` 可靠性，实现者可优先保证 `MaxBtn` 点击与悬停 `100%` 稳定，无需强求 `HTMAXBUTTON` 拦截。
4. **像素间距与响应式断点微调**：各容器 `Padding` / `Margin` 在 `±2~4px` 范围内的视觉呼吸感校准，以及窄窗口下筛选胶囊的自动折行阈值。
