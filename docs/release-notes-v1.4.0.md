# JeffBox v1.4.0

**Windows x64** · [下载离线安装包](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.4.0/JeffBox-Setup-1.4.0.exe) · [免安装 Fast 版](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.4.0/JeffBox-SelfContainedFast.exe) · [SHA-256 校验清单](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.4.0/SHA256SUMS.txt)

从 1.3.0 升级时，先备份数据并正常退出旧程序，再选择上面任一版本。两者都自带 .NET 10 桌面运行时。1.4.0 直接读取已有的任务、笔记设置和启动项，保留原有布局。

[图文使用说明与恢复步骤](https://github.com/Jeffrey56400/JeffBox/blob/v1.4.0/docs/upgrade-1.4.0.md) · [测试与性能记录](https://github.com/Jeffrey56400/JeffBox/blob/v1.4.0/docs/verification-v1.4.0.md) · [完整变更](https://github.com/Jeffrey56400/JeffBox/compare/v1.3.0...v1.4.0)

| 托盘迷你搜索 | 快捷启动大图标 |
|:-:|:-:|
| ![迷你搜索](https://raw.githubusercontent.com/Jeffrey56400/JeffBox/v1.4.0/docs/screenshots/v1.4-actions-mini.png) | ![快捷启动](https://raw.githubusercontent.com/Jeffrey56400/JeffBox/v1.4.0/docs/screenshots/v1.4-actions-large.png) |

## 快捷操作与日常使用

- 右键托盘可单独呼出迷你搜索。主窗口的 **Ctrl+K** 保持完整搜索。选中结果可直接完成待办、改期、固定启动项或把笔记命中行转为带回链的待办，最近一步支持撤销。
- 保存关键词、状态、时间范围和排序为智能清单。按住时间线中的任务标题拖到周历或时间尺可重新排期，按 Shift 可细调到 5 分钟。
- 工作区支持检查失效目标、重新关联、跳过本次步骤和按需复用已有窗口。全局搜索沿用已有热键偏好，不自动注册新按键。
- 外观预览可调整主题、图标大小、间距、紧凑布局和阅读纸张。F11 阅读模式还支持正文宽度与额外段落间距。低性能模式关闭装饰阴影和非必要过渡。
- 恢复中心支持按项找回副本。更新线路详情记录域名、耗时、失败类别、断点续传和校验状况。
- 修复慢索引导致回车选中新建、动态排序切换数字目标、网址误去重以及跨入口时分解析不一致。统一搜索在可用时短暂复用笔记索引。

## 开始使用

- **Ctrl+Alt+J** 打开全局速记。支持新建待办和独立 Markdown 文件，Esc 保留输入。原有全局热键优先，可以在设置中更改或关闭速记热键。
- 今日卡片显示下一项和完成进度。可以收起至桌面专注条、撤销刚才的完成、右键选择番茄钟时长，或通过年度热力图查看任务完成日期。
- 搜索可以预览选中项，窄窗口自动改用下方摘要。笔记中按 **F11** 进入沉浸阅读，查看当前章节与进度，打开关联待办。
- 快捷启动新增常用栏，支持跨分类固定。工作区按行刷新启动进度，停止后保留之前失败的项目，方便单独重试。
- 设置中可选 8 套强调色、自定义色值、低性能模式和紧凑待办。可选的硬件趋势图复用最近 60 秒的采样，不额外启动采样器。

- 按 **Ctrl+K** 搜索任务、笔记、程序和工作区。用 `t:`、`n:`、`a:`、`w:` 分别限定范围，输入 `>` 搜索命令。设置里还可绑定独立的全局搜索热键。
- 在笔记编辑区选中文字，按 **Ctrl+Shift+Enter** 创建待办。支持识别截止时间、优先级和重复周期。任务详情可回到笔记，文件移动后能重新关联。
- 启动器新增**工作区**。把已有启动项按顺序组合，按需设置 0 到 60 秒的等待时间。失效项会单独标记，可只重试失败项。
- 打开**设置 → 数据与关于 → 数据恢复中心**，查看写入状态，预览自动快照、导出副本、找回暂存笔记或恢复已删除任务。任务回收站默认保留 7 天，原有 5 秒撤销仍可用。

## 本轮细节改进

- **快捷启动**在宽窗口合并搜索与操作栏。常用栏默认自动去重，可切换到保留固定项、完整显示或隐藏，窄窗通过星形按钮选择。已固定项可单独排序，不改变分类内的手动顺序。专注页连续启动时数字位置保持稳定。
- **搜索**优先展示精确结果，已完成待办有独立标记。点击「更多结果」或按 `Ctrl+↓` 继续查看。笔记按文件去重，可匹配文件名、预览摘要或定位到正文命中行。分类侧栏可在「已固定」「最近启动」内检索，保留关键词切回全部应用。
- **待办与速记**在提交前显示日期与提醒状态，可按原文保存。只写时分时不自动开启提醒，列表与速记采用今天，时间线采用选中日期。时间线的进度环与日程采用同一统计范围。
- **退出和更新**在窗口关闭并完成退出回调后再切换程序文件。保存失败时先取消关闭，再显示提示。取消退出会保留草稿和硬件监控状态。

## 三种可选布局

- 快捷启动新增「专注」和「侧栏」。专注页显示最多六个去重后的常用应用和最近记录。侧栏提供跨分类的全部应用、已固定、最近启动和分类计数，窄窗口自动切换为横向标签。
- 待办新增「时间线」。选择日期后可输入 `14:35 项目评审` 创建日程，也可查看之前逾期及未排期事项、进入任务详情或开始专注。
- 保留原有默认布局。可通过页面上方的按钮手动切换，也可按 **Ctrl+K** 后输入 `> 专注启动`、`> 分类侧栏`、`> 分类标签` 或 `> 今日时间线`。快捷启动最近记录可在「设置 → 常规」暂停或清空。

## 窗口和快捷启动

- 统一搜索、快速记录、年度热力图、工作区、数据恢复中心和笔记冲突对比使用同一套标题栏。深色模式下，窗口顶部跟随主窗口配色。
- 搜索框下的范围支持点击，切换时保留关键词。再次点击选中范围即可取消。检索结果用图标和短线标示类型与选中项。
- 快捷启动移除图标底板和常驻外框。图标与背景过于接近时，沿图案轮廓轻微增强对比。按住 **Alt** 显示前九项的快捷键，松开后只显示悬停或选中项的快捷键。
- 网格和列表复用图标及选中项。窄窗口收起编辑和删除按钮上的文字，保留图标与提示。

## 保存和备份

- 待办和启动器写盘失败时保留最新修改，有限次重试。仍未保存时，退出和导入会中止，恢复中心提供重试入口。
- 新备份包含版本化文件清单和每个文件的 SHA-256。导出前检查可恢复性，恢复时核对长度和 CRC。保留旧版备份兼容性，保护正在导入的安全副本。
- 托盘跨日、首次写入及系统唤醒都会触发备份检查。新增的每日快照按最近 7 份轮转，无法确认归属的旧文件不会自动清除。
- 首次保存带图笔记前检查图片迁移结果。外部修改发生后可以对比、另存或确认覆盖。批量导出同名 HTML 时可以选择跳过、更名或覆盖。

## 其他改进

- 已完成父项下仍有未完成任务时，批量清除会保留该组。重复任务可撤销已编辑的下一期，重勾不再重复生成。推迟已启用的提醒时保留原截止时间和提前量。
- 批量载入待办时合并统计刷新。笔记大纲采用虚拟化列表，修复折行后定位偏差、分屏点错任务和旧索引命中问题。
- 启动器分类菜单和排序保持选中对象一致，移动时检查目标冲突，鼠标仅在同一磁贴按下并抬起才会启动。硬件悬浮窗关闭时同步开关，系统盘容量回退单独显示为 `USED`。

## 更新与安装

可选每日检查新版，默认关闭。支持 GitHub API、发布校验清单、仓库更新清单和 jsDelivr 备用线路。下载可切换到备用中继并尝试续传。校验失败不安装，确认安装前会保存当前数据并创建备份。

| 文件 | 选择建议 |
|---|---|
| [`JeffBox-Setup-1.4.0.exe`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.4.0/JeffBox-Setup-1.4.0.exe) | 推荐离线安装，自带 .NET 10 桌面运行时，提供快捷方式和自启选项 |
| [`JeffBox-SelfContainedFast.exe`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.4.0/JeffBox-SelfContainedFast.exe) | 自带运行时，无需额外安装 .NET，适合直接使用 |
| [`JeffBox-SelfContained.exe`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.4.0/JeffBox-SelfContained.exe) | 自带压缩运行时，下载较小 |
| [`JeffBox.exe`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.4.0/JeffBox.exe) | 依赖本机的 .NET Desktop Runtime 10 x64 |
| [`JeffBox-SelfContainedFast.zip`](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.4.0/JeffBox-SelfContainedFast.zip) | Fast 版的压缩更新载荷，自动更新会验证压缩包及内部程序的 SHA-256 |

更新前请保留旧程序和应用数据目录。外部 Markdown 文件及其 `assets` 目录需单独备份。旧版无法识别所有新增字段，回退前请先导出新版数据。

## English

[Windows x64 installer](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.4.0/JeffBox-Setup-1.4.0.exe) · [Standalone Fast build](https://github.com/Jeffrey56400/JeffBox/releases/download/v1.4.0/JeffBox-SelfContainedFast.exe) · [English guide](https://github.com/Jeffrey56400/JeffBox/blob/v1.4.0/README.md)

Compact global search, contextual actions, saved task filters, drag-to-reschedule, workspace checks, live appearance previews, per-item recovery and in-memory update diagnostics are included in the same 1.4.0 release. Existing layouts are preserved. The global search shortcut stays unassigned unless you choose one.

JeffBox 1.4.0 adds Quick search (Ctrl+K), task links from Notes (Ctrl+Shift+Enter), reusable launch workspaces, seven-day task trash and a recovery center. It improves save retries, recurring tasks, Markdown image protection, large outlines and backup validation.

Use Ctrl+Alt+J to capture a task or note, F11 for focused reading and Ctrl+K for selected-result previews. This release adds a portable focus bar, a task timer, a completion calendar, pinned launch shortcuts, workspace progress, optional hardware trends and a low-power mode.

Quick search, Quick capture, Activity calendar, Workspaces, Recovery and the note comparison dialog share the main window's theme-aware title bar. Click a search scope to filter and click again to clear the filter. Launcher shows the original icons and reuses them when switching layouts. Hold Alt to see the first nine shortcuts.

The new Focus and Sidebar launcher layouts and the Todo timeline are optional. Your original layout stays in place until you switch. Pause or clear recent launcher activity in Settings → General.

Customize the quick bar, reorder pinned shortcuts and keep keyboard slots stable while launching apps. Quick search ranks exact matches first and supports Ctrl+Down for more results. Preview a date and reminder before saving a task, or keep the original text.

Daily update checks are optional and off by default. Downloads can switch routes and must pass SHA-256 verification before installation. The offline installer includes the Fast build. Only the small standalone JeffBox.exe requires an existing .NET Desktop Runtime 10 x64 installation.
