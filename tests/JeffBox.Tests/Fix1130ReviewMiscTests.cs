using System.IO;
using System.Windows.Controls;
using System.Windows.Documents;
using TodoApp.Services;

namespace JeffBox.Tests;

/// <summary>
/// 独立评审修复（杂项组）回归测试：
/// 导出/打印中被策略跳过的图片占位文案、损坏备份剪枝的时间戳口径。
/// </summary>
public class Fix1130ReviewMiscTests
{
    // ---------- M1：被类型/大小规则跳过的图片不应显示为「图片缺失」 ----------

    [Fact]
    public void ImageNotEmbedded_HasDistinctTextInBothLanguages()
    {
        var prev = Loc.Lang;
        try
        {
            // 新键中英各一条、非空，且与 ImageMissing 区分开（Loc.Get 查不到时原样返回键名）
            Loc.Init("zh");
            var zh = Loc.Get("ImageNotEmbedded");
            Loc.Init("en");
            var en = Loc.Get("ImageNotEmbedded");
            Assert.NotEqual("ImageNotEmbedded", zh);
            Assert.NotEqual("ImageNotEmbedded", en);
            Assert.NotEqual(Loc.Get("ImageMissing"), en);
            Loc.Init("zh");
            Assert.NotEqual(Loc.Get("ImageMissing"), zh);
        }
        finally
        {
            Loc.Init(prev);
        }
    }

    [Fact]
    public void Export_Print_PolicySkippedImage_ShowsNotEmbeddedPlaceholderNotMissing()
    {
        using var sb = new SandboxScope();
        var dir = sb.PathInData("imgs");
        Directory.CreateDirectory(dir);
        var ico = Path.Combine(dir, "app.ico");
        var big = Path.Combine(dir, "big.png");
        var gone = Path.Combine(dir, "gone.png");
        // 存在但类型不在白名单
        File.WriteAllBytes(ico, [0, 0, 1, 0, 1, 0]);
        // 存在但超过 8MB 上限：稀疏文件瞬间创建，不必真写 8MB 零字节
        using (var fs = new FileStream(big, FileMode.Create, FileAccess.Write))
            fs.SetLength(MdExport.MaxEmbeddedImageBytes + 1);
        // gone.png 不存在：附件真的丢了

        string? Resolver(string name) => Path.Combine(dir, name);
        var md = $"![ico]({ico})\n\n![big]({big})\n\n![gone]({gone})";
        var skippedText = Loc.Get("ImageNotEmbedded");
        var missingText = Loc.Get("ImageMissing");
        Assert.NotEqual(skippedText, missingText);

        // HTML 导出：被策略跳过 → 新文案；文件缺失 → 旧文案
        var html = MdExport.ToHtml(md, Resolver, "t", darkTheme: false);
        Assert.Equal(2, html.Split(skippedText).Length - 1);
        Assert.Equal(1, html.Split(missingText).Length - 1);
        Assert.Contains($"🖼 ico · {skippedText}", html);
        Assert.Contains($"🖼 big · {skippedText}", html);
        Assert.Contains($"🖼 gone · {missingText}", html);
        Assert.DoesNotContain("<img", html);

        // 打印路径同口径
        WpfStaHost.Run(() =>
        {
            var flow = MdExport.BuildFlowDocument(md, Resolver);
            var placeholders = new List<string>();
            foreach (var blk in flow.Blocks)
            {
                if (blk is Paragraph p)
                    placeholders.Add(new TextRange(p.ContentStart, p.ContentEnd).Text);
            }
            Assert.Contains($"🖼 ico · {skippedText}", placeholders);
            Assert.Contains($"🖼 big · {skippedText}", placeholders);
            Assert.Contains($"🖼 gone · {missingText}", placeholders);
            Assert.Equal(2, placeholders.Count(t => t.EndsWith(skippedText)));
            Assert.Equal(1, placeholders.Count(t => t.EndsWith(missingText)));
        });
    }

    // ---------- M5：损坏备份剪枝的时间戳口径要一致（文件名时间戳是本地时间） ----------

    [Fact]
    public void CorruptBackups_Prune_RenamedNewerBackupSurvivesAgainstOlderAutoNamed()
    {
        using var sb = new SandboxScope();
        var src = sb.PathInData("data.json");
        File.WriteAllText(src, "v1");

        // 自动命名（文件名含本地时间戳）但较旧：时间戳为 1 小时前
        var olderAuto = Path.Combine(sb.DataDir, $"data.json.corrupt-{DateTime.Now.AddHours(-1):yyyyMMdd-HHmmss-fff}-0001");
        File.WriteAllText(olderAuto, "older");
        // 手工改名（文件名里没有时间戳）但较新：解析失败只能退回 mtime 排序，mtime 为现在
        var newerManual = Path.Combine(sb.DataDir, "data.json.corrupt-manual-rename");
        File.WriteAllText(newerManual, "newer");
        File.SetLastWriteTime(newerManual, DateTime.Now);

        // 再备份一次触发剪枝：除新备份外只保留 1 份，被剪掉的应是较旧的自动命名文件
        Assert.NotNull(CorruptBackups.Backup(src, keep: 2));

        Assert.True(File.Exists(newerManual),
            "较新的手工改名备份被误剪：回退用了 UTC mtime，与本地时间的文件名时间戳混排后凭空早了时区偏移的小时数");
        Assert.False(File.Exists(olderAuto), "应剪掉较旧的自动命名备份");
        Assert.Equal(2, Directory.GetFiles(sb.DataDir, "data.json.corrupt-*").Length);
    }
}
