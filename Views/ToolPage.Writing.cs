using System.IO;
using System.Windows;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed partial class ToolPage
{
    partial void BuildWriting(string id)
    {
        if (id != "Clip") return;
        var store = new LocalRecord<List<WebCut>>("web-clips", JournalContext.Default.ListWebCut);
        var title = Input(L("标题", "Title"), max: 220);
        var source = Input(L("来源网址", "Source URL"), max: 8192);
        var quote = Input(L("摘录", "Excerpt"), lines: 5, max: 100000);
        var notes = Input(L("个人批注", "Annotation"), lines: 3, max: 12000);
        var filter = Input(L("按网站或标题查找", "Website or title"));
        var list = List(L("本地摘录", "Clippings"), 153);
        string initialTitle="",initialSource="";
        _draft = () => quote.Text.Length != 0 || notes.Text.Length != 0 || title.Text!=initialTitle || source.Text!=initialSource;
        bool ReplaceDraft() => !HasDraft || Confirm(L("放弃当前摘录的修改？", "Discard the current excerpt and notes?"));
        void Refresh()
        {
            var prior = list.SelectedItem as WebCut;
            var term = filter.Text.Trim();
            var rows = store.Value.Where(c => (c.Domain + " " + c.Title + " " + c.Address).Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
            list.ItemsSource = rows;
            if(prior != null && rows.Contains(prior))list.SelectedItem=prior;
            else if(rows.Count>0)list.SelectedIndex=0;
        }
        void Load(string raw, string? url)
        {
            if (InboxClip.IsWeb(raw.Trim()))
            {
                if(source.Text!=raw.Trim() && HasDraft)
                {
                    int choice=Choose(L("粘贴了网址。保留现有摘录和批注，还是开始全新摘录？","A link was pasted. Keep this excerpt and annotation or start a new clipping?"),
                        L("只改来源","Update source"),L("新建摘录","New clipping"));
                    if(choice==0)return;
                    if(choice==2)Reset();
                }
                else if(!HasDraft && source.Text!=raw.Trim())Reset();
                source.Text = raw.Trim();
            }
            else
            {
                if (raw.Length > 100000) throw new InvalidDataException(Loc.Get("Box.Large"));
                bool different = url != null && source.Text.Length > 0 && url != source.Text.Trim();
                if ((quote.Text.Length > 0 || different) && HasDraft)
                {
                    int choice=Choose(L("已填写摘录或来源。可单独替换引文，保留当前标题、网址与个人批注。","An excerpt or source already exists. You may replace only the quote and keep the current title, URL and annotation."),
                        L("仅替换引文","Quote only"),L("新建摘录","New clipping"));
                    if(choice==0)return;
                    if(choice==1)url=null;
                    else Reset();
                }
                else if(different)Reset();
                quote.Text = raw;
                if (url != null) source.Text = url;
            }
            if (title.Text.Length == 0 && InboxClip.IsWeb(source.Text.Trim())) title.Text = new Uri(source.Text.Trim()).IdnHost;
        }
        void Paste()
        {
            var data = AppClipboard.GetDataObject();
            if (data?.GetData(DataFormats.UnicodeText) is not string raw) throw new InvalidDataException(Loc.Get("Box.Empty"));
            Load(raw, WebCut.SourceUrl(data.GetData(DataFormats.Html) as string));
        }
        void Reset() { initialTitle=initialSource="";title.Clear(); source.Clear(); quote.Clear(); notes.Clear(); }
        filter.TextChanged += (_, _) => Refresh();
        Add(Hint(L("先在浏览器复制选段，再点粘贴。若网页提供来源地址会一起填入。只在本地保存，不下载网页。",
            "Copy a selection in your browser. Paste to include its source when supplied. No page download.")),
            Field(L("标题", "Title"), Line(title, Btn(L("粘贴选段", "Paste selection"), Paste))),
            Field(L("来源网址 · HTTP / HTTPS", "Source URL · HTTP / HTTPS"), Line(source,
                Btn(L("预览清理","Clean URL"),()=>{
                    if(!InboxClip.IsWeb(source.Text.Trim()))throw new InvalidDataException(Loc.Get("Box.Local"));
                    string clean=CleanAddress(source.Text.Trim());
                    if(clean!=source.Text && Confirm(source.Text+Environment.NewLine+"→ "+clean))source.Text=clean;
                    else if(clean==source.Text)Say(L("没有常见跟踪参数。","No common tracking parameters."));
                }))),
            Field(L("原文摘录", "Excerpt"), quote), Field(L("个人批注", "Personal annotation"), notes),
            Row(Btn(L("保存本地笔记", "Save local note"), () =>
            {
                if (!Alive) return;
                if (store.Value.Any(c => c.Address == source.Text.Trim()) && !Confirm(L("已有相同来源，继续保存另一个片段？", "Save another clipping from this source?"))) return;
                var item = WebCut.Save(store, title.Text.Trim(), source.Text.Trim(), quote.Text, notes.Text);
                filter.Clear(); Refresh(); list.SelectedItem = item; Reset();
                Exported(JournalNote.FilePath(item.LeafName));
                Say(Loc.Get("Actions.Saved"));
            }, true, "SaveClip"), Btn(L("清空输入", "Clear fields"), () => { if (ReplaceDraft()) Reset(); })),
            Heading(L("按网站或标题回看", "Search clippings by website or title")),
            Line(filter, AsyncBtn(L("打开摘录", "Open note"), async () =>
            {
                if (list.SelectedItem is not WebCut row) return;
                string path = JournalNote.FilePath(row.LeafName);
                if (FsWalk.IsLink(path)) throw new InvalidDataException(Loc.Get("Box.Missing"));
                await _host.OpenToolNote(path);
            }), Btn(L("复制网址", "Copy URL"), () => { if (list.SelectedItem is WebCut c) Copy(c.Address); })),
            list,Row(Btn(L("同一网站","Same site"),()=>{if(list.SelectedItem is WebCut cut)filter.Text=cut.Domain;}),
                Btn(L("制成复习卡","Make card"),()=>{
                    if(list.SelectedItem is not WebCut clip)return;
                    string path=JournalNote.FilePath(clip.LeafName); LocalFiles.Validate(path);
                    if(new FileInfo(path).Length>500000)throw new InvalidDataException(Loc.Get("Box.Large"));
                    string excerpt=File.ReadAllText(path);
                    Go("Cards",new ToolInput(excerpt[..Math.Min(64000,excerpt.Length)],Source:path,Title:"0"));
                }),Btn(L("新建摘录","New clip"),()=>{if(ReplaceDraft()){ Reset();filter.Clear();}})));
        _activate = arg => {
            Refresh();
            if(arg?.Text==null)return;
            if(arg.Text.Length>100000)throw new InvalidDataException(Loc.Get("Box.Large"));
            if(!ReplaceDraft()){DeclineInput();return;}
            Reset();
            Load(arg.Text,arg.Source!=null&&InboxClip.IsWeb(arg.Source)?arg.Source:null);
            if(InboxClip.IsWeb(arg.Text)){initialSource=source.Text;initialTitle=title.Text;}
        };
    }
}
