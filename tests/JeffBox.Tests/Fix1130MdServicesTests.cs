using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using TodoApp.Services;

namespace JeffBox.Tests;

/// <summary>
/// 2026-11-30 发布前缺陷修复回归测试：笔记数据服务组
/// （MdFileIo / MdDraftStore / MdAssetCleaner / MdFolderIndex / MdClipboard）。
/// </summary>
public class Fix1130MdServicesTests
{
    // ---------- 修复项 1：UTF-16（含 BOM 与无 BOM 启发式）的识别与编码保持 ----------

    [Fact]
    public void FileIo_Utf16WithBom_DecodesAndWritesBackWithSameEncoding()
    {
        using var sb = new SandboxScope();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        const string text = "# 笔记\n\nUTF-16 内容 with ASCII mixed\n";

        var lePath = sb.PathInData("utf16le.md");
        var bePath = sb.PathInData("utf16be.md");
        File.WriteAllBytes(lePath, Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray());
        File.WriteAllBytes(bePath, Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes(text)).ToArray());

        // UTF-16LE（FF FE BOM，PowerShell 5.1 Out-File 默认形态）
        var (leText, leEnc) = MdFileIo.ReadSmart(lePath);
        Assert.Equal(text, leText);
        Assert.Equal("utf-16", leEnc.WebName);
        MdFileIo.WriteSmart(lePath, leText + "!", leEnc);
        var leBytes = File.ReadAllBytes(lePath);
        Assert.Equal((byte)0xFF, leBytes[0]);
        Assert.Equal((byte)0xFE, leBytes[1]);
        Assert.Equal(Encoding.Unicode.GetBytes(text + "!"), leBytes.Skip(2).ToArray());

