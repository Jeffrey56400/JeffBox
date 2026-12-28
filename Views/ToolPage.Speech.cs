using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed partial class ToolPage
{
    partial void BuildSpeech(string id)
    {
        if (id != "Speech") return;
        var cues = new List<Subtitle>();
        var file = Input(L("音频", "Audio"), readOnly: true);
        var list = List(L("字幕", "Subtitles"), 185);
        var start = Input(L("起始时间", "Start"), "00:00:00.000", 142);
        var finish = Input(L("结束时间", "End"), "00:00:05.000", 142);
        var text = Input(L("字幕文字", "Text"), lines: 2);
        bool dirty = false, loading = false, edit = false;
        int selected = -1;
        _draft = () => dirty || edit;
        var player = new MediaPlayer();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        string? playingPath = null;
        long until = 0;
        void StopAudio() { timer.Stop(); player.Pause(); }
        timer.Tick += (_, _) => { if (player.Position.TotalMilliseconds >= until || !_owner.IsVisible) StopAudio(); };
        player.MediaEnded += (_, _) => StopAudio();
        player.MediaFailed += (_, _) => { timer.Stop(); playingPath = null; Say(L("无法播放所选文件", "Could not play this file"), true); };
        _leave = StopAudio;
        _dispose.Add(() => { timer.Stop(); player.Close(); });
        bool Replaceable() => !HasDraft || Confirm(L("替换当前字幕草稿？已导出的文件会保留。", "Replace the current transcript draft? Exported files will be kept."));
        List<Subtitle>? undo=null, redo=null;
        int undoAt=0, redoAt=0;
        void Remember()
        {
            undo=cues.ToList();undoAt=selected;redo=null;
        }
        var speed=Combo(L("试听速度","Playback speed"),["0.75×","1×","1.25×","1.5×"],96,1);
        double Speed()=>speed.SelectedIndex switch {0=>.75,2=>1.25,3=>1.5,_=>1};
        speed.SelectionChanged+=(_,_)=>{if(playingPath!=null)player.SpeedRatio=Speed();};
        var find=Input(L("查找字幕","Find text in subtitles"),max:180);
        var offset=Input(L("偏移毫秒","Shift in ms"),"0",96,max:11);
        var fromCurrent=Check(L("从这段起","From here"));
        var cursor=new System.Windows.Controls.Slider{Minimum=0,Maximum=0,TickFrequency=1,IsSnapToTickEnabled=true,Margin=Gap};
        System.Windows.Automation.AutomationProperties.SetName(cursor,L("选择片段","Cue position"));
        cursor.ValueChanged+=(_,_)=>{if(!loading && (int)cursor.Value<cues.Count)list.SelectedIndex=(int)cursor.Value;};
        var terms=Input(L("优先显示的术语 · 空格分隔","Prioritize terms · separate with spaces"),max:180);
        var options=Combo(L("本机识别备选","Recognition alternatives"),Array.Empty<object>());
        var diagnostic=Label("",12,true,"Accent",Gap);
        var candidate=Hint("");
        var check=Btn(L("已核对","Reviewed"),()=>{},id:"AcceptSpeech");
        var use=Btn(L("采纳备选","Use result"),()=>{},id:"ApplyAlternative");
        var reviewActions=Line(options,use);
        var hintsPanel=Sheet(Stack(Line(diagnostic,check),SearchField(terms),reviewActions,candidate));
        hintsPanel.Visibility=Visibility.Collapsed;
        check.Click+=(_,_)=>Safe(()=>Apply(false));
        use.Click+=(_,_)=>Safe(()=>
        {
            if(edit || selected<0 || selected>=cues.Count || options.SelectedItem is not SpeechCandidate suggestion ||
                cues[selected].Hints?.Candidates.Contains(suggestion)!=true)
                throw new InvalidDataException(Loc.Get("Actions.Stale"));
            Remember();
            cues[selected]=cues[selected] with { Text=suggestion.Text,Review=false,Hints=null };
            dirty=true;
            Refresh(selected);
            Say(L("已采纳这一处，可撤销。","Applied to this cue. You can undo it."));
        });
        void ShowCandidate()
        {
            var choice=options.SelectedItem as SpeechCandidate;
            use.IsEnabled=!edit && choice!=null;
            candidate.Text=edit ? L("请先应用手动修改。","Apply your manual edit first.") :
                choice?.Text ?? L("本段没有其他识别结果，请试听核对。","No alternatives for this cue. Listen to check.");
            candidate.MaxHeight=55;
            candidate.TextTrimming=TextTrimming.CharacterEllipsis;
            candidate.ToolTip=candidate.Text;
        }
        void UpdateHints()
        {
            var hints=selected>=0 && selected<cues.Count?cues[selected].Hints:null;
            hintsPanel.Visibility=Vis(hints!=null);
            options.ItemsSource=hints?.Ranked(terms.Text).ToArray();
            if(hints==null) {diagnostic.Text="";candidate.Text="";candidate.ToolTip=null;return;}
            var weak=string.Join("、",hints.Suspects);
            diagnostic.Text=L($"识别参考分 {hints.Confidence:0.00}",$"Confidence {hints.Confidence:0.00}")+
                "   ·   "+hints.Language+(weak.Length==0?"":L($"   ·   建议试听  {weak}",$"   ·   Listen for  {weak}"));
            reviewActions.Visibility=Vis(options.Items.Count>0);
            options.SelectedIndex=options.Items.Count>0?0:-1;
            ShowCandidate();
        }
        terms.TextChanged+=(_,_)=>UpdateHints();
        terms.ToolTip=L("在当前录音的候选文字中优先显示这些词。仅保留在本页。","Rank existing alternatives using these terms. Kept on this page only.");
        options.SelectionChanged+=(_,_)=>ShowCandidate();
        void SelectCue(int at)
        {
            selected = at;
            var row = at >= 0 && at < cues.Count ? cues[at] : null;
            loading = true;
            try
            {
                start.Text = Subtitle.Clock(row?.Start ?? 0);
                finish.Text = Subtitle.Clock(row?.End ?? 5000);
                text.Text = row?.Text ?? "";
                cursor.Maximum=Math.Max(0,cues.Count-1);cursor.Value=Math.Max(0,at);
                edit = false;
                UpdateHints();
            }
            finally { loading = false; }
        }
        void Refresh(int at = 0)
        {
            StopAudio();
            loading = true;
            try
            {
                list.ItemsSource = cues.ToArray();
                list.SelectedIndex = at >= 0 && at < cues.Count ? at : -1;
                if (list.SelectedIndex >= 0) list.ScrollIntoView(cues[at]);
            }
            finally { loading = false; }
            SelectCue(list.SelectedIndex);
            Say(L($"共 {cues.Count} 段 · {cues.Count(c => c.Review)} 段建议试听", $"{cues.Count} segments · review {cues.Count(c => c.Review)}"));
        }
        void Import(IEnumerable<Subtitle> rows, bool generated = true)
        {
            cues = rows.ToList(); dirty = generated; undo=redo=null; find.Clear(); Refresh();
        }
        void Choose(string path)
        {
            if (Path.GetExtension(path).ToLowerInvariant() is ".srt" or ".vtt" or ".txt")
            {
                if (!Replaceable()) {DeclineInput();return;}
                if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidDataException(Loc.Get("Box.Large"));
                Import(Subtitle.Parse(MdFileIo.ReadSmart(ToolFiles.LocalPath(path)).Text), false);
            }
            else
            {
                StopAudio();
                player.Close(); playingPath = null;
                file.Text = ToolFiles.LocalPath(path);
            }
        }
        list.SelectionChanged += (_, _) =>
        {
            if (loading || list.SelectedItem is not Subtitle next) return;
            StopAudio();
            if (edit && selected >= 0 && selected < cues.Count)
            {
                Subtitle updated;
                try { updated = Read(); }
                catch (Exception ex)
                {
                    loading = true;
                    try { list.SelectedIndex = selected; cursor.Value=selected; list.ScrollIntoView(cues[selected]); }
                    finally { loading = false; }
                    _owner.Error(ex);
                    return;
                }
                Remember();
                cues[selected] = updated;
                cues = cues.OrderBy(c => c.Start).ToList();
                dirty = true;
                Refresh(cues.FindIndex(c => ReferenceEquals(c, next)));
                return;
            }
            SelectCue(list.SelectedIndex);
        };
        foreach (var box in new[] { start, finish, text }) box.TextChanged += (_, _) => { if (!loading) {edit = true; ShowCandidate();} };
        Subtitle Read()
        {
            var cue = new Subtitle(Subtitle.Milliseconds(start.Text), Subtitle.Milliseconds(finish.Text),
                Required(text.Text, L("字幕", "Subtitle")));
            if (cue.End <= cue.Start) throw new InvalidDataException(L("结束须晚于开始", "End must follow start."));
            return cue;
        }
        void Apply(bool append)
        {
            var cue = Read(); int at = list.SelectedIndex;
            Remember();
            if (append || at < 0) cues.Add(cue); else cues[at] = cue;
            cues = cues.OrderBy(x => x.Start).ToList();
            dirty = true; edit = false;
            Refresh(cues.FindIndex(c => ReferenceEquals(c, cue)));
        }
        void Play()
        {
            if (!File.Exists(file.Text)) throw new InvalidDataException(L("请先选择音频。", "Select an audio file first."));
            long from = Subtitle.Milliseconds(start.Text);
            until = Subtitle.Milliseconds(finish.Text);
            if (until <= from) throw new InvalidDataException(L("检查起止时间", "Check the time range"));
            if (playingPath != file.Text)
            {
                playingPath = file.Text;
                player.Open(new Uri(playingPath));
            }
            player.Position = TimeSpan.FromMilliseconds(from);
            player.SpeedRatio=Speed();
            player.Play(); timer.Start();
        }
        string Output(string kind)
        {
            if (edit) Apply(false);
            int conflict=Subtitle.FirstConflict(cues);
            if(conflict>=0)
            {
                Refresh(conflict);
                throw new InvalidDataException(L($"第 {conflict}、{conflict+1} 段时间冲突，请核对后导出。",
                    $"Cues {conflict} and {conflict+1} overlap. Review their timing before export."));
            }
            return Subtitle.Export(cues, kind);
        }
        void Save(string format)
        {
            string value = Output(format);
            if (SavePath(ToolFiles.NewName("transcript", "." + format), format.ToUpperInvariant() + "|*." + format) is string path)
            {
                ToolFiles.Write(path, value); dirty = false; Exported(path); Say(path);
            }
        }
        void NextReview()
        {
            if(edit)Apply(false);
            for(int i=1;i<=cues.Count;i++){
                int index=(selected+i+cues.Count)%cues.Count;
                if(cues[index].Review){Refresh(index);return;}
            }
            Say(L("没有待核对片段。","No flagged cues."));
        }
        void EditRange(bool merge)
        {
            int caret=text.CaretIndex;
            if(edit)Apply(false);
            int at=list.SelectedIndex;
            if(at<0 || merge && at+1>=cues.Count)throw new InvalidDataException(L("请选取有效片段。","Choose a valid cue."));
            var currentCue=cues[at];
            if(merge)
            {
                var next=cues[at+1];
                Remember();
                cues[at]=new(currentCue.Start,Math.Max(currentCue.End,next.End),currentCue.Text+" "+next.Text,true);
                cues.RemoveAt(at+1);
            }
            else
            {
                var parts=currentCue.SplitAt(caret);
                Remember();
                cues[at]=parts.First;cues.Insert(at+1,parts.Second);
            }
            dirty=true;Refresh(at);
        }
        void Locate(bool backwards)
        {
            string term=Required(find.Text,L("查找字幕","Find text in subtitles"));
            if(edit)Apply(false);
            for(int i=1;i<=cues.Count;i++)
            {
                int at=(selected+(backwards?-i:i)+cues.Count*2)%cues.Count;
                int hit=cues[at].Text.IndexOf(term,StringComparison.OrdinalIgnoreCase);
                if(hit<0)continue;
                list.SelectedIndex=at;
                list.ScrollIntoView(cues[at]);
                text.Select(hit,term.Length);
                text.Focus();
                Say($"{at+1} / {cues.Count}    {Subtitle.Clock(cues[at].Start)}");
                return;
            }
            Say(L("没有找到匹配字幕。","No matching subtitle."));
        }
        void Shift()
        {
            if(!long.TryParse(offset.Text.Trim(),out var ms))throw new FormatException(L("请输入整数毫秒。","Enter milliseconds as an integer."));
            if(edit)Apply(false);
            int first=fromCurrent.IsChecked==true?selected:0;
            var next=Subtitle.Shift(cues,first,ms);
            var review=L($"调整 {cues.Count-first} 段 · {ms:+0;-0;0} 毫秒",$"Shift {cues.Count-first} cues by {ms:+0;-0;0} ms")+
                Environment.NewLine+Subtitle.Clock(cues[first].Start)+" → "+Subtitle.Clock(next[first].Start)+
                Environment.NewLine+Subtitle.Clock(cues[^1].End)+" → "+Subtitle.Clock(next[^1].End);
            if(!Confirm(review))return;
            Remember();cues=next;dirty=true;offset.Text="0";Refresh(Math.Max(0,selected));
        }
        find.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Enter){e.Handled=true;Safe(()=>Locate(Keyboard.Modifiers==ModifierKeys.Shift));}
        };
        PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.F3){e.Handled=true;Safe(()=>Locate(Keyboard.Modifiers==ModifierKeys.Shift));}
        };
        void Minutes()
        {
            string transcript=Output("md");
            string note="# "+L("会议纪要","Meeting notes")+" · "+DateTime.Today.ToString("yyyy-MM-dd")+
                Environment.NewLine+Environment.NewLine+"## "+L("结论","Decisions")+Environment.NewLine+"- "+
                Environment.NewLine+Environment.NewLine+"## "+L("跟进事项","Follow-up")+Environment.NewLine+"- [ ] "+
                Environment.NewLine+Environment.NewLine+"## "+L("录音校对","Transcript")+Environment.NewLine+transcript;
            if(SavePath(ToolFiles.NewName("minutes",".md"),"Markdown|*.md") is {} path)
            {ToolFiles.Write(path,note);dirty=false;Exported(path);Say(path);}
        }
        var row = Sheet(Stack(Line(PathPresenter.Wrap(file), Btn(L("选择音频", "Open audio"), () =>
        {
            if (PickMany("Audio / MP4|*.wav;*.mp3;*.m4a;*.wma;*.aac;*.flac;*.mp4", false).FirstOrDefault() is string path) Choose(path);
        })), Row(WorkBtn(L("本机转写", "Transcribe locally"), async token =>
        {
            if (!Replaceable()) { Say(Loc.Get("Cancel")); return; }
            StopAudio();
            var data = await OfflineMedia.Transcribe(file.Text, token);
            if (Alive) Import(data);
        }, true, "Transcribe"), Btn(L("导入字幕或文本", "Open subtitles"), () =>
        {
            if (PickMany("Subtitles|*.srt;*.vtt;*.txt", false).FirstOrDefault() is string path) Choose(path);
        }), Btn(L("粘贴字幕", "Paste subtitles"), () => { if (Replaceable()) Import(Subtitle.Parse(ClipboardText())); }))));
        BindDrop(row, (paths, value) => { if (paths.Length > 0) Choose(paths[0]); else if (value != null && Replaceable()) Import(Subtitle.Parse(value)); });
        Add(row, Hint(L("使用系统语音识别语言包和本地解码器。问号标出待核对的片段。纯文本按每行 5 秒导入。",
            "Uses installed Windows speech and codecs. Check cues marked ?. Plain text imports at five seconds per line.")),
            Line(SearchField(find),Btn(L("下个匹配 · F3","Next · F3"),()=>Locate(false)),Btn(L("下个待核对","Next flagged"),NextReview)),
            cursor,list, Row(Field(L("开始", "Start"), start), Field(L("结束", "End"), finish),
                Field(L("速度","Speed"),speed), Btn(L("试听", "Play cue"), Play), Btn(L("暂停", "Pause"), StopAudio)),
            text, hintsPanel, Row(Btn(L("应用此段", "Update cue"), () => Apply(false), true), Btn(L("增加一段", "Add cue"), () => Apply(true)),
                Btn(L("光标拆分","Split at caret"),()=>EditRange(false),id:"SplitCue"),
                Btn(L("合并下段","Join next"),()=>EditRange(true),id:"MergeCue"),
                Btn(Loc.Get("Actions.Undo"),()=>{
                    if(undo==null)return;
                    if(edit && !Confirm(L("放弃未应用修改并撤销？","Discard these changes and undo?")))return;
                    redo=cues;redoAt=selected;cues=undo;undo=null;dirty=true;Refresh(Math.Clamp(undoAt,0,Math.Max(0,cues.Count-1)));
                }),Btn(L("重做","Redo"),()=>{
                    if(redo==null || edit){Say(L("暂无可重做的步骤。","Nothing to redo."));return;}
                    undo=cues;undoAt=selected;cues=redo;redo=null;dirty=true;Refresh(Math.Clamp(redoAt,0,Math.Max(0,cues.Count-1)));
                }),
                Btn(L("移除此段", "Remove cue"), () =>
                {
                    if (list.SelectedIndex < 0 || !Confirm(L("移除所选字幕段？", "Remove this cue?"))) return;
                    int at = list.SelectedIndex; Remember(); cues.RemoveAt(at); dirty = true; Refresh(Math.Min(at, cues.Count - 1));
                })),
            Row(Field(L("时间偏移 · 毫秒，负数提前","Shift in ms · negative is earlier"),offset),fromCurrent,
                Btn(L("预览校时","Review shift"),Shift),Btn(L("检查重叠","Check overlaps"),()=>{
                    if(edit)Apply(false);
                    int i=Subtitle.FirstConflict(cues);
                    if(i<0)Say(L("没有重叠。","No overlaps."));
                    else {Refresh(i);Say(L($"第 {i}、{i+1} 段重叠。",$"Cues {i} and {i+1} overlap."),true);}
                })),
            Row(Btn("SRT", () => Save("srt")), Btn("VTT", () => Save("vtt")), Btn("TXT", () => Save("txt")),
                Btn("Markdown", () => Save("md")),Btn(L("会议纪要","Meeting notes"),Minutes), Btn(L("保存为速记", "Save quick note"), () => { SaveNote(Output("md")); dirty = false; })));
        _activate = arg => { if (arg?.Files?.FirstOrDefault() is string path) Choose(path); };
    }
}
