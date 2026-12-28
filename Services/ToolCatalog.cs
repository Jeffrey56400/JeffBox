namespace TodoApp.Services;

internal sealed record ToolboxItem(string Id, string Icon, string Section, string Keywords)
{
    internal string Key => "Kit.Tool" + Id;
    public string Subtitle => Id switch
    {
        "Watch" => ToolFiles.T("进程结束与输出检查", "Job and output status"),
        "Deliver" => ToolFiles.T("缺件复核与打包", "Verify and package"),
        "Tables" => ToolFiles.T("核对 Excel、CSV", "Match rows by key"),
        "Pin" => ToolFiles.T("截图、文字与窗口", "Text, images and live views"),
        "Actions" => ToolFiles.T("粘贴、转换与清理", "Paste and transform"),
        "Layout" => ToolFiles.T("保存与恢复位置", "Restore app positions"),
        "Paths" => ToolFiles.T("常用目录和文件", "Find files and folders"),
        "Present" => ToolFiles.T("聚光指针与倒计时", "Spotlight and timer"),
        "Organize" => ToolFiles.T("文件命名与归档", "Organize file copies"),
        "Growth" => ToolFiles.T("找出变大的目录", "Compare folder sizes"),
        "Images" => ToolFiles.T("拼图、压缩与遮挡", "Resize, join and redact"),
        "Guide" => ToolFiles.T("截图生成操作说明", "Make a visual guide"),
        "Clip" => ToolFiles.T("来源链接与批注", "Sources and comments"),
        "Chart" => ToolFiles.T("一键绘制折线与柱状图", "Draw from a table"),
        "Share" => ToolFiles.T("局域网收发文件", "One-time LAN share"),
        "Speech" => ToolFiles.T("录音与字幕编辑", "Audio and subtitles"),
        "Warranty" => ToolFiles.T("票据和期限提醒", "Track important dates"),
        "Split" => ToolFiles.T("聚会与旅行分账", "Split shared expenses"),
        "Cards" => ToolFiles.T("问答与间隔复习", "Spaced practice"),
        "Home" => ToolFiles.T("收纳位置与借出记录", "Locations and loans"),
        _ => Group
    };
    public string Name => Loc.Get(Key);
    public string Summary => Loc.Get("Kit.Desc" + Id);
    public string Group => Loc.Get("Kit.Group" + Section);
    public override string ToString() => Name;

    internal string[] Words {get;}=(Keywords+" "+(Id switch
    {
        "Watch"=>"长任务提醒 Task watcher "+Pinyin.GetInitials("长任务提醒"),
        "Deliver"=>"交付检查 Delivery check "+Pinyin.GetInitials("交付检查"),
        "Tables"=>"表格对比 Compare tables "+Pinyin.GetInitials("表格对比"),
        "Pin"=>"桌面参考贴窗 Pin a reference "+Pinyin.GetInitials("桌面参考贴窗"),
        "Actions"=>"智能操作面板 Quick actions "+Pinyin.GetInitials("智能操作面板"),
        "Layout"=>"窗口布局 Window layouts "+Pinyin.GetInitials("窗口布局"),
        "Paths"=>"文件夹快跳 Folder shortcuts "+Pinyin.GetInitials("文件夹快跳"),
        "Present"=>"演示辅助 Presentation "+Pinyin.GetInitials("演示辅助"),
        "Organize"=>"批量整理 Batch rename "+Pinyin.GetInitials("批量整理"),
        "Growth"=>"磁盘变化 Disk changes "+Pinyin.GetInitials("磁盘变化"),
        "Images"=>"图片处理 Image tools "+Pinyin.GetInitials("图片处理"),
        "Guide"=>"图文步骤 Step guide "+Pinyin.GetInitials("图文步骤"),
        "Clip"=>"网页摘录 Web clippings "+Pinyin.GetInitials("网页摘录"),
        "Chart"=>"快速图表 Quick charts "+Pinyin.GetInitials("快速图表"),
        "Share"=>"手机互传 Phone transfer "+Pinyin.GetInitials("手机互传"),
        "Speech"=>"离线转写 Offline transcript "+Pinyin.GetInitials("离线转写"),
        "Warranty"=>"保修与退换 Warranty tracker "+Pinyin.GetInitials("保修与退换"),
        "Split"=>"费用分摊 Split expenses "+Pinyin.GetInitials("费用分摊"),
        "Cards"=>"复习卡 Review cards "+Pinyin.GetInitials("复习卡"),
        "Home"=>"物品与借还 Home inventory "+Pinyin.GetInitials("物品与借还"),
        _=>""
    })+" "+(Id switch
    {
        "Watch"=>"任务 任务提醒 长任务 任务结束 防止休眠 完成通知 提醒 renwu changrenwutixing",
        "Deliver"=>"检查 打包 文件 文件打包 归档 交付 jiaofujiancha",
        "Tables"=>"两表差异 数据核对 报价单 excel对比 biaogeduibi 表 比较",
        "Pin"=>"图片 文字识别 图片识别 截图识字 截图文字 桌面置顶 参考图 zhuomiancankaotiechuang",
        "Actions"=>"清理换行 合并换行 格式化JSON 动作 zhinengcaozuomianban",
        "Layout"=>"窗口 位置 分屏 分屏布局 chuangkoubuju",
        "Paths"=>"文件 目录 搜索文件 打开目录 打开文件夹 路径 wenjianjiakuaitiao",
        "Present"=>"聚光灯 演示模式 演讲 yanshifuzhu",
        "Organize"=>"批量改名 重命名 piliangzhengli",
        "Growth"=>"磁盘占用 文件大小 cipanbianhua",
        "Images"=>"图片压缩 图片脱敏 图片遮挡 照片压缩 拼接图片 画布 tupianchuli",
        "Guide"=>"图片转PDF 截图教程 说明书 tuwenbuzhou",
        "Clip"=>"摘录网页 网页剪藏 wangyezhailu",
        "Chart"=>"表格 图表 折线图 柱状图 tubiao kuaisutubiao",
        "Share"=>"文件 传文件 传照片 手机传图 发送到手机 shoujihuchuan",
        "Speech"=>"音频转字幕 音频 转文字 语音识别 lixianzhuanxie",
        "Warranty"=>"到期提醒 退换 续费日期 baoxiuyutuihuan",
        "Split"=>"AA分账 聚餐分摊 平摊 feiyongfentan",
        "Cards"=>"背单词 单词 复习单词 记单词 闪卡 fuxika",
        "Home"=>"借出去 借出记录 wupinyujiehuan",
        _=>""
    })).Split(' ',StringSplitOptions.RemoveEmptyEntries);