        // UTF-16BE（FE FF BOM，Notepad「Unicode」大端形态）
        var (beText, beEnc) = MdFileIo.ReadSmart(bePath);
        Assert.Equal(text, beText);
        Assert.Equal("utf-16BE", beEnc.WebName);
        MdFileIo.WriteSmart(bePath, beText + "!", beEnc);
        var beBytes = File.ReadAllBytes(bePath);
        Assert.Equal((byte)0xFE, beBytes[0]);
        Assert.Equal((byte)0xFF, beBytes[1]);
        Assert.Equal(Encoding.BigEndianUnicode.GetBytes(text + "!"), beBytes.Skip(2).ToArray());
    }

    [Fact]
    public void FileIo_Utf16WithoutBom_HeuristicDetectsAndKeepsContent()
    {
        using var sb = new SandboxScope();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        const string text = "无 BOM 的 UTF-16 正文 plain ascii body\n- list item\n";

        var lePath = sb.PathInData("utf16le-nobom.md");
        var bePath = sb.PathInData("utf16be-nobom.md");
        File.WriteAllBytes(lePath, Encoding.Unicode.GetBytes(text));
        File.WriteAllBytes(bePath, Encoding.BigEndianUnicode.GetBytes(text));

        var (leText, leEnc) = MdFileIo.ReadSmart(lePath);
        Assert.Equal(text, leText);
        Assert.Equal("utf-16", leEnc.WebName);
        Assert.Empty(leEnc.GetPreamble());
        MdFileIo.WriteSmart(lePath, leText, leEnc);
        Assert.True(File.ReadAllBytes(lePath).Length > 0);
        Assert.Equal(text, Encoding.Unicode.GetString(File.ReadAllBytes(lePath)));

        var (beText, beEnc) = MdFileIo.ReadSmart(bePath);
        Assert.Equal(text, beText);
        Assert.Equal("utf-16BE", beEnc.WebName);
        Assert.Empty(beEnc.GetPreamble());
    }

    [Fact]
    public void FileIo_HeuristicDoesNotMisfireOnUtf8AndGb18030()
    {
        using var sb = new SandboxScope();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gb = Encoding.GetEncoding("GB18030");

        var utf8Path = sb.PathInData("still-utf8.md");
        File.WriteAllBytes(utf8Path, new UTF8Encoding(false).GetBytes("# 中文标题\n\n正文 ASCII mixed 内容\n"));
        var (utf8Text, utf8Enc) = MdFileIo.ReadSmart(utf8Path);
        Assert.Equal("# 中文标题\n\n正文 ASCII mixed 内容\n", utf8Text);
        Assert.False(MdFileIo.HasUtf8Bom(utf8Enc));
        Assert.Equal("utf-8", utf8Enc.WebName);

        var gbPath = sb.PathInData("still-gb.md");
        File.WriteAllBytes(gbPath, gb.GetBytes("GB18030中文编码"));
        var (gbText, gbEnc) = MdFileIo.ReadSmart(gbPath);
        Assert.Equal("GB18030中文编码", gbText);
        Assert.Equal(gb.CodePage, gbEnc.CodePage);
    }

    // ---------- 修复项 2：损坏 draft.json 的备份清理与启动清理入口 ----------

    [Fact]
    public void DraftStore_CorruptJson_BackedUpAsCorruptAndCleared()
    {
        using var sb = new SandboxScope();
        Directory.CreateDirectory(MdDraftStore.DraftDir);
        Directory.CreateDirectory(MdDraftStore.DraftAssetsDir);
        File.WriteAllBytes(Path.Combine(MdDraftStore.DraftAssetsDir, "img-keep.png"), [1, 2, 3, 4]);
        const string corruptJson = "{ this is not json";
        var draftFile = Path.Combine(MdDraftStore.DraftDir, "draft.json");
        File.WriteAllText(draftFile, corruptJson, MdFileIo.Utf8NoBom);

        // 损坏草稿不应被当作可恢复内容，也不应永久残留
        Assert.False(MdDraftStore.HasPendingDraft());
        Assert.False(File.Exists(draftFile));
        Assert.False(Directory.Exists(MdDraftStore.DraftAssetsDir));

        // 损坏内容按 .corrupt 策略留了底，可人工找回
        var backups = Directory.GetFiles(MdDraftStore.DraftDir, "draft.json.corrupt-*");
        Assert.Single(backups);
        Assert.Equal(corruptJson, File.ReadAllText(backups[0]));

        // 清理后不会反复进入损坏分支
        Assert.False(MdDraftStore.HasPendingDraft());
        Assert.Single(Directory.GetFiles(MdDraftStore.DraftDir, "draft.json.corrupt-*"));
    }

    [Fact]
    public void DraftStore_ExpiredCorruptJson_BackedUpAsCorruptBeforeCleanup()
    {
        using var sb = new SandboxScope();
        Directory.CreateDirectory(MdDraftStore.DraftDir);
        Directory.CreateDirectory(MdDraftStore.DraftAssetsDir);
        File.WriteAllBytes(Path.Combine(MdDraftStore.DraftAssetsDir, "img-old.png"), [1, 2, 3, 4]);
        const string corruptJson = "{ this is not json";
        var draftFile = Path.Combine(MdDraftStore.DraftDir, "draft.json");
        File.WriteAllText(draftFile, corruptJson, MdFileIo.Utf8NoBom);
        File.SetLastWriteTimeUtc(draftFile, DateTime.UtcNow.AddDays(-31)); // 超过保留期

        // 启动清理对超过保留期的损坏 draft.json：先按 .corrupt 策略留底再清理，与 TryLoad 分支口径一致（修复前直接删）
        MdDraftStore.CleanupExpired();
        Assert.False(File.Exists(draftFile));
        Assert.False(Directory.Exists(MdDraftStore.DraftAssetsDir));

        // 损坏内容留了底，可人工找回
        var backups = Directory.GetFiles(MdDraftStore.DraftDir, "draft.json.corrupt-*");
        Assert.Single(backups);
        Assert.Equal(corruptJson, File.ReadAllText(backups[0]));
    }

    [Fact]
    public void DraftStore_TryLoad_IgnoresNonNoteOrRelativeFilePath_AndRestoresAsUntitled()
    {
        using var sb = new SandboxScope();
        // 恶意 / 损坏备份里的草稿：FilePath 指向一个已存在、但不是笔记的文件，且内容与草稿完全相同
        var docxPath = sb.PathInData("important.docx");
        File.WriteAllText(docxPath, "same content");
        MdDraftStore.Save(docxPath, MdFileIo.Utf8NoBom, "same content");
        var draft = MdDraftStore.TryLoad();
        // 修复前：对任意存在的路径都做读取比对 → 内容相同就把草稿当冗余清掉（草稿丢失，且读了不该读的文件）
        Assert.NotNull(draft);
        Assert.Null(draft!.FilePath); // 按未命名草稿恢复：不重新关联到 .docx
        Assert.Equal("same content", draft.Content);

        // 相对路径会按进程 CWD 解析：一律拒绝，同样按未命名草稿恢复
        var prevCwd = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(sb.DataDir);
            File.WriteAllText("relative.md", "same content");
            MdDraftStore.Save("relative.md", MdFileIo.Utf8NoBom, "same content");
            draft = MdDraftStore.TryLoad();
            Assert.NotNull(draft);
            Assert.Null(draft.FilePath);
            Assert.Equal("same content", draft.Content);
        }
        finally
        {
            Directory.SetCurrentDirectory(prevCwd);
        }
    }

    [Fact]
    public void DraftStore_IsAcceptableDraftFilePath_RequiresRootedNoteExtensionAndExistingFile()
    {
        using var sb = new SandboxScope();
        foreach (var name in new[] { "a.md", "b.txt", "c.MARKDOWN", "d.docx" })
            File.WriteAllText(sb.PathInData(name), "x");

        // 绝对路径 + .md/.markdown/.txt + 文件存在，三者缺一不可（与笔记视图恢复草稿时的判定共用同一规则）
        Assert.True(MdDraftStore.IsAcceptableDraftFilePath(sb.PathInData("a.md")));
        Assert.True(MdDraftStore.IsAcceptableDraftFilePath(sb.PathInData("b.txt")));
        Assert.True(MdDraftStore.IsAcceptableDraftFilePath(sb.PathInData("c.MARKDOWN")));
        Assert.False(MdDraftStore.IsAcceptableDraftFilePath(sb.PathInData("missing.md")));
        Assert.False(MdDraftStore.IsAcceptableDraftFilePath(sb.PathInData("d.docx")));
        Assert.False(MdDraftStore.IsAcceptableDraftFilePath("relative.md"));
        Assert.False(MdDraftStore.IsAcceptableDraftFilePath(null));
        Assert.False(MdDraftStore.IsAcceptableDraftFilePath(""));
        Assert.False(MdDraftStore.IsAcceptableDraftFilePath("   "));
    }

    [Fact]
    public void DraftStore_LockedJson_NotCleared()
    {
        using var sb = new SandboxScope();
        MdDraftStore.Save(null, MdFileIo.Utf8NoBom, "fresh draft content");
        var draftFile = Path.Combine(MdDraftStore.DraftDir, "draft.json");

        using (new FileStream(draftFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            // 瞬时占用导致读不动：不提示恢复，也绝不误清草稿
            Assert.False(MdDraftStore.HasPendingDraft());
            Assert.True(File.Exists(draftFile));
        }

        // 解锁后恢复正常
        Assert.True(MdDraftStore.HasPendingDraft());
    }

    [Fact]
    public void DraftStore_EntryPointCleansExpiredDraftAndItsAssets_OnEveryCall()
    {
        using var sb = new SandboxScope();
        Directory.CreateDirectory(MdDraftStore.DraftAssetsDir);
        File.WriteAllBytes(Path.Combine(MdDraftStore.DraftAssetsDir, "img-old.png"), [1, 2, 3, 4]);
        var draftFile = Path.Combine(MdDraftStore.DraftDir, "draft.json");

        // 没有草稿只剩 assets：入口不误报有待恢复的草稿（未过期的孤儿 assets 留给按年龄的清理）
        Assert.False(MdDraftStore.HasPendingDraft());
        MdDraftStore.Save(null, MdFileIo.Utf8NoBom, "expired draft");
        BumpDraftAge(draftFile, days: 31);

        // 31 天前的草稿连同 assets 在入口（TryLoad 自身的过期判断）被清理
        Assert.False(MdDraftStore.HasPendingDraft());
        Assert.False(File.Exists(draftFile));
        Assert.False(Directory.Exists(MdDraftStore.DraftAssetsDir));

        // 再次写入过期草稿：每次进入入口都会清理，不依赖任何「只跑一次」的启动清理
        MdDraftStore.Save(null, MdFileIo.Utf8NoBom, "expired again");
        BumpDraftAge(draftFile, days: 31);
        Assert.False(MdDraftStore.HasPendingDraft());
        Assert.False(File.Exists(draftFile));
    }

    static void BumpDraftAge(string draftFile, int days)
    {
        var data = JsonSerializer.Deserialize(File.ReadAllText(draftFile), MdDraftJsonContext.Default.MdDraftData)!;
        data.SavedAtUtcTicks = DateTime.UtcNow.AddDays(-days).Ticks;
        File.WriteAllText(draftFile, JsonSerializer.Serialize(data, MdDraftJsonContext.Default.MdDraftData), MdFileIo.Utf8NoBom);
    }

    // ---------- 修复项 3：孤儿图片扫描覆盖子目录文档、.txt 文档与 ../assets 引用 ----------

    [Fact]
    public void OrphanScan_ProtectsReferencesFromSubDirDocsAndTxtDocs()
    {
        using var sb = new SandboxScope();
        var docDir = sb.PathInData("notes");
        var assetsDir = Path.Combine(docDir, "assets");
        var subDir = Path.Combine(docDir, "2024");
        Directory.CreateDirectory(assetsDir);
        Directory.CreateDirectory(subDir);

        File.WriteAllText(Path.Combine(docDir, "a.md"), "# top\n\n无引用\n", MdFileIo.Utf8NoBom);
        // 子目录文档以 ../assets/ 引用上级 assets（渲染端可正常显示）
        File.WriteAllText(Path.Combine(subDir, "old.md"), "# old\n\n![i](../assets/sub-ref.png)\n", MdFileIo.Utf8NoBom);
        // .txt 文档同样可以引用 assets
        File.WriteAllText(Path.Combine(docDir, "refs.txt"), "![t](assets/txt-ref.png)\n", MdFileIo.Utf8NoBom);

        var subRef = Path.Combine(assetsDir, "sub-ref.png");
        var txtRef = Path.Combine(assetsDir, "txt-ref.png");
        var orphan = Path.Combine(assetsDir, "orphan.png");
        foreach (var p in new[] { subRef, txtRef, orphan })
            File.WriteAllBytes(p, [1, 2, 3, 4]);

        var scan = MdAssetCleaner.FindOrphanImages(docDir);
        Assert.False(scan.HadReadErrors);
        Assert.DoesNotContain(subRef, scan.OrphanFiles);
        Assert.DoesNotContain(txtRef, scan.OrphanFiles);
        Assert.Equal(orphan, Assert.Single(scan.OrphanFiles));
    }

    [Fact]
    public void OrphanScan_LockedSubDirDoc_AbortsScan()
    {
        using var sb = new SandboxScope();
        var docDir = sb.PathInData("notes");
        var assetsDir = Path.Combine(docDir, "assets");
        var subDir = Path.Combine(docDir, "2024");
        Directory.CreateDirectory(assetsDir);
        Directory.CreateDirectory(subDir);

        File.WriteAllText(Path.Combine(docDir, "a.md"), "# top\n", MdFileIo.Utf8NoBom);
        var subDoc = Path.Combine(subDir, "old.md");
        File.WriteAllText(subDoc, "![i](../assets/sub-ref.png)\n", MdFileIo.Utf8NoBom);
        var subRef = Path.Combine(assetsDir, "sub-ref.png");
        File.WriteAllBytes(subRef, [1, 2, 3, 4]);

        // 被独占锁定的子目录文档读不了：带着不完整引用信息删除会误删，必须中止
        using (new FileStream(subDoc, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var scan = MdAssetCleaner.FindOrphanImages(docDir);
            Assert.True(scan.HadReadErrors);
            Assert.Empty(scan.OrphanFiles);
        }
    }

    // ---------- 修复项 4：目录枚举跳过 ReparsePoint（junction/symlink） ----------

    [Fact]
    public async Task FolderIndex_SkipsJunctionDirs_InsteadOfIndexingThroughThem()
    {
        using var sb = new SandboxScope();
        var root = sb.PathInData("notes");
        var sub = Path.Combine(root, "sub");
        var elsewhere = sb.PathInData("elsewhere");
        Directory.CreateDirectory(sub);
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(root, "a.md"), "root doc visible", MdFileIo.Utf8NoBom);
        File.WriteAllText(Path.Combine(elsewhere, "b.md"), "outside doc", MdFileIo.Utf8NoBom);

        // junction 指向目录树外的兄弟目录：修复后不应被跟随索引
        CreateJunction(Path.Combine(sub, "linked"), elsewhere);

        var index = new MdFolderIndex();
        Assert.Equal(1, await index.BuildOrRefreshAsync(root));
        Assert.Single(index.Search("root doc visible"));
        Assert.Empty(index.Search("outside doc"));
    }

    [Fact]
    public async Task FolderIndex_CyclicJunction_CannotLoopEnumerationForever()
    {
        using var sb = new SandboxScope();
        var root = sb.PathInData("notes");
        var sub = Path.Combine(root, "sub");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(root, "a.md"), "cycle guard visible", MdFileIo.Utf8NoBom);

        // 环状 junction：sub/loop → root。修复前被入栈会无限枚举（无法取消也无结果）
        CreateJunction(Path.Combine(sub, "loop"), root);

        var index = new MdFolderIndex();
        var task = index.BuildOrRefreshAsync(root);
        // 上限压到 10 秒：回归时在 CI 的 25 秒挂起判定之前给出明确的断言失败
        var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.True(completed == task, "目录枚举未能终止（环状 junction 被跟随）");
        Assert.Equal(1, index.DocumentCount);
        Assert.Single(index.Search("cycle guard"));
    }

    static void CreateJunction(string linkPath, string targetPath)
    {
        // junction 无需管理员权限，用 mklink /J 构造真实 reparse point；
        // 等待上限、超时 Kill 与失败信息统一在共享实现里
        Fix1130PersistenceTests.CreateJunctionWithTimeout(linkPath, targetPath);
        Assert.True(Directory.Exists(linkPath), $"junction 创建失败: {linkPath} -> {targetPath}");
    }

    // ---------- 修复项 5：剪贴板声称有图但取不到位图时放行默认粘贴 ----------

    [Fact]
    public void Clipboard_ClaimsImageButUnobtainable_AllowsDefaultPaste()
    {
        using var sb = new SandboxScope();
        var draftAssets = Path.Combine(sb.PathInData("md-drafts"), "assets");

        var relPaths = new List<string>();
        var blank = true;
        WpfStaHost.Run(() =>
        {
            try
            {
                // 经真实 OLE 剪贴板（MdClipboard 直接用 System.Windows.Clipboard 静态类，无注入点可替代）。
                // 非交互会话或剪贴板被占用时，WPF 内部约 1 秒重试后会抛 ExternalException，不会无限等待；
                // 这里转成明确的失败信息，便于区分环境问题与功能回归
                try
                {
                    Clipboard.SetDataObject(new BrokenImageClipboardData());
                }
                catch (ExternalException ex)
                {
                    Assert.Fail($"系统剪贴板不可用（HRESULT=0x{ex.HResult:X8}），本用例需要交互式会话的 OLE 剪贴板：{ex.Message}");
                }
                WpfStaHost.Pump();
                var result = MdClipboard.TryPasteImages(null, draftAssets, out var paths, out var blankDetected);
                relPaths = paths;
                blank = blankDetected;
                Assert.False(result, "取不到位图时应放行默认粘贴而不是吞掉粘贴");
            }
            finally
            {
                // 用完清理；清理失败不影响断言结果
                try { Clipboard.Clear(); } catch { }
            }
        });
        Assert.Empty(relPaths);
        Assert.False(blank);
        Assert.False(Directory.Exists(draftAssets) && Directory.EnumerateFiles(draftAssets).Any());
    }

    /// <summary>模拟某些应用向剪贴板注册了 image 格式但数据取不出来的剪贴板（GetImage 取不到位图）。</summary>
    private sealed class BrokenImageClipboardData : System.Windows.IDataObject
    {
        public object? GetData(string format) => GetData(format, autoConvert: true);
        public object? GetData(Type format) => null;
        public object? GetData(string format, bool autoConvert) =>
            format == DataFormats.Bitmap
                ? throw new InvalidOperationException("模拟剪贴板位图数据取不出来")
                : null;
        public bool GetDataPresent(Type format) => false;
        public bool GetDataPresent(string format) => GetDataPresent(format, autoConvert: true);
        public bool GetDataPresent(string format, bool autoConvert) => format == DataFormats.Bitmap;
        public string[] GetFormats() => GetFormats(autoConvert: false);
        public string[] GetFormats(bool autoConvert) => [DataFormats.Bitmap];
        public void SetData(object data) => throw new NotSupportedException();
        public void SetData(string format, object data) => throw new NotSupportedException();
        public void SetData(Type format, object data) => throw new NotSupportedException();
        public void SetData(string format, object data, bool autoConvert) => throw new NotSupportedException();
    }
}
