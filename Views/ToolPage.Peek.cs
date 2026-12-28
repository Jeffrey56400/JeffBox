using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed partial class ToolPage
{
    partial void BuildPeek()
    {
        string[] paths = [];
        int index = 0;
        var papers = new UniformGrid { Columns = 1 };
        var count = Hint("");
        var together = Check(L("并排预览", "Side by side"), true);
        var actions = new WrapPanel();
        var alignment = Hint("");
        alignment.Visibility = Visibility.Collapsed;
        Action<int>? jump = null;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key==Key.F7 && jump!=null && !Running && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
            {
                e.Handled=true;
                Safe(()=>jump(Keyboard.Modifiers==ModifierKeys.Shift ? -1 : 1));
            }
        };
        var oldLine=Label("",13,true,"Danger");
        var newLine=Label("",13,true,"Success");
        foreach(var text in new[]{oldLine,newLine})
        {
            text.TextWrapping=TextWrapping.NoWrap; text.TextTrimming=TextTrimming.CharacterEllipsis;
            text.Margin=new Thickness(0,0,4,4);
        }
        var comparison=Sheet(Stack(oldLine,newLine));
        comparison.Visibility=Visibility.Collapsed;
        void ResetDiff()
        {
            jump=null;
            alignment.Visibility=comparison.Visibility=Visibility.Collapsed;
            alignment.Text=oldLine.Text=newLine.Text="";
        }
        void Arrange()
        {
            papers.Columns = together.IsChecked == true && papers.Children.Count == 2 && ActualWidth >= 610 ? 2 : 1;
        }
        SizeChanged += (_, _) => Arrange();
        async Task Display(int at)
        {
            if (paths.Length == 0 || Running) return;
            index = Math.Clamp(at, 0, paths.Length - 1);
            var selection = paths.Skip(index).Take(together.IsChecked == true ? 2 : 1).ToArray();
            count.Text = $"{index + 1} / {paths.Length}";
            papers.Children.Clear();
            actions.Children.Clear();
            ResetDiff();
            await Run(async token =>
            {
                var excerpts = new List<TextBox>();
                var labels = ToolFiles.SourceNames(selection);
                for (int i = 0; i < selection.Length; i++)
                {
                    var path = selection[i];
                    var preview = await OnSta(() => FilePreview.Read(path, token), token);
                    if (!Alive) return;
                    var fileName = Path.GetFileName(path);
                    var name = Heading(labels[i] + (preview.Heading.StartsWith(fileName, StringComparison.Ordinal)
                        ? preview.Heading[fileName.Length..] : ""));
                    name.ToolTip = path;
                    UIElement body;
                    if (preview.Picture is { } image)
                        body = Stack(new Image { Source = image, Stretch = Stretch.Uniform, MaxHeight = 360 }, Hint(preview.Text));
                    else
                    {
                        var text=Input(L("只读预览", "Read only"), preview.Text, lines: 13, readOnly: true);
                        if(preview.IsExcerpt)
                        {
                            text.IsInactiveSelectionHighlightEnabled=true;
                            excerpts.Add(text);
                        }
                        body=text;
                    }
                    papers.Children.Add(Sheet(Stack(name, body, Row(Btn(L("复制路径", "Copy path"), () => Copy(path)),
                        Btn(L("打开位置", "Locate"), () => OpenLocation(path, true))))));
                }
                Arrange();
                if(excerpts.Count==2)
                {
                    var left=excerpts[0];
                    var right=excerpts[1];
                    var a=left.Text;
                    var b=right.Text;
                    var report=await Task.Run(()=>PreviewAlignment.Compare(a,b,token),token);
                    token.ThrowIfCancellationRequested();
                    if(!Alive)return;
                    var changes=report.Changes;
                    int found=-1;
                    void SelectLine(TextBox box,int offset,int length)
                    {
                        box.Select(offset,length);
                        int line=box.GetLineIndexFromCharacterIndex(offset);
                        if(line>=0)box.ScrollToLine(Math.Max(0,line-1));
                    }
                    void Seek(int step)
                    {
                        if(changes.Count==0)return;
                        found=found<0 ? (step>0?0:changes.Count-1) : (found+step+changes.Count)%changes.Count;
                        var entry=changes[found];
                        var diff=entry.Range;
                        SelectLine(left,diff.From,diff.BeforeLength);
                        SelectLine(right,diff.To,diff.AfterLength);
                        var sample=FilePreview.Context(a,b,diff);
                        oldLine.Visibility=Vis(entry.Original!=null);
                        newLine.Visibility=Vis(entry.Current!=null);
                        oldLine.Text=$"−   L{entry.Original}    {sample.Before}";
                        newLine.Text=$"+   L{entry.Current}    {sample.After}";
                        comparison.Visibility=Visibility.Visible;
                        Dispatcher.InvokeAsync(()=>
                        {
                            if(!comparison.IsVisible)return;
                            comparison.BringIntoView();
                            actions.BringIntoView();
                        },System.Windows.Threading.DispatcherPriority.ContextIdle);
                        var kind=entry.Original==null?L("新增","Added"):entry.Current==null?L("删除","Removed"):L("修改","Changed");
                        Say(L($"{kind}   ·   差异 {found+1} / {changes.Count}   ·   仅比较显示的文字",
                            $"{kind}   ·   Difference {found+1} of {changes.Count}   ·   Shown text only"));
                    }
                    if(changes.Count>0)
                    {
                        jump=Seek;
                        int added=changes.Count(c=>c.Original==null);
                        int removed=changes.Count(c=>c.Current==null);
                        int modified=changes.Count-added-removed;
                        alignment.Visibility=Visibility.Visible;
                        alignment.Text=L($"新增 {added}  ·  删除 {removed}  ·  修改 {modified}   |   F7 / Shift+F7 跳转",
                            $"Added {added}  ·  Removed {removed}  ·  Changed {modified}   |   F7 / Shift+F7 to jump")+
                            (report.Limited?L("   ·   重复行较多，近似对齐","   ·   Repetitive input, approximate alignment"):"");
                        actions.Children.Add(Btn(L($"下一处差异 · {changes.Count}",$"Next difference · {changes.Count}"),()=>Seek(1),id:"NextDifference"));
                        actions.Children.Add(Btn(L("上一处差异","Previous difference"),()=>Seek(-1)));
                    }
                    else actions.Children.Add(Label(L("预览范围内的文字一致","Displayed excerpts match"),12,true,"Success",Gap));
                }
                foreach (var route in ToolRoute.ForFiles(selection).Where(r => r.Id != "Peek" && !_host.ToolSettings.Toolbox.Disabled.Contains(r.Id)))
                    actions.Children.Add(Btn(ToolCatalog.Find(route.Id)!.Name, () => Go(route.Id, route.Input)));
                Say(L("只读 · 不执行文件或加载外链", "Read only · No file execution or external requests"));
            });
        }
        void Accept(string[] files)
        {
            if (files.Length == 0 || Running) return;
            paths = files.Take(2000).Select(ToolFiles.LocalPath).ToArray();
            _ = Display(0);
        }
        together.Click += (_, _) => _ = Display(index);
        var browse = Row(Btn(L("选择文件", "Browse"), () => Accept(PickMany())), together,
            AsyncBtn(L("上一个", "Previous"), () => Display(index - 1)), AsyncBtn(L("下一个", "Next"), () => Display(index + 1)), count);
        Add(browse, Hint(L("可拖入图片、表格、文本或 Markdown。大于 2 MiB 的 XLSX 和其他不支持的格式只显示属性。",
            "Drop images, tables, text or Markdown. Large XLSX files and unsupported formats show properties only.")), actions, alignment, comparison, papers);
        BindDrop(this, (files, _) => Accept(files));
        _activate = arg =>
        {
            if (arg?.Files is { Length: > 0 } files) Accept(files);
            else if (arg?.Text is string value)
            {
                paths = []; actions.Children.Clear(); papers.Children.Clear();
                ResetDiff();
                papers.Children.Add(Sheet(Input(L("只读内容", "Read only"), value, lines: 13, readOnly: true)));
                count.Text = "";
            }
        };
    }
}