    internal bool Matches(string term)=>Score(term.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))>=0;
    internal int Score(string[] terms)
    {
        if(terms.Length==0)return 0;
        var name=Name;
        var initials=Pinyin.GetInitials(name);
        int score=0;
        foreach(var term in terms)
        {
            const StringComparison ci=StringComparison.OrdinalIgnoreCase;
            int match;
            if(ToolCatalog.TechnicalTerm(term) is string exact)
            {
                if(Words.Contains(exact,StringComparer.OrdinalIgnoreCase))match=90;
                else if(name.Contains(exact,ci)||Subtitle.Contains(exact,ci))match=75;
                else if(Summary.Contains(exact,ci))match=62;
                else return -1;
            }
            else if(name.Equals(term,ci)||Id.Equals(term,ci))match=100;
            else if(Words.Contains(term,StringComparer.OrdinalIgnoreCase)||initials.Equals(term,ci))match=90;
            else if(name.Contains(term,ci))match=80;
            else if(Subtitle.Contains(term,ci))match=75;
            else if(Words.Any(w=>w.Contains(term,ci)))match=70;
            else if(Summary.Contains(term,ci))match=62;
            else if(initials.StartsWith(term,ci))match=55;
            else if(Id.Contains(term,ci))match=50;
            else if(Pinyin.ScoreSubsequence(term,name)!=null||Pinyin.ScoreSubsequence(term,initials)!=null)match=40;
            else if(Parts(term))match=32;
            else return -1;
            score+=match;
        }
        return score;

        bool Parts(string text)
        {
            if(text.Length is <3 or >20 || text.All(char.IsAscii))return false;
            bool Known(string value)=>name.Contains(value,StringComparison.OrdinalIgnoreCase) ||
                Subtitle.Contains(value,StringComparison.OrdinalIgnoreCase) || Words.Contains(value,StringComparer.OrdinalIgnoreCase) ||
                value.Length>=2 && Summary.Contains(value,StringComparison.OrdinalIgnoreCase);
            for(int i=1;i<text.Length;i++)
            {
                if(i==1 && char.IsAscii(text[0]) || i==text.Length-1 && char.IsAscii(text[^1]))continue;
                if(Known(text[..i]) && Known(text[i..]))return true;
            }
            return false;
        }
    }
}

