# JeffBox 1.5.0 升级与恢复

如果已经使用 1.4.0 精修版，原来的布局、任务、启动项和快捷键会继续使用。1.5.0 沿用原有数据目录和安装标识。对应功能的截图和操作步骤见[精修版操作指南](refine-1.4.0.md)、[工作台](studio-1.4.0.md)、[工具箱](toolbox-1.4.0.md)及[收件箱](inbox-1.4.0.md)。

## 升级前

1. 保存正在编辑的资料，在“设置 → 数据与关于”里导出备份。单独保留外部 Markdown 文件、附件原件和快捷启动所指向的资料。
2. 记下正在使用的程序位置及数据目录。便携目录里的 `JeffBox.portable` 或 `data` 要保留。常规用户资料在 `%APPDATA%\JeffBox`。
3. 通过托盘正常退出，保留原程序副本。避免同时打开两个使用同一资料目录的版本。

## 升级方式

| 已有程序 | 操作 |
| --- | --- |
| 已通过安装包安装 | 运行 `JeffBox-Setup-1.5.0.exe`，沿用原安装位置 |
| 独立 Fast 版 | 用 `JeffBox-SelfContainedFast.exe` 更新。若拿到 ZIP，先解压再使用。保留原程序名和快捷方式目标 |
| 压缩自包含版 | 使用 `JeffBox-SelfContained.exe` |
| 轻量版 | 使用 `JeffBox.exe`，需有 .NET Desktop Runtime 10 x64 |

在 Windows 文件属性中可以看到产品版本 **1.5.0** 和文件版本 **1.5.0.0**。启动后到“设置 → 数据与关于”，在最下方的“关于 JeffBox”核对版本，再检查任务、分类、热键及外观。已使用本地 1.5.0 时，更新检查不会把同版或较旧的 1.4.0 当作升级。

![1.5.0 的数据与关于页面，深色主题，独立测试资料](screenshots/v1.5-about-zh.png)

`SHA256SUMS.txt` 列出发行文件摘要。可在解压后的发行目录用 Git Bash 执行以下命令。若只下载一个文件，使用第二条命令并对照摘要清单中的同名条目。

```bash
sha256sum -c SHA256SUMS.txt
sha256sum JeffBox-SelfContainedFast.exe
```

## 需要退回时

先保存升级后新建的资料并额外导出当前备份。退出应用，优先回到原程序副本。只有在需要回退资料时，才从设置导入对应时间的备份，先核对预览和恢复范围。恢复旧资料会撤回该备份时间之后的编辑。

## English

Save your work, export a backup and keep a separate copy of external notes. Exit from the tray before updating. Use the installer for an installed copy. For standalone builds, preserve the original file name, data directory and portable marker. In **Settings → Data & About**, confirm version 1.5.0 and review your tasks and shortcuts. Before rolling back, save new work separately. Restore an older data backup only if you intend to revert those edits.

![Data and About in JeffBox 1.5.0 with a separate test profile](screenshots/v1.5-about-en.png)

[1.5.0 版本说明](release-notes-v1.5.0.md) · [本版验收](verification-v1.5.0.md)
