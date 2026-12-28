# JeffBox 1.5.0 项目工作区与日程指南

本页介绍 1.5.0 的项目工作区和日程功能。升级前请备份数据及外部 Markdown 目录。旧程序重新保存时可能丢弃新字段。

## 把清单、笔记和工具放在一起

![置顶工作区](screenshots/v1.4-project-home.png)

1. 先在待办列表设置筛选条件，从搜索框旁的清单菜单里「保存当前筛选」。例如保存一张只包含未完成的 `#评审` 任务的清单。
2. 在快捷启动的「分类」或「侧栏」里点「工作区」。选择已有工作区，或新建一个并填写名称。点击「关联与置顶」。
3. 选择智能清单和一篇 Markdown 笔记。可指定起始章节。也可以仅关联其中一项。开启「在启动器置顶这个工作区」，点「应用」，回到工作区窗口再点「保存」。
4. 点击「继续项目」回到上次的清单或笔记。直接点笔记名可跳到指定章节。点项目名查看启动顺序，确认后点「启动工作区」才会启动外部工具。

![选择清单和章节](screenshots/v1.4-project-links.png)

一次可置顶一个项目。固定入口仅在没有搜索文本的分类和侧栏布局中显示。点右侧箭头收起。未置顶时不占用图标空间。专注页保留已有六项布局。也可通过 `Ctrl+K` 输入 `w:项目名`。

清单按 ID 关联，改名后仍有效。删除清单或移动文件后，可重新打开「关联与置顶」修正。项目保存的是笔记路径和起始章节引用。外部文档和图片需单独备份。关闭快捷启动最近记录会清除项目浏览位置，手动关联的内容保留。

## 从会议纪要提取待办

![待办提取预览](screenshots/v1.4-project-checklist.png)

在编辑区选中几行 Markdown 清单，打开笔记「更多 → 批量提取待办」。未选择文本时检查整篇笔记。若笔记还没保存，先确认保存以建立来源回链。可用以下内容练习。

```md
## 会后行动
- [x] 核对首页文案
- [ ] 15:30 补齐窄窗截图 #评审
- [ ] 明天 10:00 提交测试报告 #评审
```

每批最多 500 行清单。预览可见行号、章节、解析后的标题和时间。已完成或已关联的行跳过，围栏代码示例不会生成任务。重名项需要手动勾选。可以关闭整批提醒。智能清单按已有规则计算，符合 `#评审` 条件的新任务会自动出现。

- 创建后可在笔记上的提示栏查看任务或撤销最近一批。编辑过的任务不会被批量撤销。若正在编辑详情或计时，先退出相应状态。
- 提取不会自动回写 Markdown 勾选状态。Ctrl+Shift+Enter 仍用于单条转换，首行是任务标题，其他行保存在备注中。

## 筛选与简洁列表

![按当前清单显示下一项](screenshots/v1.4-project-travel.png)

筛选后，顶部下一项仅从匹配的任务中选取。跨清单计时不会切换计时对象。返回原任务可继续处理。最后一项完成后可以撤销。底部总体进度标明「全部任务」。

没有匹配项时可点「清除筛选」。清除已完成只处理整组已完成且所有节点都匹配的顶层任务，不连带删除仅提供上下文的父项或其他任务。筛选清除、多组清除和含子项的清除都会在执行前显示预览。撤销和回收站功能继续保留。

![简洁列表](screenshots/v1.4-project-clean.png)

## 计划用时与时间线

![冲突提示与寻找空档](screenshots/v1.4-project-conflict.png)

从待办详情点「设置用时和时段」。用时范围为 1 至 480 分钟。可以只保存预计用时，也可以选择日期和开始时分。与其他未完成任务的计划时段重叠时，应用会显示冲突任务，阻止直接保存。前一项结束的时刻可以用作后一项开始的时刻。

「找下一个空档」从所选时刻和当前时间中的较晚者开始，在含起始日的 14 天内逐日查找 09:00 至 18:00 的连续空档。周末也参与搜索。手动输入不受该时段限制。晚于截止时间会有提示。点击「应用」后生效，其他任务的时间不会移动。

时间线在计划日和截止日分别显示任务，同一天只列一项。拖动计划行改变计划开始时间，原截止时间与提醒保留。只有截止时间的行仍按原有方式改期。定期重复的下一项继承预计用时，计划时段需重新确认。

## 整理启动项与设置别名

![批量整理](screenshots/v1.4-project-organizer.png)

快捷启动顶部点「整理」。默认范围跟随当前分类，切到「所有分类」可跨分类操作。

- 选择多个快捷方式，可移动到另一分类、批量固定或取消固定。移动遇到相同目标，或固定数量将超过 8 项时，整批不生效。
- 「移出工作区」只删除对应的启动步骤。「移除快捷方式」保留磁盘上的文件，工作区内的失效引用会在下次预检时提示。
- 整理窗口支持撤销上一步。点「应用」后写入，取消或关闭放弃本次草稿。
- 「仅重复」核对目标、参数和工作目录。点「检查失效项」后可筛选异常。网址仅检查格式，超时可稍后重试。
- 右键启动项 → 编辑 → 别名。用逗号或分号分隔多个别名。启动页和统一搜索都支持别名和拼音首字母。多个目标命中同一个别名时需先选择。统一搜索的 Enter 打开，Ctrl+Enter 使用选中项的快捷操作。

## 切换外观

![外观预览与微调](screenshots/v1.4-project-look.png)

在「设置 → 常规 → 外观预览与微调」中预览，点「应用」保存。简洁待办、精简启动工具栏、自适应小窗和工作区山景可以分别切换。想始终显示原卡片和原工具栏，可关闭前面三项。已有的「紧凑待办」仍然可以收起空闲的今日卡片。低性能模式关闭装饰动效和山景。

全局搜索键保持原有偏好，未绑定时用托盘右键「统一搜索」。主窗口内的 Ctrl+K 继续打开完整搜索。

## 检查更新线路

在「设置 → 数据与关于」点「仅检查线路」。默认查询版本清单，可选择同时测试断点续传。每条文件线路最多读取 1 KiB 文件内容，按实际响应区分可续传、只能重新下载和不可用。测试不安装文件，不修改每日检查时间。关闭备用线路后不请求 CDN 或中继。结果只反映当前网络，实际更新仍按完整文件的长度和 SHA-256 核对。

## English quick guide

JeffBox 1.5.0 includes project workspaces, task planning and launcher organization.

- **Launcher → Workspaces → Link and pin** connects a saved smart list and a note section. Apply the links and save the workspace. Resume opens the list or note. External programs run only when launched explicitly.
- **Notes → More → Extract checklist** previews the selection or the full note. Review repeated text and dates, then create tasks. Undo is available for the last unmodified batch.
- **Task details → Time plan** sets an estimate or reserves a block independently of the deadline. Use **Find next opening** to look for conflicts and choose an alternative.
- **Launcher → Organize** moves or pins shortcuts, checks targets and shows duplicates. Edit an item to set aliases.
- The appearance dialog offers simple rows, a minimal toolbar, adaptive sizing and scenery. **Settings → Data & About → Test routes** checks feeds and optionally tests small range requests.
