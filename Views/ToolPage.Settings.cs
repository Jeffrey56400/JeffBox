using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed partial class ToolPage
{
    sealed record Option(string Text, string Section, string Terms)
    {
        public override string ToString() => ToolLabels.Translate(Text);
    }

    partial void PreferencesPage()
    {
        var options = new Option[]{
            new(L("显示与布局 · 图标、间距、背景、阅读纸张","Appearance · icons, spacing, reading paper"),"look","UI 主题 图标 外观 density paper"),
            new(L("主题 · 深色、浅色、跟随系统和强调色","Theme · dark, light, system and accent"),"general","accent 颜色"),
            new(L("常规 · 语言、启动、关闭行为","General · language, start-up, closing"),"general","启动 托盘"),
            new(L("性能 · 低功耗、动画、紧凑任务","Performance · low power, animation, compact tasks"),"general","动效 battery"),
            new(L("全局搜索 · 迷你窗口、快捷键","Global search · mini window and keys"),"keys","Ctrl K key"),
            new(L("热键 · 主窗口、待办、笔记和速记","Hotkeys · main, to-do, notes and capture"),"keys","快捷键 keyboard"),
            new(L("硬件监控 · 悬浮窗、显示器、刷新频率","Hardware monitor · overlay, display, frequency"),"hw","gpu cpu 内存 温度 vram"),
            new(L("数据 · 导出、备份与恢复","Data · export, backups and recovery"),"data","zip backup"),
            new(L("更新 · 检查版本、下载线路","Updates · version check, download routes"),"data","GitHub mirrors"),
            new(L("工作时段与专注记录","Work hours and focus log"),"hours","午休 工作日 缓冲"),
            new(L("记录与撤销 · 历史保留","History and undo · retention"),"Activity","操作历史"),
            new(L("文件夹收藏和快跳","Favorite folders and shortcuts"),"Paths","项目目录")
        };
        var search = Input(L("搜索设置", "Find settings"));
        var list = List(L("设置项", "Settings"), 215);
        var personal = Check(L("统一搜索包含物品名称、复习问题和标签", "Search item names, study questions and tags"));
        var prefs = _host.ToolSettings;
        void Filter()
        {
            var key = search.Text.Trim();
            list.ItemsSource = options.Where(o => key.Length == 0 || Pinyin.ScoreItem(key, o.ToString(), null, o.Terms) != null).ToArray();
            list.SelectedIndex = list.Items.Count == 0 ? -1 : 0;
        }
        void Jump()
        {
            if (list.SelectedItem is not Option option) return;
            if (option.Section is "Paths" or "Activity") { Go(option.Section); return; }
            if (option.Section == "hours") { _host.CapacitySettings(_owner); return; }
            _host.VisitSetting(option.Section);
        }
        list.MouseDoubleClick += (_, _) => Safe(Jump);
        search.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Safe(Jump); } };
        search.TextChanged += (_, _) => Filter();
        personal.Click += (_, _) => Safe(() =>
        {
            bool enable = personal.IsChecked == true;
            personal.IsChecked = prefs.Toolbox.PersonalSearch;
            if (enable && !Confirm(L("输入两个字符起会匹配本地物品名、型号、复习问题和标签。不搜索答案、备注、凭证和借用人。",
                "Match local names, models, questions and tags. Excludes answers, receipts, notes and borrowers."))) return;
            if (_owner.Persist(prefs.Toolbox with { PersonalSearch = enable })) personal.IsChecked = enable;
        });
        Add(Line(search, Btn(L("进入设置", "Open"), Jump, true)), list, Heading(L("搜索与隐私", "Search and privacy")), personal,
            Hint(L("此项默认关闭。变动将在下次打开统一搜索时生效。", "Off by default. Applies the next time search opens.")),
            Heading(L("预览与重置", "Preview and reset")), Row(Btn(Loc.Get("Look.Title"), () => _host.VisitSetting("look")),
                Btn(L("恢复工具箱显示默认值", "Reset toolbox display"), () =>
                {
                    if (!Confirm(L($"密度 {prefs.Toolbox.Density} → 自动，恢复 {prefs.Toolbox.Disabled.Count} 个隐藏入口。保留收藏、热键与隐私设置。",
                       $"Density {prefs.Toolbox.Density} → Auto. Restore {prefs.Toolbox.Disabled.Count} hidden entries. Keep favorites, hotkeys and privacy settings."))) return;
                    if (_owner.Persist(prefs.Toolbox with { Density = "auto", Disabled = [] })) { _owner.ResetDensity(); Say(Loc.Get("Actions.Saved")); }
                })),
            Hint(L("显示预览只调整外观。系统集成、热键、备份和更新仍由原设置页面单独操作。",
                "Appearance previews only change display settings. Manage hotkeys, backups, updates and system integration on their usual pages.")));
        _languageChanged += Filter;
        _activate = arg => { personal.IsChecked = prefs.Toolbox.PersonalSearch; if (arg?.Text != null) search.Text = arg.Text; Filter(); };
    }
}

public partial class ToolboxWindow
{
    internal void ResetDensity() => SizeCatalog();
}
