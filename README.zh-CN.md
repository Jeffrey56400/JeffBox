> **中文说明** · [English](README.md)

# JeffBox

> 一个 450KB 的单文件 Windows 桌面工具箱 —— 待办 · 笔记 · 快捷启动器，三合一。

![.NET 9](https://img.shields.io/badge/.NET-9-512BD4) ![WPF](https://img.shields.io/badge/UI-WPF-0078D4) ![License](https://img.shields.io/badge/License-Apache--2.0-blue) ![Platform](https://img.shields.io/badge/Platform-Windows-0078D6) ![Dependencies](https://img.shields.io/badge/dependencies-zero-green)

**Todo · Notes · Launcher — three desktop essentials in one lightweight exe.**

| 待办（浅色） | 快捷启动 |
|:-:|:-:|
| ![Todo](docs/screenshots/todo-light.png) | ![Launcher](docs/screenshots/launcher-light.png) |

| 笔记 · 阅读模式 | 笔记 · 深色主题 |
|:-:|:-:|
| ![Notes](docs/screenshots/md-preview.png) | ![Dark](docs/screenshots/md-dark.png) |

## 为什么是 JeffBox

- **一个 exe，双击即用**：.NET 9 + WPF 原生开发，零外部依赖，单文件发布约 450KB
- **数据 100% 留在本机**：所有内容保存在 `%APPDATA%\JeffBox`，无账号、无云同步、无遥测
- **常驻后台，随叫随到**：托盘常驻 + 四路全局热键（主热键呼出窗口，另可为待办 / 笔记 / 启动器各绑一个直达热键）
- **性能优先**：3.5MB+ 的 Markdown 文档秒开（流式分块渲染），长待办列表 UI 虚拟化，空闲内存占用低
- **深色 / 浅色主题 + 中英双语**，界面细节按现代桌面规范打磨（圆角卡片、覆盖式细滚动条、流畅动画）

## 功能一览

### ✅ 待办 Todo

- 任务树：子任务无限嵌套，默认展开，一键全部展开/收起
- 优先级（无/低/中/高，列表彩条标识）、截止时间、到点提醒（应用内横幅，支持**推迟 15 分钟 / 1 小时 / 明天**）
- **周期性重复待办**：每日 / 工作日 / 每周 / 每月，勾选完成后自动生成下一期
- 详情支持 Markdown-lite，可直接 `Ctrl+V` 粘贴图片（自动检测剪贴板空白图并提示）
- **搜索、排序与快捷筛选**：`Ctrl+F` 实时关键词搜索（标题 + 详情）、「今日 / 逾期」芯片筛选、按手动 / 优先级 / 截止时间 / 创建时间排序
- **月历视图**：当月日程格子直观展示，支持当日明细行内勾选与「＋ 在该日新建」
- 卡片右键菜单（优先级、重复周期、移入父级 / 提升为根任务）、同级拖拽调序、**删除 5 秒撤销（Undo）**与完整键盘工作流（`↑/↓/Space/Enter/Delete/Ctrl+N`）
- 列表 UI 虚拟化、列表级悬停异步图预览与托盘未完成数提示

### 📝 笔记 Notes（Markdown）

- 同屏编辑 ⇄ 预览切换，宽窗口支持**分屏实时预览**与**编辑⇄预览双向滚动同步**
- 双击 `.md` 文件可直接用 JeffBox 打开（可选注册文件关联，可随时还原）
- 完整语法：标题/表格/代码块（支持横向滚动）/引用/任务列表/有序无序列表（多层）/分割线/删除线/==高亮==/脚注/行内与块级数学公式
- 单遍扫描解析 + **预览块虚拟化**（`VirtualizingStackPanel`）与 $O(1)$ 大纲跳转（突破旧 30,000 块上限）；`>2 MB` 超大文件保持轻量只读预览，不撑爆编辑器
- **预览搜索与划词复制**：预览态（含 `>2 MB` 只读文件）支持 `Ctrl+F` 搜索，支持跨块划词选择与复制
- **编码保持与防丢保护**：自动探测并保留原编码与 BOM（UTF-8 无 BOM / 带 BOM / GB18030）原子写盘；支持未保存草稿自动暂存与崩溃恢复、外部修改检测横幅，以及剪贴板贴图自动存至文档同级 `assets/`
- **导出与跨文档检索**：支持单文档导出 HTML（浅/深色内联 CSS + Base64 图片）与打印 / PDF（`FlowDocument`）、文件夹级批量递归导出 HTML 与按需倒排索引跨文档全文检索（`Ctrl+Shift+F`）

### ⚡ 快捷启动 Launcher

- 磁贴墙：**单击即启动**，后台异步提取图标（含 `.lnk` / UNC 离线盘不卡 UI）、支持自定义图标与「恢复默认图标」
- **跨分类模糊与拼音首字母搜索**：呼出后直接打字即实时匹配名称/路径/拼音首字母，`↑↓` 选择、`Enter` 启动、`Esc` 清空
- **多目标支持**：支持程序、快捷方式、文件、文件夹、网址（`https://`）、系统协议（`ms-settings:`）与 `PATH` 命令，支持配置启动参数与工作目录
- **拖入即添加**、**多分类页签**（`＋` 新建，右键重命名/排序/删除，磁贴拖到页签跨分类移动）、拖动排序或按**启动频次自动排序**
- 记住上次停留的分类与排序方式，旧版平铺数据自动迁移

### 全局能力

- 轻量原生 Win32 托盘 + WPF 右键菜单（已移除 WinForms 依赖，可切换"关闭即退出"）、开机自启（可选）、命名管道单实例 IPC（支持连续打开多文件不丢）、工具页首次切入懒加载
- **可自定义全局热键**：设置中点输入框直接按组合即录入；注册失败时三层冲突识别——常见软件默认热键知识库（微信/QQ/钉钉/网易云/Snipaste 等，运行中的给强提示）→ **按键响应取证**（按下时哪个程序抢了前台就点名谁）→ 通用指引；系统保留组合（Alt+F4 等）自动拦截
- 日期选择器支持**年/月九宫格快速跳转**、排队式主题化弹窗（`ThemeDialog`）、动态主题无缝跟随切色与滚动轮转 `crash.log` 诊断日志
- 窗口状态记忆：位置/尺寸/最大化，多显示器拔插不丢窗口
- **在鼠标处打开**：热键、托盘或快捷方式呼出窗口时，出现在鼠标所在屏幕居中 / 鼠标指针旁边（设置可选，默认关闭）
- 笔记最近打开文档列表与导入前 JSON 预校验的全量 ZIP 备份/恢复

## 快速开始

**方式一：下载发布版**

每个版本提供两个下载：

- **`JeffBox-SelfContained.exe`**（163 MB）——**推荐大多数用户**：自带 .NET 运行时，无需安装任何东西，下载即用
- `JeffBox.exe`（455 KB）——轻量版：需已安装 .NET Desktop Runtime 9.x（多数 Win10/11 已自带或会自动提示安装）

**方式二：从源码构建**

```bash
git clone https://github.com/Jeffrey56400/JeffBox.git
cd JeffBox

# 调试运行
dotnet run

# 发布单文件 exe（约 450KB）
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

要求：.NET SDK 9.0+，Windows 10 1809+。

## 默认快捷键

| 操作 | 默认 | 说明 |
| --- | --- | --- |
| 呼出 / 隐藏窗口 | `Ctrl+Alt+T` | 主热键，可在设置中自定义任意组合 |
| 直达待办 / 笔记 / 启动器 | 未绑定 | 设置中按组合即录入，如 `Ctrl+Alt+D` |
| 待办：搜索 / 新建 / 导航 / 勾选 / 详情 / 删除 | `Ctrl+F / Ctrl+N / ↑↓ / Space / Enter / Del` | |
| 笔记：新建 / 打开 / 保存 / 编辑⇄预览 / 搜索 / 跨文档搜索 | `Ctrl+N / O / S / E / F / Shift+F` | 预览模式同样支持 `Ctrl+F` |
| 启动器：搜索 / 选择 / 启动 / 编辑 / 删除磁贴 | 直接输入 / `↑↓` / `Enter` / `F2` / `Del` | 单击磁贴即启动，`Esc` 清空搜索 |

## 数据与隐私

- 全部数据保存在本机 `%APPDATA%\JeffBox`（`todos.json` / `tools.json` / `settings.json` / `attachments\`），删除该文件夹即完全卸载数据
- 无网络请求、无遥测、无自动更新；唯一的外部行为是你主动打开链接
- 保存均使用「临时文件 + 原子替换」，断电/崩溃不会损坏数据；检测到损坏时自动备份 `.corrupt-*` 并停止覆盖写入

## 项目结构

```
JeffBox/
├── MainWindow.xaml(.cs) & MainWindow.*.cs  # 按职责拆分的 partial：壳/托盘/热键/设置/备份/IPC/待办/详情/日历/提醒/剪贴板
├── TodoViewModel.cs / TodoQuery.cs         # 待办树 ViewModel 与可单元测试的筛选/排序纯逻辑
├── TodoPreviewLoader.cs                    # 列表级共享悬停异步图片预加载与 LRU 缓存
├── MarkdownLite.cs                         # 单遍 Markdown 解析器与动态主题元素工厂
├── Models/TodoItem.cs                      # 任务树数据模型（支持周期重复与旧格式自动迁移）
├── Services/
│   ├── AtomicFile.cs / JsonContext.cs      # 临时文件原子替换写盘与 System.Text.Json 源生成
│   ├── TodoStorage.cs / LauncherStorage.cs # 防抖异步持久化、损坏保护（.corrupt-*）
│   ├── AppSettings.cs / AppPaths.cs        # 设置单实例、沙箱隔离与旧版数据迁移
│   ├── AppLog.cs / DataBackup.cs           # 轮转 crash.log 日志与预校验全量 ZIP 备份恢复
│   ├── TrayIcon.cs / SingleInstanceIpc.cs  # Win32 Shell_NotifyIconW 托盘与命名管道单实例 IPC
│   ├── Theme.cs / Loc*.cs                  # 动态主题资源注册 / 分区域中英双语词条
│   ├── HotkeyInfo.cs / IconExtract.cs      # 热键冲突知识库与有界异步 STA 图标缓存
│   ├── Pinyin.cs / LauncherTarget.cs       # 零依赖 GB2312 拼音首字母匹配与网址/协议/PATH 解析
│   ├── Md*.cs                              # 笔记编码 IO、贴图资产、草稿恢复、HTML/PDF 导出、目录索引
│   └── Attachments.cs                      # 待办图片附件（安全文件名校验、孤儿清理保护）
├── Views/
│   ├── MdToolView.* / MdBlockHost.cs / MdPreviewSelection.cs  # 笔记：虚拟化块预览、分屏对照、跨块划词复制
│   ├── LaunchToolView.*                    # 启动器：磁贴、模糊/拼音搜索、拖拽排序、多分类页签
│   ├── DateField.* / HotkeyBox.*           # 日期选择（年月九宫格跳转）与低级钩子热键录入框
│   └── ThemeDialog.cs                      # 排队式主题化弹窗
└── tests/JeffBox.Tests/                    # xUnit 回归测试套件（JEFFBOX_DATA 沙箱隔离）
```

## 技术亮点

- **单遍 Markdown 解析与块虚拟化**：`MarkdownLite.Parse()` 通过 `ReadOnlySpan<char>` 单遍扫描同时产出块流与大纲索引，`PreviewList` 结合 `VirtualizingStackPanel` 与 `MdBlockHost` 实现大文档流畅虚拟化及 $O(1)$ 大纲跳转（突破旧 30,000 块上限）
- **去 WinForms 原生托盘与命名管道 IPC**：自写 Win32 `Shell_NotifyIconW` 托盘 + WPF `ContextMenu` 彻底摆脱 WinForms/Drawing 依赖，配合命名管道单实例 IPC 与 `JsonSerializerContext` + `AtomicFile` 防抖原子落盘
- **热键系统的三层防御**：`RegisterHotKey` 失败 → 知识库匹配（常见软件默认热键 × 运行进程佐证）→ **按键响应取证**（低级键盘钩子记录按键分发前后的前台变化，真实点名占用者）——Windows 不提供热键占用方查询 API，这是无侵入的近似定位方案
- **零依赖中文拼音首字母匹配**：利用 GB2312 一级字区位与 `zh-CN` 拼音序（BCL `CodePagesEncodingProvider`）推算拼音首字母，无任何第三方包即可实现跨分类模糊快启
- **自定义标题栏与剪贴板防御链**：WindowChrome 最大化按 `SM_CXSIZEFRAME + SM_CXPADDEDBORDER` 补偿边距；剪贴板贴图优先读取 PNG 原始字节并检测 DIB 假透明与空白图

## Roadmap

- [x] 数据备份与恢复（全量 zip：待办 / 启动器 / 设置 / 附件）
- [x] 待办日历视图（含行内勾选与当日快捷新建）
- [x] 笔记大纲侧栏 + `Ctrl+F` 文内/预览搜索
- [x] 启动器磁贴图标自定义（含恢复默认图标）
- [x] 笔记 HTML / PDF 导出、分屏预览、批量导出与跨文档全文搜索
- [x] 待办关键词搜索/排序/快捷筛选、删除撤销、提醒推迟与周期性重复
- [x] 启动器跨分类模糊/拼音搜索与网址/协议/参数支持

欢迎在 Issues 提需求与反馈。

## 贡献

欢迎 PR。建议：改动附截图/复现步骤；新功能保持"零依赖 + 全本地"两条底线。

## License

[Apache-2.0](LICENSE) © 2026 Jeffrey56400