internal static class ToolCatalog
{
    static readonly HashSet<string> Technical = new(StringComparer.OrdinalIgnoreCase)
    {
        "OCR","SRT","VTT","XLSX","CSV","TSV","JPEG","JPG","PNG","BMP","TIFF","MP3","WAV","M4A","MP4","PDF","ZIP","JSON","URL"
    };
    internal static string? TechnicalTerm(string text)
    {
        string value=text.StartsWith('.')?text[1..]:text;
        return Technical.Contains(value)?value:null;
    }
    internal static readonly ToolboxItem[] All =
    [
        new("Watch", "\uE916", "Desktop", "监控 等待 导出 程序 防休眠 process monitor wait awake"),
        new("Deliver", "\uE7B8", "Files", "文件夹 差异 目录 对比 zip pack folder compare"),
        new("Tables", "\uE9F9", "Data", "Excel xlsx csv tsv 表格 数据 对账 差异"),
        new("Pin", "\uE718", "Desktop", "截图 贴图 截屏 识别 OCR 文字 置顶 pin crop"),
        new("Actions", "\uE945", "Data", "粘贴 去重 转换 排序 格式化 JSON clipboard clean"),
        new("Layout", "\uE8A9", "Desktop", "分屏 快照 恢复 多屏 排列 workspace snap"),
        new("Paths", "\uE8B7", "Files", "收藏 路径 文件搜索 快速跳转 Everything search path"),
        new("Present", "\uE7F4", "Desktop", "倒计时 聚光 隐私 投屏 会议 讲课 spotlight countdown"),
        new("Organize", "\uE8AC", "Files", "改名 重命名 归档 分类 批量 rename files"),
        new("Growth", "\uEDA2", "Files", "硬盘 存储 大文件 空间 磁盘分析 size storage drive"),
        new("Images", "\uEB9F", "Make", "脱敏 马赛克 压缩 拼接 JPG JPEG PNG BMP TIFF 图片 隐私 resize redact"),
        new("Guide", "\uE8A5", "Make", "教程 说明 截图 步骤 PDF markdown documentation"),
        new("Clip", "\uE774", "Make", "阅读 收藏 剪藏 网页 来源 URL article bookmark"),
        new("Chart", "\uE9D2", "Data", "数据可视化 折线 柱状 graph plot CSV 趋势"),
        new("Share", "\uE8EA", "Desktop", "手机 局域网 文件传输 收发 wifi transfer mobile"),
        new("Speech", "\uE720", "Make", "字幕 录音 语音 音频 会议 识别 whisper SRT VTT MP3 WAV M4A MP4"),
        new("Warranty", "\uE73E", "Life", "订单 发票 物品 保修 续费 到期 提醒 receipts expiry"),
        new("Split", "\uE8C7", "Life", "AA 记账 旅行 聚会 结算 费用 money bills"),
        new("Cards", "\uE82D", "Life", "学习 记忆 错题 知识 单词 flashcards learn"),
        new("Home", "\uE80F", "Life", "收纳 借出 归还 家庭 物品 借还 查找 loan location")
    ];

    internal static readonly ToolboxItem[] More =
    [
        new("Desk","\uE823","Desk","继续处理 工作台 待核对 草稿 进度 resume pending"),
        new("Activity","\uE81C","Desk","操作历史 安全撤销 导出记录 history undo"),
        new("Recipe","\uE8F1","Desk","交付方案 工作流 流程模板 workflow recipe"),
        new("Week","\uE787","Desk","工作容量 每周负荷 空档推荐 现在能做什么 capacity available schedule"),
        new("Peek","\uE8A1","Desk","文件快速预览 快看 peek preview"),
        new("Drop","\uE896","Desk","桌面投递区 暂存 拖入 文件收纳 drop stage"),
        new("Scene","\uE7F8","Desk","恢复项目现场 项目快照 profiles snapshot project scene"),
        new("FindSetting","\uE713","Desk","设置查找 查找设置 外观偏好 options settings")
    ];
    internal static ToolboxItem? Find(string? id) => All.FirstOrDefault(r => r.Id == id || r.Key == id) ??
        More.FirstOrDefault(r=>r.Id==id || r.Key==id);

    internal static IEnumerable<ToolboxItem> Ordered(string query,ToolPreferences? prefs=null)
    {
        var terms=query.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        return All.Select(t=>(Tool:t,Score:t.Score(terms),Favorite:prefs?.Favorites.IndexOf(t.Id)??-1))
          .Where(t=>t.Score>=0).OrderByDescending(t=>t.Score).ThenBy(t=>t.Favorite<0?int.MaxValue:t.Favorite)
          .Select(t=>t.Tool);
    }

    internal static IEnumerable<SearchResult> Search(string query,ToolPreferences? prefs=null)
    {
        foreach(var item in Ordered(query,prefs).Concat(More.Where(t=>t.Matches(query))))
        {
            if(prefs?.Disabled.Contains(item.Id)==true)continue;
            var reason=item.Words.FirstOrDefault(w=>query.Length>0 && w.Equals(query,StringComparison.OrdinalIgnoreCase));
            yield return new(SearchKind.Command,item.Key,item.Name,reason==null?item.Summary:reason+" · "+item.Subtitle);
        }
    }
}

public sealed record ToolPreferences
{
    public int CardLimit {get;init;}
    public bool PersonalSearch {get;init;}
    public bool KeepOperations {get;init;}
    public string Density {get;init;}="auto";
    public List<string> Favorites { get; init; } = [];
    public HashSet<string> Disabled { get; init; } = [];
}

internal sealed record ToolInput(string? Text = null, string[]? Files = null, string? Source = null, string? Title = null,
    System.Windows.Media.Imaging.BitmapSource? Picture = null,StudioRecipe? Recipe=null);
