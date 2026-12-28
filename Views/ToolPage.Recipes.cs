using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed partial class ToolPage
{
    partial void Recipes()
    {
        var store = new LocalRecord<List<StudioRecipe>>("recipes", JournalContext.Default.ListStudioRecipe);
        var samples = new StudioRecipe[]{
            new(Guid.NewGuid(),L("每周报价","Weekly quote"),["Tables","Chart","Deliver"],"","","",1920,86,0,[]),
            new(Guid.NewGuid(),L("图文交接","Visual handoff"),["Images","Guide","Deliver"],"","*.psd;*.xcf","",1920,85,512,[]),
            new(Guid.NewGuid(),L("交付检查","Delivery checklist"),["Peek","Deliver"],L("清单.xlsx","checklist.xlsx"),"*.bak;*.tmp","",1920,86,0,[])
        };
        var saved = Combo(L("工作流程", "Workflow"), Array.Empty<object>());
        var name = Input(L("名称", "Name"), max: 90);
        var stages = List(L("步骤顺序", "Step order"), 130);
        var choices = Combo(L("工具", "Tools"), StudioRecipe.Allowed.Select(id => (object)ToolCatalog.Find(id)!).ToArray(), 172);
        var required = Input(L("必需文件", "Required files"), max: 4000);
        var exclude = Input(L("额外排除", "Exclude"), max: 1200);
        var keys = Input(L("匹配列", "Match fields"), max: 255);
        var cols = Input(L("图表数值列", "Chart value columns"), max: 800);
        var size = Input("px", "1920", 110);
        var quality = Input("JPEG", "86", 88);
        var kb = Input("KiB", "0", 88);
        List<string> steps = [];
        bool loading = false, modified = false;
        _draft = () => modified;
        void Paint(int at)
        {
            stages.ItemsSource = steps.Select((s, i) => $"{i + 1:00}   {ToolCatalog.Find(s)!.Name}").ToArray();
            stages.SelectedIndex = steps.Count > 0 ? Math.Clamp(at, 0, steps.Count - 1) : -1;
        }
        void Load(StudioRecipe recipe)
        {
            recipe.Validate();
            loading = true;
            name.Text = recipe.Name;
            keys.Text = recipe.KeyFields; cols.Text = string.Join(", ", recipe.GroupNames);
            required.Text = recipe.RequiredFiles; exclude.Text = recipe.Exclude;
            size.Text = recipe.Edge.ToString(); quality.Text = recipe.Quality.ToString(); kb.Text = recipe.TargetKb.ToString();
            steps = recipe.Steps.ToList(); Paint(0);
            loading = modified = false;
        }
        void Refresh(StudioRecipe? focus = null)
        {
            var items = store.Value.Concat(samples).ToArray();
            saved.ItemsSource = items;
            saved.SelectedItem = focus ?? items.First();
            Load(focus ?? items.First());
        }
        foreach (var input in new[] { name, keys, cols, required, exclude, size, quality, kb })
            input.TextChanged += (_, _) => { if (!loading) modified = true; };
        StudioRecipe Build()
        {
            var recipe = new StudioRecipe(Guid.NewGuid(), Required(name.Text, L("名称", "Name")), steps.ToArray(), required.Text.Trim(), exclude.Text.Trim(),
                keys.Text.Trim(), Number(size, 1, 20000), Number(quality, 1, 100), Number(kb, 0, 99000),
                cols.Text.Split([',', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            recipe.Validate(); return recipe;
        }
        void Move(int offset)
        {
            int i = stages.SelectedIndex, j = i + offset;
            if (i < 0 || j < 0 || j >= steps.Count) return;
            (steps[i], steps[j]) = (steps[j], steps[i]); Paint(j); modified = true;
        }
        void Start()
        {
            var plan = Build();
            if (plan.Steps.Any(s => _host.ToolSettings.Toolbox.Disabled.Contains(s))) throw new InvalidDataException(Loc.Get("Kit.Closed"));
            if (!Confirm(plan + Environment.NewLine + L("逐步打开工具，执行前仍需手动选资料并确认。", "Open steps interactively. Choose inputs and confirm actions."))) return;
            _owner.BeginFlow(plan);
        }
        Add(Line(saved, Btn(L("载入", "Load"), () =>
        {
            if (saved.SelectedItem is StudioRecipe p && (!modified || Confirm(L("放弃本次编辑？", "Discard these edits?")))) Load(p);
        }), Btn(L("删除", "Delete"), () =>
        {
            if (saved.SelectedItem is StudioRecipe p && store.Value.Contains(p) && Confirm(L("删除所选方案？不会改动文件。", "Remove this workflow? Files are kept.")))
            { store.Save(store.Value.Where(r => r.Id != p.Id).ToList()); Refresh(); }
        })), Line(name, Btn(L("保存规则", "Save rules"), () =>
        {
            var plan = Build();
            var old = store.Value.FirstOrDefault(x => x.Name.Equals(plan.Name, StringComparison.OrdinalIgnoreCase));
            if (old != null && !Confirm(L("替换同名方案？", "Replace this workflow?"))) return;
            store.Save([plan, .. store.Value.Where(p => p.Id != old?.Id)]); Refresh(plan); Say(Loc.Get("Actions.Saved"));
        }), Btn(L("开始流程", "Start workflow"), Start, true, "RunRecipe")),
            stages, Row(choices, Btn(L("加一步", "Add"), () =>
            {
                if (choices.SelectedItem is ToolboxItem t && steps.Count < 12) { steps.Add(t.Id); Paint(steps.Count - 1); modified = true; }
            }), Btn("↑", () => Move(-1)), Btn("↓", () => Move(1)), Btn(L("移除", "Remove"), () =>
            {
                if (stages.SelectedIndex >= 0) { int i = stages.SelectedIndex; steps.RemoveAt(i); Paint(i); modified = true; }
            })),
            Field(L("相对路径清单 · 分号分隔", "Required relative paths · separate with semicolons"), required),
            Field(L("排除文件名 · 如 *.psd;*.tmp", "Exclude file names · *.psd;*.tmp"), exclude),
            Field(L("表格匹配列 · 逗号分隔", "Match columns · comma separated"), keys),
            Field(L("图表数值列 · 最多四项", "Chart value columns · up to four"), cols),
            Row(Field(L("图片长边", "Image edge"), size), Field(L("JPEG 质量", "JPEG quality"), quality), Field(L("目标 KiB", "Target KiB"), kb)),
            Hint(L("方案只记录规则，不保存文件正文或源目录。每一步可以返回或停止，不会自动移动或发送文件。",
                "Only rules are saved. Choose source files at run time. Moving and sending always require explicit action.")));
        _languageChanged += () =>
        {
            int selection = saved.SelectedIndex;
            var activeSample = samples.FirstOrDefault(s => ReferenceEquals(saved.SelectedItem, s));
            bool untouched = !modified && activeSample != null && name.Text == activeSample.Name;
            for (int i = 0; i < samples.Length; i++)
                samples[i] = samples[i] with
                {
                    Name = ToolLabels.Translate(samples[i].Name),
                    RequiredFiles = ToolLabels.Translate(samples[i].RequiredFiles)
                };
            saved.ItemsSource = store.Value.Concat(samples).ToArray();
            saved.SelectedIndex = selection;
            if (untouched && saved.SelectedItem is StudioRecipe next)
            {
                loading = true;
                try { name.Text = next.Name; required.Text = next.RequiredFiles; }
                finally { loading = false; }
            }
            Paint(stages.SelectedIndex);
        };
        Refresh();
    }
}

public partial class ToolboxWindow
{
    StudioRecipe? _flow;
    int _position;
    string[] _outputs = [];
    readonly HashSet<int> _visitedSteps = [];
    internal void BeginFlow(StudioRecipe recipe)
    {
        recipe.Validate();
        if (!TryOpen(recipe.Steps[0],new ToolInput(Recipe:recipe))) return;
        _flow = recipe;
        _position = 0;
        _outputs = [];
        _visitedSteps.Clear();
        _visitedSteps.Add(0);
        ShowStep();
    }
    internal void FlowOutput(string[] outputs)
    {
        if (_flow != null && _active?.Item.Id == _flow.Steps[_position])
        {
            _outputs = outputs;
            ShowStep();
        }
    }
    internal void ForgetResult(StudioResult result)
    {
        if (_pages.TryGetValue(result.Tool, out var page)) page.ForgetResult(result.Id);
        if (ReferenceEquals(_outputs, result.Files))
        {
            _outputs = [];
            ShowStep();
        }
    }
    void OpenStep(int destination, bool reuse = false)
    {
        if (_flow == null) return;
        string next = _flow.Steps[destination];
        var files = reuse ? _outputs : null;
        ToolInput? input = !reuse && _visitedSteps.Contains(destination) ? null :
            new ToolInput(Files: files, Recipe: _flow, Source: files?.Length > 0 && next == "Deliver" ? "observed" : null);
        if (TryOpen(next,input))
        {
            if (_position != destination) _outputs = [];
            _position = destination;
            _visitedSteps.Add(destination);
        }
        ShowStep();
    }
    internal void ShowStep()
    {
        if (_flow == null) return;
        var bar = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        bool current = _flow.Steps[_position] == _active?.Item.Id;
        var label = ToolUi.Label($"{_flow.Name}   {_position + 1}/{_flow.Steps.Length}   " + ToolCatalog.Find(_flow.Steps[_position])?.Name, 12, true, "Accent", new Thickness(0, 6, 12, 0));
        label.MaxWidth = 230; label.TextWrapping = TextWrapping.NoWrap; label.TextTrimming = TextTrimming.CharacterEllipsis;
        bar.Children.Add(label);
        void Link(string title, Action act)
        {
            var btn = new Button { Content = title, Style = ToolUi.StyleOf("ChipBtn"), Margin = ToolUi.Gap, Padding = new Thickness(8, 4, 8, 4) };
            btn.Click += (_, _) => { if (_active?.Running == true) return; try { act(); } catch (Exception ex) { Error(ex); } };
            bar.Children.Add(btn);
        }
        if (!current) Link(ToolUi.L("继续", "Resume"), () => OpenStep(_position));
        else
        {
            if (_position > 0) Link(ToolUi.L("上一步", "Previous"), () => OpenStep(_position - 1));
            if (_position + 1 < _flow.Steps.Length)
            {
                string next = _flow.Steps[_position + 1];
                var caption = ToolCatalog.Find(next)!.Name;
                if (_outputs.Length > 0 && (next == "Deliver" || ToolRoute.ForFiles(_outputs).Any(t => t.Id == next)))
                    Link(ToolUi.L("带结果继续", "Use output"), () => OpenStep(_position + 1, true));
                Link(ToolUi.L("下一步", "Next") + " · " + caption, () => OpenStep(_position + 1));
            }
        }
        Link(ToolUi.L("结束", "Finish"), () => { _flow = null; _outputs = []; RecipeBar.Content = null; });
        RecipeBar.Content = bar;
    }
}
