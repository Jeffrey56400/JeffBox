using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp.Services;

namespace TodoApp.Views;
using UserControl = System.Windows.Controls.UserControl;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using DragEventArgs = System.Windows.DragEventArgs;
using DataFormats = System.Windows.DataFormats;
using Button = System.Windows.Controls.Button;
using DataObject = System.Windows.DataObject;
using DataObjectPastingEventArgs = System.Windows.DataObjectPastingEventArgs;
using IDataObject = System.Windows.IDataObject;

/// <summary>
/// Markdown 编辑阅读器：支持「编辑 ⇄ 预览」、宽窗口分屏实时预览（防抖增量刷新）、
/// 虚拟化块渲染、单遍大纲 O(1) 跳转、编码与 BOM 保持、原子保存、预览态 Ctrl+F、
/// 划词复制、滚动同步、剪贴板贴图、草稿自动暂存/崩溃恢复、外部修改监测、HTML/PDF 导出及跨文档检索。
/// </summary>
public partial class MdToolView : UserControl
{
    sealed record PreviewMatch(int BlockIndex, int CharOffset, int Length);

    sealed class SearchHitItem
    {
        public required MdSearchHit Hit { get; init; }
        public string RelativePath => Hit.RelativePath;
        public string Snippet => Hit.Snippet;
        public string LineDisplay => $"L{Hit.LineNumber + 1}";
    }

    string? _file;
    Encoding _encoding = MdFileIo.Utf8NoBom;
    string _docText = "";           // >2MB 只读文档内容：不塞入 Editor.Text，节省双份大内存
    bool _dirty;
    bool _previewMode;
    bool _splitWanted;
    bool _splitActive;
    bool _loading;
    bool _readOnly;
    bool _fileLocked;               // NTFS 只读属性或超大文件：Editor 置 IsReadOnly
    bool _userNew;                  // 用户主动新建过：切回本页时不自动恢复 RecentMd
    bool _recoveryChecked;
    bool _openingExternal;
    bool _fileActionBusy;
    bool _onShownQueued;
    bool _recoveringDraft;
    bool _findNoMatch;
    bool _syncingScroll;
    bool _eventsHooked;
    bool? _outlineUserOpen;
    bool _closingMorePopupProgrammatically;
    bool _suppressNextMoreBtnOpen;
    int _cachedLineCount = 1;
    int _cachedCharCount;
    string? _cachedStatsSourceRef;
    int _cachedStatsSourceLen = -1;
    double _splitRatio = 0.5;
    Window? _hostWindow;

    MdDocument _doc = MarkdownLite.Parse("");
    long _docVersion;
    long _editorRevision;
    long _renderedRevision;
    ObservableCollection<MdBlock> _previewBlocks = new();
    VirtualizingStackPanel? _previewVsp;
    ScrollViewer? _previewHost;
    int _pendingJumpBlock = -1;
    readonly List<(int Level, string Title, int BlockIndex)> _outline = new();
    readonly MdPreviewSelection _selection;

    // 预览搜索状态
    readonly List<PreviewMatch> _previewMatches = new();
    string _previewFindQuery = "";
    string _matchedText = "";
    long _matchedRevision = -1;
    int[] _matchOffsets = [];
    long _previewFindDocVersion = -1;
    int _previewFindIdx = -1;

    // 分屏防抖增量刷新 / 草稿暂存 / 外部文件监控 / 跨文档搜索
    readonly DispatcherTimer _splitRenderTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly DispatcherTimer _draftTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    readonly DispatcherTimer _watcherTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    // 自写盘抑制窗内到达的外部修改事件：窗口过期后补查一次（Interval 按剩余抑制时间动态设置）
    readonly DispatcherTimer _suppressRecheckTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    readonly DispatcherTimer _folderSearchTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };

    FileSystemWatcher? _watcher;
    long _suppressWatchUntil;
    long _lastDiskWriteTicks;
    long _lastDiskLength;
    bool _pendingExternalCheck;

    readonly MdFolderIndex _folderIndex = new();
    CancellationTokenSource? _folderSearchCts;

    // 超过 2MB 自动切只读阅读
    const long ReadOnlyBytes = 2 * 1024 * 1024;
    const double SplitMinWidth = 600;
    const double NarrowSidebarThreshold = 640;
    const double CompactFolderSearchThreshold = 520;
    const double FolderSearchCompactWidth = 216;
    const double FolderSearchDefaultWidth = 262;
    public const double SinglePanePreviewMaxWidth = 820.0;

    public static readonly DependencyProperty PreviewColumnMaxWidthProperty = DependencyProperty.Register(
        nameof(PreviewColumnMaxWidth), typeof(double), typeof(MdToolView),
        new PropertyMetadata(SinglePanePreviewMaxWidth));

    public double PreviewColumnMaxWidth
    {
        get => (double)GetValue(PreviewColumnMaxWidthProperty);
        set => SetValue(PreviewColumnMaxWidthProperty, value);
    }

    public bool IsDirty => _dirty;
    internal bool DraftPending { get; private set; }

    string CurrentText => _readOnly ? _docText : Editor.Text;

    public void FocusEditor()
    {
        if (_previewMode) PreviewList.Focus();
        else Editor.Focus();
    }

    public MdToolView()
    {
        InitializeComponent();
        Editor.SelectionChanged+=(_,_)=>RefreshSelectionTools();
        _selection = new MdPreviewSelection(PreviewList, GetFullPreviewPlainText);
        PreviewList.Tag = (Func<string, string?>)ResolveImage;
        PreviewList.SetValue(MarkdownLite.LinkNavigateCallbackProperty, (Func<Uri, bool>)OnPreviewLinkNavigate);
        PreviewList.ItemsSource = _previewBlocks;
        UpdateLinkBaseDir();
        UpdatePreviewInteractivity();
        RecentBtn.Click += RecentBtn_Click;

        DataObject.AddPastingHandler(Editor, OnEditorPaste);
        Editor.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Editor_ScrollChanged));

        _splitRenderTimer.Tick += (_, _) =>
        {
            _splitRenderTimer.Stop();
            if (_readOnly) return;
            if (_splitActive)
                ApplyIncrementalPreviewUpdate();
            else if (!_previewMode)
            {
                RefreshOutlineOnly();
                UpdateStatusSummary();
            }
        };
        _draftTimer.Tick += (_, _) =>
        {
            _draftTimer.Stop();
            SaveDraftNow();
        };
        _watcherTimer.Tick += (_, _) =>
        {
            _watcherTimer.Stop();
            CheckExternalChange();
        };
        _suppressRecheckTimer.Tick += (_, _) =>
        {
            _suppressRecheckTimer.Stop();
            CheckExternalChange();
        };
        _folderSearchTimer.Tick += (_, _) =>
        {
            _folderSearchTimer.Stop();
            RunFolderQuery();
        };

        Loaded += MdToolView_Loaded;
        Unloaded += MdToolView_Unloaded;
        SizeChanged += (_, _) =>
        {
            UpdateResponsiveSidebars();
            UpdateSplitState();
        };
        IsVisibleChanged += (_, _) => SyncVisibilityState();
        FolderSearchPanel.IsVisibleChanged += (_, _) =>
        {
            if (FolderSearchPanel.Visibility == Visibility.Visible)
                UpdateResponsiveSidebars();
        };

        var st = AppSettings.Current;
        _splitRatio = ClampSplitRatio(st.MdSplitRatio);
        _splitWanted = st.MdSplit;
        _previewMode = !st.MdSplit && st.MdPreviewMode;
        if (!string.IsNullOrWhiteSpace(st.MdSearchFolder))
            SearchFolderPathTb.Text = st.MdSearchFolder;

        // 启动提示里已拒绝过草稿恢复：本视图不再自动弹第二次恢复确认（一次性消费）
        if (_startupDraftPromptDeclined)
        {
            _deferredDraft = true;
            _startupDraftPromptDeclined = false;
            _recoveryChecked = true;
        }

        ApplyPaneLayout();
        if (_previewMode)
            RenderPreviewFull();
        else
            RefreshOutlineOnly();
        UpdateModeControls();
        UpdatePathLabel();
    }

    /// <summary>预览内相对链接的基目录（与 MdBlockHost 渲染时读取的是同一个附加属性值）：纯文本 / 查找口径必须与渲染一致</summary>
    string? LinkBaseDir => PreviewList.GetValue(MarkdownLite.LinkBaseDirProperty) as string;

    string GetFullPreviewPlainText()
    {
        var sb = new StringBuilder();
        var linkBaseDir = LinkBaseDir;
        foreach (var b in _doc.Blocks)
        {
            var t = MarkdownLite.GetBlockPlainText(b, linkBaseDir);
            if (t.Length == 0) continue;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(t);
        }
        return sb.ToString();
    }

    void PreviewVsp_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not VirtualizingStackPanel vsp) return;
        _previewVsp = vsp;
        _previewHost = FindAncestor<ScrollViewer>(vsp);
        QueueReadingPosition();
        _selection.AttachPanel(vsp);
        if (_pendingJumpBlock >= 0)
        {
            int bIdx = _pendingJumpBlock;
            _pendingJumpBlock = -1;
            JumpToBlockIndex(bIdx);
        }
    }

    static T? FindAncestor<T>(DependencyObject d) where T : DependencyObject
    {
        var cur = VisualTreeHelper.GetParent(d);
        while (cur != null)
        {
            if (cur is T hit) return hit;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    void MdToolView_Loaded(object sender, RoutedEventArgs e)
    {
        if (_eventsHooked) return;
        _eventsHooked = true;
        Loc.Instance.PropertyChanged += OnLocPropertyChanged;
        _hostWindow = Window.GetWindow(this);
        if (_hostWindow != null)
        {
            _hostWindow.Activated += HostWindow_Activated;
            _hostWindow.Deactivated += HostWindow_Deactivated;
            _hostWindow.StateChanged += HostWindow_StateChanged;
            _hostWindow.Closed += HostWindow_Closed;
        }
        UpdateResponsiveSidebars();
        UpdateSplitState();
        RefreshLocale();
        SyncVisibilityState();
    }

    void MdToolView_Unloaded(object sender, RoutedEventArgs e)
    {
        if (!_eventsHooked) return;
        _eventsHooked = false;
        Loc.Instance.PropertyChanged -= OnLocPropertyChanged;
        if (_hostWindow != null)
        {
            _hostWindow.Activated -= HostWindow_Activated;
            _hostWindow.Deactivated -= HostWindow_Deactivated;
            _hostWindow.StateChanged -= HostWindow_StateChanged;
            _hostWindow.Closed -= HostWindow_Closed;
            _hostWindow = null;
        }
        CloseMoreCommandsPopup();
        StopWatcher();
        _splitRenderTimer.Stop();
        _draftTimer.Stop();
        _watcherTimer.Stop();
        _suppressRecheckTimer.Stop();
        ReleaseSearchAndImageCaches(clearFolderIndex: true);
    }

    void HostWindow_Activated(object? sender, EventArgs e)
    {
        if (_pendingExternalCheck && IsEffectivelyVisible)
        {
            _pendingExternalCheck = false;
            CheckExternalChange();
        }
    }

    void HostWindow_StateChanged(object? sender, EventArgs e) => SyncVisibilityState();

    void HostWindow_Deactivated(object? sender, EventArgs e)
    {
        CloseMoreCommandsPopup();
        SaveDraftNow();
    }

    readonly string _draftOwner = AppPaths.DataDir;
    bool _discardUnsavedDraft;
    bool _leaveDraftOnDisk;

    /// <summary>导入备份后关闭窗口时，既不把当前编辑写回草稿，也不清掉磁盘上刚恢复的草稿。</summary>
    public void LeaveDraftOnDiskAtClose() => _leaveDraftOnDisk = true;

    /// <summary>导入失败时撤销 <see cref="LeaveDraftOnDiskAtClose"/>，关窗的草稿处理恢复常态。</summary>
    public void ResetLeaveDraftOnDisk() => _leaveDraftOnDisk = false;

    void HostWindow_Closed(object? sender, EventArgs e)
    {
        if (_eventsHooked)
        {
            _eventsHooked = false;
            Loc.Instance.PropertyChanged -= OnLocPropertyChanged;
            if (_hostWindow != null)
            {
                _hostWindow.Activated -= HostWindow_Activated;
                _hostWindow.Deactivated -= HostWindow_Deactivated;
                _hostWindow.StateChanged -= HostWindow_StateChanged;
                _hostWindow.Closed -= HostWindow_Closed;
                _hostWindow = null;
            }
        }
        _splitRenderTimer.Stop();
        _draftTimer.Stop();
        _watcherTimer.Stop();
        _suppressRecheckTimer.Stop();
        if (!_leaveDraftOnDisk && string.Equals(_draftOwner, AppPaths.DataDir, StringComparison.OrdinalIgnoreCase))
        {
            // 仍是脏的且用户没有选择「不保存」：留给下次启动恢复。关机时窗口被关掉不能把刚写的草稿清掉。
            if (_dirty && !_discardUnsavedDraft)
                SaveDraftNow();
            else if (!_deferredDraft)
                MdDraftStore.Clear();
        }
        StopWatcher();
        ReleaseSearchAndImageCaches(clearFolderIndex: true);
    }

    bool IsEffectivelyVisible =>
        IsVisible && (_hostWindow == null || _hostWindow.WindowState != WindowState.Minimized);

    void SyncVisibilityState()
    {
        if (IsEffectivelyVisible)
        {
            ResumeWatcher();
            if (_file != null)
                UpdateWindowTitle();
            if (FolderSearchPanel.Visibility == Visibility.Visible &&
                string.IsNullOrEmpty(_folderIndex.CurrentFolder))
            {
                var folder = AppSettings.Current.MdSearchFolder;
                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                    _ = IndexFolderAsync(folder, alertOnTruncated: false, saveSearchFolder: false);
            }
        }
        else
        {
            CloseMoreCommandsPopup();
            PauseWatcher();
            ReleaseSearchAndImageCaches(clearFolderIndex: true);
        }
    }

    void ReleaseSearchAndImageCaches(bool clearFolderIndex)
    {
        _folderSearchTimer.Stop();
        _folderSearchCts?.Cancel();
        if (clearFolderIndex)
        {
            _folderIndex.Clear();
            FolderSearchResults.ItemsSource = null;
            UpdateFolderSearchStatus(0);
        }
        MdImageCache.Clear();
    }

    void OnLocPropertyChanged(object? sender, PropertyChangedEventArgs e) => RefreshLocale();

    public void RefreshLocale()
    {
        UpdateModeControls();
        UpdatePathLabel();
        if (_findNoMatch) FindCount.Text = Loc.Get("FindNoMatch");
        if (ExternalBanner.Visibility == Visibility.Visible && _file != null)
        {
            ExternalBannerMsgTb.Text = File.Exists(_file)
                ? Loc.Get("Md.ExternalModified")
                : Loc.Get("Md.ExternalDeleted");
        }
        UpdateFolderSearchStatus(FolderSearchResults.Items.Count);
        if (IsVisible)
            Dispatcher.BeginInvoke(UpdateWindowTitle, DispatcherPriority.Background);
        if ((_previewMode || _splitActive) && _doc.Blocks.Count <= 1000)
            RenderPreviewFull();
    }

    /// <summary>视图正被其它文件操作占用（打开 / 另存为对话框、未保存确认、拖拽、清理图片等）</summary>
    public bool IsFileActionBusy => _fileActionBusy;

    /// <summary>外部打开（双击 / 打开方式 / 拖入）：加载后进入阅读（预览）模式</summary>
    /// <summary>
    /// 返回值语义：false 仅表示用户在未保存确认里点了取消，调用方应停止这一批后续文件；
    /// true 表示可以继续下一份——包括本份因视图忙而跳过、或打开过程出错（已弹提示、已记日志）的情况，都不中断整批。
    /// </summary>
    public async Task<bool> OpenExternalAsync(string path)
    {
        if (_fileActionBusy) return true;
        _fileActionBusy = true;
        _openingExternal = true;
        try
        {
            if (!await ConfirmDiscardAsync()) return false;
            // 是否算「已检查过草稿恢复」交给 LoadFile 按磁盘上有无未提示的草稿裁决；OnShown 靠 _file != null 自行避让
            if (LoadFile(path))
                EnterPreviewModeCore(persist: false);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("MdOpenExternal", ex, path);
            _ = ShowAlertAsync(Loc.Get("Md.ErrorTitle"), Loc.F("Md.OpenFailedFmt", path));
            return true;
        }
        finally
        {
            _openingExternal = false;
            _fileActionBusy = false;
        }
    }

    /// <summary>
    /// 供主窗口在启动草稿提示被点击、并切到笔记页后调用的草稿恢复入口。
    /// promptConfirm = true 时弹出确认框展示文件名与时间；false 时直接恢复草稿。
    /// </summary>
    public Task<bool> RecoverPendingDraftAsync(bool promptConfirm = true)
        => RecoverPendingDraftCoreAsync(promptConfirm);

    async Task<bool> RecoverPendingDraftCoreAsync(bool promptConfirm)
    {
        if (_recoveringDraft || _openingExternal) return false;
        _recoveringDraft = true;
        _recoveryChecked = true;
        try
        {
            var draft = MdDraftStore.TryLoad();
            if (draft == null) return false;

            if (_dirty && !await ConfirmDiscardAsync())
                return false;

            if (promptConfirm)
            {
                var fileBefore = _file;
                var textLenBefore = Editor.Text.Length;
                // 恢复后将被重新关联的文件（与 RestoreDraft 同一校验）：正文里显示完整路径，让用户知情
                var linkFile = IsAcceptableDraftFilePath(draft.FilePath) ? draft.FilePath : null;
                var docName = linkFile != null ? Path.GetFileName(linkFile) : Loc.Get("MdUntitled");
                var savedAt = new DateTime(draft.SavedAtUtcTicks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                var prompt = Loc.F("Md.RecoverPromptFmt", docName, savedAt);
                if (linkFile != null)
                    prompt += "\n\n" + Loc.F("Md.RecoverLinkFileFmt", linkFile);
                var recover = await ThemeDialog.ConfirmAsync(prompt, okText: Loc.Get("Md.RecoverBtn"));
                if (_openingExternal) return false;
                if (!recover)
                {
                    MdDraftStore.Clear();
                    return false;
                }
                // 确认框关闭后再次校验：期间若已经加载了别的文档（IPC / 拖拽 / 最近打开等程序化路径不受 _recoveringDraft 互斥），不再用草稿覆盖它
                if (!ReferenceEquals(_file, fileBefore) || Editor.Text.Length != textLenBefore)
                    return false;
            }

            _deferredDraft = false;
            RestoreDraft(draft);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("MdRecoverDraft", ex);
            return false;
        }
        finally
        {
            _recoveringDraft = false;
        }
    }

    /// <summary>切到本工具页时调用：延迟一个 UI tick 以避开紧随其后的 OpenExternalAsync，再检查草稿恢复或 RecentMd</summary>
    public void OnShown()
    {
        if (_openingExternal || _onShownQueued || _recoveringDraft) return;
        _onShownQueued = true;
        Dispatcher.BeginInvoke(async () =>
        {
            _onShownQueued = false;
            try
            {
                if (_openingExternal || _recoveringDraft || _file != null || Editor.Text.Length > 0 || _userNew)
                    return;
                await TryRecoverOrLoadRecentAsync();
            }
            catch (Exception ex)
            {
                AppLog.Error("MdOnShown", ex);
            }
        }, DispatcherPriority.Input);
    }

    async Task TryRecoverOrLoadRecentAsync()
    {
        if (!_recoveryChecked)
        {
            if (await RecoverPendingDraftCoreAsync(promptConfirm: true))
                return;
        }

        if (_file == null && Editor.Text.Length == 0 && !_userNew && !_openingExternal)
        {
            var last = AppSettings.Current.RecentMd;
            if (!string.IsNullOrEmpty(last) && File.Exists(last))
                LoadFile(last);
        }
    }

    // 启动提示（MainWindow.ShowStartupPromptsAsync）里用户已拒绝恢复草稿：之后创建的视图不再自动弹第二次恢复确认。
    // 视图自己无从得知启动提示已经问过，需要主窗口在拒绝分支调用 NoteStartupDraftPromptDeclined 接线。
    static bool _startupDraftPromptDeclined;

    /// <summary>主窗口的启动草稿提示被用户拒绝后调用：之后创建的笔记视图不再自动弹草稿恢复确认（草稿文件留给过期清理或下一次加载）。</summary>
    public static void NoteStartupDraftPromptDeclined() => _startupDraftPromptDeclined = true;

    bool _draftPromptQueued;

    /// <summary>
    /// LoadFile 发现尚未提示过的崩溃草稿时调用（见 LoadFile）：延迟一个 UI tick，等打开流程把 _openingExternal / _fileActionBusy
    /// 复位后再走常规的恢复确认（RecoverPendingDraftCoreAsync 自带互斥与脏确认），不让程序化打开把提示整个绕过。
    /// </summary>
    void QueuePendingDraftPrompt()
    {
        if (_draftPromptQueued) return;
        _draftPromptQueued = true;
        Dispatcher.BeginInvoke(async () =>
        {
            _draftPromptQueued = false;
            try
            {
                if (_recoveryChecked) return;
                await RecoverPendingDraftCoreAsync(promptConfirm: true);
            }
            catch (Exception ex)
            {
                AppLog.Error("MdPendingDraftPrompt", ex);
            }
        }, DispatcherPriority.Background);
    }

    void RestoreDraft(MdDraftData draft)
    {
        _loading = true;
        _docText = "";
        _readOnly = false;
        _fileLocked = false;
        Editor.IsReadOnly = false;
        Editor.Text = draft.Content;
        RememberImages(draft.Content, reset: true);
        _loading = false;

        _encoding = MdFileIo.ResolveEncoding(draft.EncodingWebName, draft.HasBom);
        _baseDigest = draft.BaseDigest;
        // 草稿里的 FilePath 来自磁盘文件 / 备份包，不可信：只接受绝对路径的 .md / .markdown / .txt，
        // 否则按未命名文档恢复（内容不丢，但 Ctrl+S 不会把内容写进任意文件）
        var linkFile = IsAcceptableDraftFilePath(draft.FilePath) ? draft.FilePath : null;
        if (linkFile != null)
        {
            _file = linkFile;
            RecordDiskStamp(_file);
            StartWatcher(_file);
            try { if (_baseDigest != MdFileIo.DiskDigest(_file)) ShowConflict(); }
            catch (IOException) { ShowConflict(); }
        }
        else
        {
            _file = null;
            StopWatcher();
        }
        _outlineUserOpen = null;
        UpdateLinkBaseDir();
        UpdatePreviewInteractivity();
        SetDirty(true);
        UpdatePathLabel();
        UpdateWindowTitle();
        EnterEditModeCore(persist: false);
        RefreshOutlineOnly();
    }

    /// <summary>草稿可重新关联的文件：与 MdDraftStore 读取比对时共用同一条规则（绝对路径、笔记类扩展名、且当前存在）。</summary>
    static bool IsAcceptableDraftFilePath(string? path) => MdDraftStore.IsAcceptableDraftFilePath(path);

    // ---------- 状态 ----------

    void SetDirty(bool dirty)
    {
        if (dirty) _discardUnsavedDraft = false;
        _dirty = dirty;
        DraftPending = dirty;
        if (dirty && !_readOnly && !_fileLocked)
        {
            _draftTimer.Stop();
            _draftTimer.Start();
        }
        else
        {
            _draftTimer.Stop();
        }
        UpdatePathLabel();
    }

    /// <summary>立刻把未保存笔记写入草稿。关机、注销时调用，不等 1.5 秒定时器。</summary>
    public void FlushDraft() => SaveDraftNow();

    internal SaveResult TryFlushDraft() => SaveDraftNow();

    SaveResult SaveDraftNow()
    {
        // 与 HostWindow_Closed 同口径：用户已选「不保存」、或导入备份后要求保留磁盘草稿时，不把当前内容写成草稿
        // （关机 / 注销 / 失活 / 定时器都走这里，否则刚被放弃的内容会在下次启动时又弹出恢复提示）
        if (!_dirty || _readOnly || _fileLocked || _discardUnsavedDraft || _leaveDraftOnDisk)
            return SaveResult.Unchanged;
        if (!string.Equals(_draftOwner, AppPaths.DataDir, StringComparison.OrdinalIgnoreCase))
            return SaveResult.Protected;
        if (!ProtectDeferredDraft()) return SaveResult.Failed;
        RememberImages(Editor.Text);
        var result = MdDraftStore.TrySave(_file, _encoding, Editor.Text, _baseDigest);
        DraftPending = !result.Success;
        if (result.Success) _draftTimer.Stop();
        if (!result.Success) PathLabel.ToolTip = Loc.Get("Shell.SaveFailedMsg");
        return result;
    }

    void UpdatePathLabel()
    {
        RelatedTasksBtn.Visibility = _file == null ? Visibility.Collapsed : Visibility.Visible;
        DirtyDot.Visibility = _dirty ? Visibility.Visible : Visibility.Collapsed;
        string display=Loc.Get("MdUntitled");
        if(!string.IsNullOrWhiteSpace(_file))
        {
            var parent=Path.GetFileName(Path.GetDirectoryName(_file));
            display=Path.GetFileName(_file)+(string.IsNullOrEmpty(parent)?"":"  ·  "+parent);
        }
        RefreshSelectionTools();
        if (_readOnly) display += " · " + Loc.Get("MdReadOnlyHint");
        else if (_fileLocked) display += " · " + Loc.Get("Md.ReadOnlyFile");
        PathLabel.Text = display;
        PathLabel.ToolTip=(_file??display)+(_dirty?" · "+Loc.Get("MdDirty"):"");
        System.Windows.Automation.AutomationProperties.SetName(PathLabel,(string)PathLabel.ToolTip);
        PathLabel.SetResourceReference(TextBlock.ForegroundProperty, _file != null ? "TextSub" : "TextFaint");
        UpdateStatusSummary();
    }

    void UpdateStatusSummary()
    {
        var text = CurrentText;
        if (!ReferenceEquals(text, _cachedStatsSourceRef) || text.Length != _cachedStatsSourceLen)
        {
            int lines = 1;
            int chars = 0;
            foreach (char ch in text.AsSpan())
            {
                if (ch == '\n') lines++;
                else if (ch != '\r') chars++;
            }
            _cachedLineCount = lines;
            _cachedCharCount = chars;
            _cachedStatsSourceRef = text;
            _cachedStatsSourceLen = text.Length;
        }
        StatusSummaryTb.Text = Loc.F("Md.StatusSummaryFmt", _cachedLineCount, _cachedCharCount);
    }

    // ---------- 更多操作浮层 ----------

    void CloseMoreCommandsPopup()
    {
        if (!MoreCommandsPopup.IsOpen) return;
        _closingMorePopupProgrammatically = true;
        try { MoreCommandsPopup.IsOpen = false; }
        finally { _closingMorePopupProgrammatically = false; }
    }

    void MoreCommandsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (MoreCommandsPopup.IsOpen)
        {
            CloseMoreCommandsPopup();
            return;
        }
        if (_suppressNextMoreBtnOpen)
        {
            _suppressNextMoreBtnOpen = false;
            return;
        }
        MoreCommandsPopup.IsOpen = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (MoreCommandsPopup.IsOpen)
                RecentBtn?.Focus();
        }), DispatcherPriority.Input);
    }

    void MoreCommandsPopup_Closed(object? sender, EventArgs e)
    {
        if (!_closingMorePopupProgrammatically && MoreCommandsBtn.IsMouseOver)
            _suppressNextMoreBtnOpen = true;
    }

    void MoreCommandsPopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseMoreCommandsPopup();
            MoreCommandsBtn.Focus();
        }
    }

    void SaveRecent()
    {
        if (_file == null) return;
        var s = AppSettings.Current;
        if (s.RecentMd != _file)
            s.RecentMd = _file;
        s.RecentFiles.RemoveAll(f => f.Equals(_file, StringComparison.OrdinalIgnoreCase));
        s.RecentFiles.Insert(0, _file);
        if (s.RecentFiles.Count > 10) s.RecentFiles.RemoveRange(10, s.RecentFiles.Count - 10);
        LaunchHistory.RecordNote(s, _file);
        s.Save();
    }

    // ---------- 最近打开 ----------

    void RecentBtn_Click(object sender, RoutedEventArgs e)
    {
        bool fromPopup = MoreCommandsPopup.IsOpen;
        CloseMoreCommandsPopup();
        BuildRecentMenu();
        if (RecentBtn.ContextMenu != null)
        {
            RecentBtn.ContextMenu.PlacementTarget = fromPopup ? MoreCommandsBtn : RecentBtn;
            RecentBtn.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            RecentBtn.ContextMenu.IsOpen = true;
        }
    }

    void BuildRecentMenu()
    {
        var menu = new ContextMenu();
        var files = AppSettings.Current.RecentFiles;
        var shown = 0;
        foreach (var f in files)
        {
            if (!File.Exists(f)) continue;
            shown++;
            var path = f;
            var mi = new MenuItem
            {
                Header = Path.GetFileName(path),
                ToolTip = path,
            };
            mi.Click += async (_, _) =>
            {
                if (_fileActionBusy) return;
                _fileActionBusy = true;
                try
                {
                    if (!File.Exists(path))
                    {
                        RemoveRecent(path);
                        await ShowAlertAsync(Loc.Get("Md.ErrorTitle"), Loc.Get("MdFileMissing") + " · " + path);
                        return;
                    }
                    if (!await ConfirmDiscardAsync()) return;
                    LoadFile(path);
                }
                catch (Exception ex)
                {
                    AppLog.Error("MdOpenRecent", ex, path);
                }
                finally
                {
                    _fileActionBusy = false;
                }
            };
            menu.Items.Add(mi);
        }
        if (shown == 0)
            menu.Items.Add(new MenuItem
            {
                Header = Loc.Get("MdRecentEmpty"),
                IsEnabled = false,
            });
        RecentBtn.ContextMenu = menu;
    }

    static void RemoveRecent(string path)
    {
        var s = AppSettings.Current;
        s.RecentFiles.RemoveAll(f => f.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (s.RecentMd.Equals(path, StringComparison.OrdinalIgnoreCase)) s.RecentMd = "";
        s.Save();
    }

    // ---------- 文件操作 ----------

    async void NewBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_fileActionBusy) return;
        _fileActionBusy = true;
        try
        {
            if (!await ConfirmDiscardAsync() || !ProtectDeferredDraft()) return;
            _loading = true;
            _file = null;
            _baseDigest = null;
            _undoImageLines.Clear();
            UpdateLinkBaseDir();
            _docText = "";
            _encoding = MdFileIo.Utf8NoBom;
            _readOnly = false;
            _fileLocked = false;
            Editor.IsReadOnly = false;
            UpdatePreviewInteractivity();
            Editor.Clear();
            _loading = false;
            _userNew = true;
            StopWatcher();
            HideExternalBanner();
            MdDraftStore.Clear();

            var st = AppSettings.Current;
            if (st.RecentMd.Length > 0) { st.RecentMd = ""; st.Save(); }
            _outlineUserOpen = null;
            SetDirty(false);
            UpdatePathLabel();
            UpdateWindowTitle();
            if (_splitActive)
                RenderPreviewFull();
            else if (_previewMode)
                EnterEditMode();
            else
                RefreshOutlineOnly();
            Editor.Focus();
        }
        catch (Exception ex)
        {
            AppLog.Error("MdNewDoc", ex);
        }
        finally
        {
            _fileActionBusy = false;
        }
    }

    async void OpenBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_fileActionBusy) return;
        _fileActionBusy = true;
        try
        {
            if (!await ConfirmDiscardAsync()) return;
            var ofd = new Microsoft.Win32.OpenFileDialog
            {
                Filter = Loc.Get("FilterMd"),
                Title = Loc.Get("MdOpen"),
            };
            if (ofd.ShowDialog(Window.GetWindow(this)) != true) return;
            LoadFile(ofd.FileName);
        }
        catch (Exception ex)
        {
            AppLog.Error("MdOpenDoc", ex);
        }
        finally
        {
            _fileActionBusy = false;
        }
    }

    bool LoadFile(string path, int? jumpToLine = null)
    {
        try
        {
            var info = new FileInfo(path);
            var isLargeReadOnly = info.Length > ReadOnlyBytes;
            var bytes = File.ReadAllBytes(path);
            var (text, encoding) = MdFileIo.DecodeSmart(bytes);
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            if (!ProtectDeferredDraft()) throw new IOException("Cannot preserve the previous draft.");
            _baseDigest = digest;
            RememberImages(text, reset: true);

            _loading = true;
            _readOnly = isLargeReadOnly;
            _encoding = encoding;
            _file = path;
            UpdateLinkBaseDir();
            try
            {
                _fileLocked = _readOnly || (info.Attributes & FileAttributes.ReadOnly) != 0;
            }
            catch (Exception attrEx)
            {
                AppLog.Warn("MdLoadFileAttr", $"Failed to inspect attributes for {path}", attrEx);
                _fileLocked = _readOnly;
            }

            Editor.IsReadOnly = _fileLocked;
            UpdatePreviewInteractivity();
            if (_readOnly)
            {
                _docText = text;
                Editor.Clear();
            }
            else
            {
                _docText = "";
                Editor.Text = text;
            }
            _loading = false;

            SetDirty(false);
            _userNew = false;
            if (!_recoveryChecked && MdDraftStore.HasPendingDraft())
            {
                // 本会话还没处理过草稿恢复，磁盘上恰有一份未保存草稿（通常是别的文档崩溃留下的）：
                // 程序化打开（文件关联 / IPC / 拖拽）不经过 OnShown 的提示入口，这里若直接 Clear 就把提示整个绕过并静默销毁了草稿。
                // 不清草稿、也不算已检查，改为稍后补弹一次恢复确认
                QueuePendingDraftPrompt();
            }
            else
            {
                _recoveryChecked = true;
                MdDraftStore.Clear();
            }
            _outlineUserOpen = null;
            HideExternalBanner();
            RecordDiskStamp(path);
            StartWatcher(path);
            SaveRecent();
            UpdatePathLabel();
            UpdateWindowTitle();

            if (_readOnly)
            {
                UpdateSplitState();
                EnterPreviewModeCore(persist: false);
            }
            else if (_previewMode || _splitActive)
            {
                RenderPreviewFull();
            }
            else
            {
                RefreshOutlineOnly();
            }

            if (jumpToLine is int targetLine)
                JumpToLineAfterLoad(targetLine);

            return true;
        }
        catch (Exception ex)
        {
            _loading = false;
            AppLog.Error("MdLoadFile", ex);
            _ = ShowAlertAsync(Loc.Get("Md.ErrorTitle"), Loc.F("Md.OpenFailedFmt", path));
            return false;
        }
    }

    void JumpToLineAfterLoad(int lineIdx)
    {
        if (_readOnly || _previewMode)
        {
            int bIdx = FindBlockIndexByLine(lineIdx);
            if (bIdx >= 0)
            {
                Dispatcher.BeginInvoke(() => JumpToBlockIndex(bIdx), DispatcherPriority.Loaded);
            }
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            int offset = OffsetForLine(Editor.Text, lineIdx);
            Editor.Select(offset, 0);
            int visual = Editor.GetLineIndexFromCharacterIndex(offset);
            if (visual >= 0) Editor.ScrollToLine(visual);
            Editor.Focus();
        }, DispatcherPriority.Loaded);
    }

    void SaveBtn_Click(object sender, RoutedEventArgs e) => Save();

    void SaveAsBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseMoreCommandsPopup();
        SaveAs();
    }

    bool Save()
    {
        if (_readOnly || (_file != null && !_dirty)) return true;
        if (_file == null || _fileLocked) return SaveAs();
        return WriteTo(_file);
    }

    bool SaveAs()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = Loc.Get("FilterMd"),
            FileName = Path.GetFileName(_file ?? Loc.Get("MdUntitled")),
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return false;
        return WriteTo(dlg.FileName);
    }

    bool WriteTo(string path) => WriteDocument(path, null);

    bool WriteDocument(string path, string? approvedDigest)
    {
        try
        {
            var text = CurrentText;
            var prevFile = _file;
            var wasReadOnly = _readOnly;
            var linkDirBefore = (string?)PreviewList.GetValue(MarkdownLite.LinkBaseDirProperty);
            if (!ProtectDeferredDraft()) throw new IOException("Cannot preserve a deferred draft.");
            var sameFile = prevFile != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(prevFile),
                StringComparison.OrdinalIgnoreCase);
            var expected = approvedDigest ?? (sameFile ? _baseDigest : MdFileIo.DiskDigest(path));
            RememberImages(text);
            var sourceAssets = MdClipboard.GetAssetsDir(prevFile, MdDraftStore.DraftAssetsDir);
            if (!sameFile && !MdClipboard.MigrateDraftAssets(ImageReferences(text), sourceAssets, path))
            {
                SaveDraftNow();
                _ = ShowAlertAsync(Loc.Get("Md.ErrorTitle"), Loc.Get("Md.ImageSaveFailed"));
                return false;
            }
            _baseDigest = MdFileIo.WriteVersion(path, text, _encoding, expected);
            _suppressWatchUntil = Environment.TickCount64 + 1500;

            _file = path;
            var linkDir = UpdateLinkBaseDir();
            try
            {
                var info = new FileInfo(path);
                _readOnly = info.Length > ReadOnlyBytes;
                _fileLocked = _readOnly || (info.Attributes & FileAttributes.ReadOnly) != 0;
            }
            catch (Exception attrEx)
            {
                AppLog.Warn("MdWriteToAttr", $"Failed to inspect attributes for {path}", attrEx);
                _readOnly = false;
                _fileLocked = false;
            }
            Editor.IsReadOnly = _fileLocked;
            UpdatePreviewInteractivity();

            // 保存后体积越过只读阈值：与 LoadFile 一致把正文搬到 _docText 并清空 Editor。
            // 否则 _readOnly==true 而 _docText 为空，CurrentText 从此恒为空串——再保存假成功、另存为写出 0 字节、
            // 导出拿到空文本、清理图片把全部引用判为孤儿
            if (_readOnly && !wasReadOnly)
            {
                _loading = true;
                _docText = text;
                Editor.Clear();
                _loading = false;
            }

            SetDirty(false);
            MdDraftStore.Clear();
            HideExternalBanner();
            RecordDiskStamp(path);
            StartWatcher(path);
            SaveRecent();
            UpdatePathLabel();
            UpdateWindowTitle();

            if (_readOnly && !wasReadOnly)
            {
                UpdateSplitState();
                EnterPreviewModeCore(persist: false);
            }
            else if (!string.Equals(linkDirBefore, linkDir, StringComparison.OrdinalIgnoreCase) && (_previewMode || _splitActive))
            {
                // 另存到别的目录：预览内的相对链接改按新目录重新解析
                RenderPreviewFull();
            }
            return true;
        }
        catch (MdConflictException)
        {
            ShowConflict();
            SaveDraftNow();
            return false;
        }
        catch (Exception ex)
        {
            AppLog.Error("MdWriteTo", ex);
            _ = ShowAlertAsync(Loc.Get("Md.ErrorTitle"), Loc.F("Md.SaveFailedFmt", path));
            return false;
        }
    }

    static Task ShowAlertAsync(string title, string message)
        => ThemeDialog.AlertAsync(title, message);

    /// <summary>未保存时询问（主题化三态弹窗）；返回 false = 用户取消操作；选「不保存」时不提前清 _dirty</summary>
    public async Task<bool> ConfirmDiscardAsync()
    {
        if (!_dirty) return true;
        var r = await ThemeDialog.ConfirmSaveAsync(Loc.Get("MdDirtyHint"));
        if (r == null) return false;
        if (r == true) return Save();
        _discardUnsavedDraft = true;
        MdDraftStore.Clear();
        return true;
    }

    // ---------- 外部修改检测 (FileSystemWatcher) ----------

    void RecordDiskStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Exists)
            {
                _lastDiskWriteTicks = info.LastWriteTimeUtc.Ticks;
                _lastDiskLength = info.Length;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("MdRecordDiskStamp", $"Failed to stat {path}", ex);
        }
    }

    void StartWatcher(string path)
    {
        StopWatcher();
        try
        {
            var dir = Path.GetDirectoryName(path);
            var name = Path.GetFileName(path);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name) || !Directory.Exists(dir))
                return;

            _watcher = new FileSystemWatcher(dir, name)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                IncludeSubdirectories = false,
                EnableRaisingEvents = IsEffectivelyVisible,
            };
            _watcher.Changed += OnWatcherEvent;
            _watcher.Created += OnWatcherEvent;
            _watcher.Deleted += OnWatcherEvent;
            _watcher.Renamed += OnWatcherEvent;
        }
        catch (Exception ex)
        {
            AppLog.Error("MdStartWatcher", ex, path);
            StopWatcher();
        }
    }

    void PauseWatcher()
    {
        _watcherTimer.Stop();
        _suppressRecheckTimer.Stop();
        if (_watcher != null && _watcher.EnableRaisingEvents)
        {
            try { _watcher.EnableRaisingEvents = false; }
            catch (Exception ex) { AppLog.Warn("MdPauseWatcher", "Failed to pause FileSystemWatcher", ex); }
        }
    }

    void ResumeWatcher()
    {
        if (_file == null || !IsEffectivelyVisible) return;
        if (_watcher != null)
        {
            if (!_watcher.EnableRaisingEvents)
            {
                try { _watcher.EnableRaisingEvents = true; }
                catch (Exception ex) { AppLog.Error("MdResumeWatcher", ex, _file); }
            }
        }
        else
        {
            StartWatcher(_file);
        }
        _pendingExternalCheck = false;
        CheckExternalChange();
    }

    void StopWatcher()
    {
        _watcherTimer.Stop();
        _suppressRecheckTimer.Stop();
        if (_watcher == null) return;
        try
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnWatcherEvent;
            _watcher.Created -= OnWatcherEvent;
            _watcher.Deleted -= OnWatcherEvent;
            _watcher.Renamed -= OnWatcherEvent;
            _watcher.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Warn("MdStopWatcher", "Failed to dispose FileSystemWatcher", ex);
        }
        _watcher = null;
    }

    void OnWatcherEvent(object sender, FileSystemEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_file == null) return;
            if (Environment.TickCount64 < _suppressWatchUntil)
            {
                // 抑制窗内到达的事件可能是同步客户端在自写盘后写回的外部版本，不能丢：窗口过期后补查一次
                ScheduleSuppressRecheck();
                return;
            }
            _watcherTimer.Stop();
            _watcherTimer.Start();
        });
    }

    /// <summary>自写盘抑制窗内收到事件 / 检查请求：窗口过期后补做一次外部修改检查，由戳比对裁决（自己写盘的戳必然一致）</summary>
    void ScheduleSuppressRecheck()
    {
        var remaining = _suppressWatchUntil - Environment.TickCount64;
        _suppressRecheckTimer.Stop();
        _suppressRecheckTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(50, remaining) + 50);
        _suppressRecheckTimer.Start();
    }

    void CheckExternalChange()
    {
        if (_file == null) return;
        if (!IsEffectivelyVisible)
        {
            _pendingExternalCheck = true;
            return;
        }
        if (Environment.TickCount64 < _suppressWatchUntil)
        {
            // 保存后紧接着的可见性恢复 / 激活也可能撞上抑制窗：同样不丢弃，过期后补查
            ScheduleSuppressRecheck();
            return;
        }

        if (!File.Exists(_file))
        {
            ExternalBannerMsgTb.Text = Loc.Get("Md.ExternalDeleted");
            ExternalReloadBtn.Visibility = Visibility.Collapsed;
            ExternalBanner.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            var info = new FileInfo(_file);
            if (info.LastWriteTimeUtc.Ticks == _lastDiskWriteTicks && info.Length == _lastDiskLength &&
                (_readOnly || _baseDigest == MdFileIo.DiskDigest(_file)))
                return;
        }
        catch (Exception ex)
        {
            AppLog.Warn("MdCheckExternal", $"Failed to stat {_file}", ex);
            return;
        }

        ExternalBannerMsgTb.Text = Loc.Get("Md.ExternalModified");
        ExternalReloadBtn.Visibility = Visibility.Visible;
        ExternalBanner.Visibility = Visibility.Visible;
    }

    void HideExternalBanner() => ExternalBanner.Visibility = Visibility.Collapsed;

    async void ExternalReloadBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_fileActionBusy) return;
        var targetFile = _file;
        if (string.IsNullOrEmpty(targetFile) || !File.Exists(targetFile))
        {
            HideExternalBanner();
            return;
        }

        _fileActionBusy = true;
        try
        {
            if (_dirty)
            {
                var confirmed = await ThemeDialog.ConfirmAsync(
                    Loc.Get("Md.ReloadDiscardConfirm"),
                    Loc.Get("Md.Reload"),
                    danger: true);
                if (!confirmed) return;
                if (!string.Equals(_file, targetFile, StringComparison.OrdinalIgnoreCase) || !File.Exists(targetFile))
                    return;
            }
            int line = !_previewMode ? GetEditorAnchorLine() : 0;
            LoadFile(targetFile, line > 0 ? line : null);
        }
        catch (Exception ex)
        {
            AppLog.Error("MdExternalReload", ex, targetFile);
        }
        finally
        {
            _fileActionBusy = false;
        }
    }

    void ExternalIgnoreBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_file != null) RecordDiskStamp(_file);
        HideExternalBanner();
    }

    // ---------- 编辑 ⇄ 预览 ⇄ 宽窗口分屏 ----------

    static double ClampSplitRatio(double ratio) =>
        !double.IsFinite(ratio) || ratio <= 0 || ratio >= 1
            ? 0.5
            : Math.Clamp(ratio, 0.15, 0.85);

    void PersistViewSettings()
    {
        var s = AppSettings.Current;
        s.MdSplit = _splitWanted;
        s.MdSplitRatio = _splitRatio;
        s.MdPreviewMode = _previewMode;
        s.Save();
    }

    void EditModeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_readOnly) return;
        if (!_previewMode && !_splitActive)
        {
            Editor.Focus();
            return;
        }
        EnterEditMode();
    }

    void ModeBtn_Click(object sender, RoutedEventArgs e) => ToggleMode();

    void SplitBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_readOnly || ActualWidth < SplitMinWidth) return;
        _splitWanted = !_splitWanted;
        UpdateSplitState();
        PersistViewSettings();
    }

    void SplitHandle_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (!_splitActive) return;
        double edW = EditorCol.ActualWidth;
        double pvW = PreviewCol.ActualWidth;
        double total = edW + pvW;
        if (total <= 1 && EditorCol.Width.IsStar && PreviewCol.Width.IsStar)
        {
            edW = EditorCol.Width.Value;
            pvW = PreviewCol.Width.Value;
            total = edW + pvW;
        }
        if (total > 1)
        {
            _splitRatio = ClampSplitRatio(edW / total);
            var s = AppSettings.Current;
            s.MdSplitRatio = _splitRatio;
            s.Save();
        }
    }

    void ToggleMode()
    {
        if (_reading) { LeaveReading(); return; }
        if (_readOnly) return;
        if (_splitActive)
        {
            _splitWanted = false;
            EnterPreviewMode();
            return;
        }
        if (!_previewMode)
            EnterPreviewMode();
        else
            EnterEditMode();
    }

    void EnterPreviewMode() => EnterPreviewModeCore(persist: true);

    void EnterPreviewModeCore(bool persist)
    {
        int editTopLine = GetEditorAnchorLine();
        bool atBottom = IsEditorAtBottom();

        _previewMode = true;
        _splitActive = false;
        if (persist) _splitWanted = false;
        ApplyPaneLayout();
        UpdateModeControls();
        CloseFindBar();
        RenderPreviewFull();
        SyncPreviewScrollFromLine(editTopLine, atBottom);
        if (persist)
            PersistViewSettings();
    }

    void EnterEditMode() => EnterEditModeCore(persist: true);

    void EnterEditModeCore(bool persist)
    {
        _reading = false;
        if (_readOnly) { EnterPreviewModeCore(persist: false); return; }
        int previewLine = GetPreviewTopSourceLine();

        _previewMode = false;
        _splitActive = false;
        _splitWanted = false;
        ApplyPaneLayout();
        UpdateModeControls();
        CloseFindBar();
        if (persist)
            PersistViewSettings();
        Dispatcher.BeginInvoke(() =>
        {
            if (previewLine > 0 && Editor.LineCount > 0)
                ScrollEditorToSourceLine(previewLine);
            Editor.Focus();
        }, DispatcherPriority.Loaded);
    }

    void UpdateSplitState()
    {
        bool canSplit = !_readOnly && ActualWidth >= SplitMinWidth;
        bool shouldSplit = !_reading && canSplit && _splitWanted;
        SplitBtn.IsEnabled = canSplit;
        SplitBtn.ToolTip = Loc.Get(canSplit ? "Md.SplitTip" : "Md.SplitTooNarrowTip");

        if (shouldSplit == _splitActive)
        {
            UpdateModeControls();
            return;
        }

        _splitActive = shouldSplit;
        if (_splitActive)
        {
            _previewMode = false;
            ApplyPaneLayout();
            RenderPreviewFull();
            SyncPreviewScrollFromLine(GetEditorAnchorLine(), IsEditorAtBottom());
        }
        else
        {
            ApplyPaneLayout();
        }
        UpdateModeControls();
    }

    void ApplyPaneLayout()
    {
        PreviewColumnMaxWidth = _splitActive ? double.PositiveInfinity : SinglePanePreviewMaxWidth;
        if (_splitActive)
        {
            double ratio = ClampSplitRatio(_splitRatio);
            Editor.Visibility = Visibility.Visible;
            SplitHandle.Visibility = Visibility.Visible;
            PreviewList.Visibility = Visibility.Visible;
            EditorCol.Width = new GridLength(ratio, GridUnitType.Star);
            SplitterCol.Width = GridLength.Auto;
            PreviewCol.Width = new GridLength(1.0 - ratio, GridUnitType.Star);
        }
        else if (_previewMode)
        {
            Editor.Visibility = Visibility.Collapsed;
            SplitHandle.Visibility = Visibility.Collapsed;
            PreviewList.Visibility = Visibility.Visible;
            EditorCol.Width = new GridLength(0);
            SplitterCol.Width = new GridLength(0);
            PreviewCol.Width = new GridLength(1, GridUnitType.Star);
        }
        else
        {
            Editor.Visibility = Visibility.Visible;
            SplitHandle.Visibility = Visibility.Collapsed;
            PreviewList.Visibility = Visibility.Collapsed;
            EditorCol.Width = new GridLength(1, GridUnitType.Star);
            SplitterCol.Width = new GridLength(0);
            PreviewCol.Width = new GridLength(0);
        }
    }

    void UpdateModeControls()
    {
        bool canSplit = !_readOnly && ActualWidth >= SplitMinWidth;
        EditModeBtn.IsEnabled = !_readOnly;
        SplitBtn.IsEnabled = canSplit;
        SplitBtn.ToolTip = Loc.Get(canSplit ? "Md.SplitTip" : "Md.SplitTooNarrowTip");
        ModeBtn.IsEnabled = !_readOnly;

        bool isSplit = _splitActive;
        bool isPreview = !_splitActive && _previewMode;
        bool isEdit = !_splitActive && !_previewMode;

        ApplySegmentVisual(EditModeBtn, isEdit);
        ApplySegmentVisual(SplitBtn, isSplit);
        ApplySegmentVisual(ModeBtn, isPreview);
        UpdateOutlineControls();
        UpdateReadingChrome();
    }

    static void ApplySegmentVisual(Button btn, bool active)
    {
        if (active)
        {
            btn.Tag = "Active";
            btn.SetResourceReference(BackgroundProperty, "Accent");
            btn.SetResourceReference(ForegroundProperty, "OnAccent");
        }
        else
        {
            btn.Tag = null;
            btn.Background = Brushes.Transparent;
            btn.SetResourceReference(ForegroundProperty, "TextSub");
        }
    }

    double EffectiveViewWidth =>
        ActualWidth > 0 ? ActualWidth : (double.IsFinite(Width) && Width > 0 ? Width : 0);

    bool IsNarrowSidebarWidth =>
        EffectiveViewWidth > 0 && EffectiveViewWidth < NarrowSidebarThreshold;

    void UpdateFolderSearchPanelWidth()
    {
        double w = EffectiveViewWidth;
        double targetWidth = w > 0 && w < CompactFolderSearchThreshold
            ? FolderSearchCompactWidth
            : FolderSearchDefaultWidth;
        if (Math.Abs(FolderSearchPanel.Width - targetWidth) > 0.1)
            FolderSearchPanel.Width = targetWidth;
    }

    void UpdateResponsiveSidebars()
    {
        UpdateFolderSearchPanelWidth();
        if (IsNarrowSidebarWidth &&
            FolderSearchPanel.Visibility == Visibility.Visible &&
            OutlinePanel.Visibility == Visibility.Visible)
        {
            _outlineUserOpen = false;
            UpdateOutlineControls();
        }
    }

    void OutlineToggleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_outline.Count == 0) return;
        bool wantOpen = OutlinePanel.Visibility != Visibility.Visible;
        if (wantOpen && IsNarrowSidebarWidth && FolderSearchPanel.Visibility == Visibility.Visible)
            CloseFolderSearchPanelCore(restoreFocus: false);
        _outlineUserOpen = wantOpen;
        UpdateOutlineControls();
    }

    void UpdateOutlineControls()
    {
        bool hasHeadings = _outline.Count > 0;
        OutlineToggleBtn.IsEnabled = hasHeadings;
        OutlineToggleBtn.ToolTip = Loc.Get(hasHeadings ? "Md.OutlineToggleTip" : "Md.OutlineEmptyTip");

        bool shouldShow = hasHeadings && (_outlineUserOpen ?? (_outline.Count >= 3 && (_previewMode || _splitActive)));
        if (shouldShow && IsNarrowSidebarWidth && FolderSearchPanel.Visibility == Visibility.Visible)
            shouldShow = false;
        OutlinePanel.Visibility = shouldShow ? Visibility.Visible : Visibility.Collapsed;
        if (shouldShow && OutlineList.ItemsSource == null) BindOutline();
        else if (!shouldShow) OutlineList.ItemsSource = null;
        ReaderChapters.IsEnabled = hasHeadings;
        QueueReadingPosition();

        if (shouldShow)
            OutlineToggleBtn.SetResourceReference(BackgroundProperty, "Pill");
        else
            OutlineToggleBtn.Background = Brushes.Transparent;
    }

    void RefreshOutlineOnly()
    {
        var newDoc = MarkdownLite.Parse(CurrentText);
        bool outlineChanged = IsOutlineChanged(_doc.Outline, newDoc.Outline);
        _doc = newDoc;
        _docVersion++;
        if (outlineChanged)
            RebuildOutlineFromDoc();
        else
        {
            UpdateOutlineIndicesOnly();
            UpdateOutlineControls();
        }
    }

    // ---------- 单遍解析、大纲 O(1) 跳转与虚拟化增量渲染 ----------

    void RenderPreviewFull()
    {
        _selection.ClearSelection();
        _selection.ClearFindHighlight();
        _doc = MarkdownLite.Parse(CurrentText);
        _renderedRevision = _editorRevision;
        _docVersion++;
        _previewBlocks = new ObservableCollection<MdBlock>(_doc.Blocks);
        var cache = _previewBlocks.Count > 1000
            ? new VirtualizationCacheLength(.25, .5) : new VirtualizationCacheLength(1, 1);
        if (VirtualizingPanel.GetCacheLength(PreviewList) != cache)
            VirtualizingPanel.SetCacheLength(PreviewList, cache);
        PreviewList.ItemsSource = _previewBlocks;
        RebuildOutlineFromDoc();
        _selection.RefreshVisualTree();
    }

    void ApplyIncrementalPreviewUpdate()
    {
        var newDoc = MarkdownLite.Parse(CurrentText);
        _renderedRevision = _editorRevision;
        var oldBlocks = _doc.Blocks;
        var newBlocks = newDoc.Blocks;

        int prefix = 0;
        int maxPrefix = Math.Min(oldBlocks.Count, newBlocks.Count);
        while (prefix < maxPrefix && oldBlocks[prefix].ContentEquals(newBlocks[prefix]))
        {
            _previewBlocks[prefix].StartLine = newBlocks[prefix].StartLine;
            _previewBlocks[prefix].EndLine = newBlocks[prefix].EndLine;
            prefix++;
        }

        if (oldBlocks.Count == newBlocks.Count)
        {
            for (int i = prefix; i < newBlocks.Count; i++)
            {
                if (!oldBlocks[i].ContentEquals(newBlocks[i]))
                {
                    _previewBlocks[i] = newBlocks[i];
                }
                else
                {
                    _previewBlocks[i].StartLine = newBlocks[i].StartLine;
                    _previewBlocks[i].EndLine = newBlocks[i].EndLine;
                }
            }
        }
        else
        {
            int suffix = 0;
            int maxSuffix = Math.Min(oldBlocks.Count - prefix, newBlocks.Count - prefix);
            while (suffix < maxSuffix &&
                   oldBlocks[oldBlocks.Count - 1 - suffix].ContentEquals(newBlocks[newBlocks.Count - 1 - suffix]))
            {
                var oldTail = _previewBlocks[oldBlocks.Count - 1 - suffix];
                var newTail = newBlocks[newBlocks.Count - 1 - suffix];
                oldTail.StartLine = newTail.StartLine;
                oldTail.EndLine = newTail.EndLine;
                suffix++;
            }

            int removeCount = oldBlocks.Count - prefix - suffix;
            for (int r = 0; r < removeCount; r++)
                _previewBlocks.RemoveAt(prefix);

            int insertCount = newBlocks.Count - prefix - suffix;
            for (int k = 0; k < insertCount; k++)
                _previewBlocks.Insert(prefix + k, newBlocks[prefix + k]);
        }

        bool outlineChanged = IsOutlineChanged(_doc.Outline, newDoc.Outline);
        _doc = newDoc;
        _docVersion++;
        _selection.RefreshVisualTree();
        if (outlineChanged)
            RebuildOutlineFromDoc();
        else
            UpdateOutlineIndicesOnly();
    }

    static bool IsOutlineChanged(IReadOnlyList<MdOutlineItem> a, IReadOnlyList<MdOutlineItem> b)
    {
        if (a.Count != b.Count) return true;
        for (int i = 0; i < a.Count; i++)
            if (a[i].Level != b[i].Level || !string.Equals(a[i].Title, b[i].Title, StringComparison.Ordinal))
                return true;
        return false;
    }

    void UpdateOutlineIndicesOnly()
    {
        _outline.Clear();
        foreach (var h in _doc.Outline)
            _outline.Add((h.Level, h.Title, h.BlockIndex));
    }

    void RebuildOutlineFromDoc()
    {
        UpdateOutlineIndicesOnly();
        OutlineList.ItemsSource = null;
        UpdateOutlineControls();
    }

    sealed record OutlineEntry(int Index, int Level, string Title)
    {
        public string Label => Title.Length > 180 ? Title[..180] + "…" : Title;
        public Thickness Indent => new(6 + (Level - 1) * 10, 1, 6, 1);
    }

    void BindOutline() => OutlineList.ItemsSource = _outline
        .Select((h, i) => new OutlineEntry(i, h.Level, h.Title)).ToArray();

    void OutlineEntry_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: OutlineEntry row }) ScrollToHeading(row.Index);
    }

    /// <summary>O(1) 标题块索引跳转：预览/分屏直接 BringIndexIntoViewPublic，纯编辑态跳对应源码行</summary>
    void ScrollToHeading(int idx)
    {
        if (idx < 0 || idx >= _outline.Count) return;
        if (_previewMode || _splitActive)
            JumpToBlockIndex(_outline[idx].BlockIndex);
        else if (idx < _doc.Outline.Count)
            JumpToLineAfterLoad(_doc.Outline[idx].StartLine);
    }

    FrameworkElement? JumpToBlockIndex(int blockIdx)
    {
        if (blockIdx < 0 || blockIdx >= _previewBlocks.Count) return null;
        if (_previewVsp == null)
        {
            _pendingJumpBlock = blockIdx;
            PreviewList.UpdateLayout();
        }
        if (_previewVsp == null) return null;

        _previewVsp.BringIndexIntoViewPublic(blockIdx);
        PreviewList.UpdateLayout();
        var container = PreviewList.ItemContainerGenerator.ContainerFromIndex(blockIdx) as FrameworkElement;
        if (container != null)
            container.BringIntoView();
        _selection.RefreshVisualTree();
        return container;
    }

    // ---------- 滚动同步（编辑 ⇄ 预览 / 分屏联动） ----------

    int GetEditorAnchorLine()
    {
        var visual = Editor.GetFirstVisibleLineIndex();
        var offset = visual >= 0 ? Editor.GetCharacterIndexFromLineIndex(visual) : Editor.CaretIndex;
        return LogicalLineAt(Editor.Text, offset);
    }

    void ScrollEditorToSourceLine(int line)
    {
        int visual = Editor.GetLineIndexFromCharacterIndex(OffsetForLine(Editor.Text, line));
        if (visual >= 0) Editor.ScrollToLine(visual);
    }

    bool IsEditorAtBottom() =>
        Editor.ExtentHeight > Editor.ViewportHeight &&
        Editor.VerticalOffset >= Editor.ExtentHeight - Editor.ViewportHeight - 4;

    int FindBlockIndexByLine(int sourceLine)
    {
        var blocks = _doc.Blocks;
        if (blocks.Count == 0) return -1;
        int lo = 0, hi = blocks.Count - 1, ans = 0;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (blocks[mid].StartLine <= sourceLine)
            {
                ans = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return ans;
    }

    void SyncPreviewScrollFromLine(int lineIdx, bool atBottom)
    {
        if (_doc.Blocks.Count == 0) return;
        _syncingScroll = true;
        try
        {
            if (atBottom)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        JumpToBlockIndex(_doc.Blocks.Count - 1);
                        _previewHost?.ScrollToBottom();
                    }
                    finally
                    {
                        Dispatcher.BeginInvoke(() => _syncingScroll = false, DispatcherPriority.Background);
                    }
                }, DispatcherPriority.Loaded);
                return;
            }

            int bIdx = FindBlockIndexByLine(lineIdx);
            if (bIdx < 0) { _syncingScroll = false; return; }
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    JumpToBlockIndex(bIdx);
                }
                finally
                {
                    Dispatcher.BeginInvoke(() => _syncingScroll = false, DispatcherPriority.Background);
                }
            }, DispatcherPriority.Loaded);
        }
        catch (Exception ex)
        {
            AppLog.Warn("MdScrollSync", "Preview scroll sync failed", ex);
            _syncingScroll = false;
        }
    }

    int GetPreviewTopSourceLine()
    {
        if (_previewVsp == null || _previewHost == null || _previewVsp.Children.Count == 0)
            return 0;

        int bestLine = 0;
        double bestY = double.MaxValue;
        for (int i = 0; i < _previewVsp.Children.Count; i++)
        {
            if (_previewVsp.Children[i] is not FrameworkElement fe) continue;
            if (fe.DataContext is not MdBlock block) continue;
            try
            {
                var pt = fe.TransformToAncestor(_previewHost).Transform(new System.Windows.Point(0, 0));
                if (pt.Y + fe.ActualHeight > 0 && pt.Y < bestY)
                {
                    bestY = pt.Y;
                    bestLine = block.StartLine;
                    if (pt.Y >= -4) break;
                }
            }
            catch { }
        }
        return bestLine;
    }

    void Editor_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!_splitActive || _syncingScroll || _loading || Math.Abs(e.VerticalChange) < 0.5) return;
        SyncPreviewScrollFromLine(GetEditorAnchorLine(), IsEditorAtBottom());
    }

    void PreviewHost_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        QueueReadingPosition();
        _selection.RefreshVisualTree();
        if (_splitActive && !_syncingScroll && Math.Abs(e.VerticalChange) >= 0.5 && Editor.LineCount > 0)
        {
            _syncingScroll = true;
            try
            {
                int line = GetPreviewTopSourceLine();
                ScrollEditorToSourceLine(line);
            }
            finally
            {
                Dispatcher.BeginInvoke(() => _syncingScroll = false, DispatcherPriority.Background);
            }
        }
    }

    // ---------- Ctrl+F 文内搜索（编辑 + 预览 + >2MB 只读） ----------

    void OpenFindBar()
    {
        FindBar.Visibility = Visibility.Visible;
        FindBox.Focus();
        FindBox.SelectAll();
    }

    void FindBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseFindBar();
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            FindNext(backward: (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift);
        }
    }

    void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _previewFindIdx = -1;
        FindNext(backward: false);
    }

    void FindNextBtn_Click(object sender, RoutedEventArgs e) => FindNext(backward: false);

    void FindPrevBtn_Click(object sender, RoutedEventArgs e) => FindNext(backward: true);

    void FindCloseBtn_Click(object sender, RoutedEventArgs e) => CloseFindBar();

    void CloseFindBar()
    {
        _matchOffsets = [];
        _matchedRevision = -1;
        _matchedText = "";
        _selection.ClearFindHighlight();
        _findNoMatch = false;
        if (FindBar.Visibility == Visibility.Collapsed)
            return;
        FindBar.Visibility = Visibility.Collapsed;
        FocusEditor();
    }

    void FindNext(bool backward)
    {
        var term = FindBox.Text;
        if (term.Length == 0)
        {
            _findNoMatch = false;
            FindCount.Text = "";
            _selection.ClearFindHighlight();
            return;
        }

        bool searchPreview = _previewMode || (_splitActive && PreviewList.IsKeyboardFocusWithin);
        if (searchPreview)
            FindNextInPreview(term, backward);
        else
            FindNextInEditor(term, backward);
    }

    void FindNextInEditor(string term, bool backward)
    {
        var text = Editor.Text;
        int idx;
        if (backward)
        {
            int endPos = Editor.SelectionStart + term.Length - 2;
            idx = endPos >= 0 && text.Length > 0
                ? text.LastIndexOf(term, Math.Min(endPos, text.Length - 1), StringComparison.OrdinalIgnoreCase)
                : -1;
            if (idx < 0) idx = text.LastIndexOf(term, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            var from = Editor.SelectionStart + Editor.SelectionLength;
            idx = text.IndexOf(term, from, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) idx = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        }
        if (idx < 0)
        {
            _findNoMatch = true;
            FindCount.Text = Loc.Get("FindNoMatch");
            return;
        }
        _findNoMatch = false;
        Editor.Select(idx, term.Length);
        Editor.ScrollToLine(Editor.GetLineIndexFromCharacterIndex(idx));

        if (_matchedRevision != _editorRevision || !string.Equals(_matchedText,term,StringComparison.OrdinalIgnoreCase))
        {
            var offsets = new List<int>();
            for (int pos = 0; pos <= text.Length-term.Length;)
            {
                int at = text.IndexOf(term,pos,StringComparison.OrdinalIgnoreCase);
                if (at < 0) break;
                offsets.Add(at);
                pos = at + term.Length;
            }
            _matchOffsets=offsets.ToArray();
            _matchedRevision=_editorRevision;
            _matchedText=term;
        }
        int index=Array.BinarySearch(_matchOffsets,idx);
        FindCount.Text = (index<0 ? Math.Max(1,~index) : index+1) + "/" + _matchOffsets.Length;
    }

    void FindNextInPreview(string term, bool backward)
    {
        if (!string.Equals(_previewFindQuery, term, StringComparison.Ordinal) ||
            _previewFindDocVersion != _docVersion)
        {
            _previewFindQuery = term;
            _previewFindDocVersion = _docVersion;
            _previewFindIdx = -1;
            _previewMatches.Clear();

            var blocks = _doc.Blocks;
            var linkBaseDir = LinkBaseDir; // 与渲染同口径：可点击的相对链接只算链接文字，偏移才对得上
            for (int b = 0; b < blocks.Count; b++)
            {
                var plain = MarkdownLite.GetBlockPlainText(blocks[b], linkBaseDir);
                if (plain.Length == 0) continue;
                int pos = 0;
                while (pos < plain.Length)
                {
                    int at = plain.IndexOf(term, pos, StringComparison.OrdinalIgnoreCase);
                    if (at < 0) break;
                    _previewMatches.Add(new PreviewMatch(b, at, term.Length));
                    pos = at + Math.Max(1, term.Length);
                }
            }
        }

        if (_previewMatches.Count == 0)
        {
            _findNoMatch = true;
            FindCount.Text = Loc.Get("FindNoMatch");
            _selection.ClearFindHighlight();
            return;
        }

        _findNoMatch = false;
        if (backward)
            _previewFindIdx = _previewFindIdx <= 0 ? _previewMatches.Count - 1 : _previewFindIdx - 1;
        else
            _previewFindIdx = (_previewFindIdx + 1) % _previewMatches.Count;

        var m = _previewMatches[_previewFindIdx];
        FindCount.Text = $"{_previewFindIdx + 1}/{_previewMatches.Count}";

        var container = JumpToBlockIndex(m.BlockIndex);
        if (container != null)
        {
            var rect = _selection.HighlightBlockRange(container, m.CharOffset, m.Length);
            if (rect.HasValue)
                container.BringIntoView(rect.Value);
            else
                container.BringIntoView();
        }
    }

    // ---------- 预览区划词复制与快捷键 ----------

    void PreviewContextMenu_Opened(object sender, RoutedEventArgs e)
        => PreviewCopyMenuItem.IsEnabled = _selection.HasSelection;

    void PreviewCopy_Click(object sender, RoutedEventArgs e) => _selection.CopySelection();

    void PreviewSelectAll_Click(object sender, RoutedEventArgs e) => _selection.SelectAll();

    void PreviewHost_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.C && _selection.HasSelection)
        {
            e.Handled = true;
            _selection.CopySelection();
        }
        else if (e.Key == Key.A)
        {
            e.Handled = true;
            _selection.SelectAll();
        }
    }

    // ---------- 导出 HTML / 打印 PDF / 文件夹批量导出 ----------

    void ExportBtn_Click(object sender, RoutedEventArgs e)
    {
        bool fromPopup = MoreCommandsPopup.IsOpen;
        CloseMoreCommandsPopup();
        var menu = new ContextMenu();

        var htmlLight = new MenuItem { Header = Loc.Get("Md.ExportHtmlLight") };
        htmlLight.Click += (_, _) => ExportSingleHtml(darkTheme: false);
        menu.Items.Add(htmlLight);

        var htmlDark = new MenuItem { Header = Loc.Get("Md.ExportHtmlDark") };
        htmlDark.Click += (_, _) => ExportSingleHtml(darkTheme: true);
        menu.Items.Add(htmlDark);

        menu.Items.Add(new Separator());

        var printPdf = new MenuItem { Header = Loc.Get("Md.PrintPdf") };
        printPdf.Click += (_, _) => PrintOrExportPdf();
        menu.Items.Add(printPdf);

        menu.Items.Add(new Separator());

        var batchLight = new MenuItem { Header = Loc.Get("Md.BatchExport") + " (" + Loc.Get("ThemeLight") + ")" };
        batchLight.Click += (_, _) => _ = BatchExportFolderAsync(darkTheme: false);
        menu.Items.Add(batchLight);

        var batchDark = new MenuItem { Header = Loc.Get("Md.BatchExport") + " (" + Loc.Get("ThemeDark") + ")" };
        batchDark.Click += (_, _) => _ = BatchExportFolderAsync(darkTheme: true);
        menu.Items.Add(batchDark);

        ExportBtn.ContextMenu = menu;
        menu.PlacementTarget = fromPopup ? MoreCommandsBtn : ExportBtn;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    void ExportSingleHtml(bool darkTheme)
    {
        var baseName = _file == null
            ? Path.GetFileNameWithoutExtension(Loc.Get("MdUntitled"))
            : Path.GetFileNameWithoutExtension(_file);
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "HTML|*.html;*.htm",
            FileName = baseName + ".html",
            Title = Loc.Get("Md.Export"),
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var html = MdExport.ToHtml(CurrentText, ResolveImage, baseName, darkTheme);
            MdFileIo.WriteSmart(dlg.FileName, html, MdFileIo.Utf8NoBom);
            _ = ShowAlertAsync(Loc.Get("Md.ExportDoneTitle"), Loc.F("Md.ExportDoneFmt", dlg.FileName));
        }
        catch (Exception ex)
        {
            AppLog.Error("MdExportHtml", ex);
            _ = ShowAlertAsync(Loc.Get("Md.ErrorTitle"), Loc.F("Md.ExportFailedFmt", dlg.FileName));
        }
    }

    void PrintOrExportPdf()
    {
        var title = _file == null ? Loc.Get("MdUntitled") : Path.GetFileName(_file);
        try
        {
            MdExport.PrintWithDialog(CurrentText, ResolveImage, title);
        }
        catch (Exception ex)
        {
            AppLog.Error("MdPrint", ex);
            _ = ShowAlertAsync(Loc.Get("Md.ErrorTitle"), Loc.F("Md.ExportFailedFmt", title));
        }
    }

    async Task BatchExportFolderAsync(bool darkTheme)
    {
        if (_fileActionBusy) return;
        _fileActionBusy = true;
        try
        {
            var srcDlg = new Microsoft.Win32.OpenFolderDialog { Title = Loc.Get("Md.BatchPickSource") };
            if (!string.IsNullOrEmpty(_file))
                srcDlg.InitialDirectory = Path.GetDirectoryName(_file);
            if (srcDlg.ShowDialog(Window.GetWindow(this)) != true) return;

            var dstDlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = Loc.Get("Md.BatchPickOutput"),
                InitialDirectory = srcDlg.FolderName,
            };
            if (dstDlg.ShowDialog(Window.GetWindow(this)) != true) return;

            try
            {
                async Task<MdExportConflict> Resolve(IReadOnlyList<string> files)
                {
                    var message = Loc.F("Md.BatchConflicts", files.Count, string.Join("\n", files.Take(6)));
                    var choice = await ThemeDialog.ChooseAsync(message, [Loc.Get("Md.BatchSkip"), Loc.Get("Md.BatchRename"),
                        Loc.Get("Md.BatchReplace")], dangerIndex: 2);
                    return choice < 0 ? MdExportConflict.Cancel : (MdExportConflict)choice;
                }
                var res = await MdExport.BatchExportFolderAsync(srcDlg.FolderName, dstDlg.FolderName, darkTheme, resolve: Resolve);
                if (res.Cancelled) return;
                if (res.Succeeded == 0 && res.Failed == 0 && res.Skipped == 0)
                    await ShowAlertAsync(Loc.Get("Md.ExportDoneTitle"), Loc.Get("Md.BatchEmpty"));
                else
                    await ShowAlertAsync(Loc.Get("Md.ExportDoneTitle"),
                        Loc.F("Md.BatchDoneFmt", res.Succeeded, res.Failed, res.OutputDir) +
                        (res.Skipped > 0 ? "\n" + Loc.F("Md.BatchSkipped", res.Skipped) : ""));
            }
            catch (Exception ex)
            {
                AppLog.Error("MdBatchExport", ex);
                await ShowAlertAsync(Loc.Get("Md.ErrorTitle"), Loc.F("Md.ExportFailedFmt", dstDlg.FolderName));
            }
        }
        finally
        {
            _fileActionBusy = false;
        }
    }

    // ---------- 清理未引用 assets 图片 ----------

    async void CleanAssetsBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseMoreCommandsPopup();
        if (_fileActionBusy) return;
        _fileActionBusy = true;
        try
        {
            await CleanOrphanImagesAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("MdCleanOrphanImages", ex);
        }
        finally
        {
            _fileActionBusy = false;
        }
    }

    async Task CleanOrphanImagesAsync()
    {
        if (string.IsNullOrEmpty(_file))
        {
            await ShowAlertAsync(Loc.Get("Md.CleanOrphanImages"), Loc.Get("Md.CleanOrphanNoDoc"));
            return;
        }

        var docDir = Path.GetDirectoryName(_file);
        if (string.IsNullOrEmpty(docDir))
        {
            await ShowAlertAsync(Loc.Get("Md.CleanOrphanImages"), Loc.Get("Md.CleanOrphanNoDoc"));
            return;
        }

        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [Path.GetFullPath(_file)] = ImageReferences(CurrentText),
        };
        var scan = MdAssetCleaner.FindOrphanImages(docDir, overrides);
        if (scan.HadReadErrors)
        {
            await ShowAlertAsync(Loc.Get("Md.ErrorTitle"), Loc.Get("Md.CleanOrphanScanFailed"));
            return;
        }

        if (scan.OrphanFiles.Count == 0)
        {
            await ShowAlertAsync(Loc.Get("Md.CleanOrphanImages"), Loc.Get("Md.CleanOrphanNone"));
            return;
        }

        const int maxPreview = 12;
        var lines = scan.OrphanFiles
            .Take(maxPreview)
            .Select(p => "• " + Path.GetRelativePath(docDir, p).Replace('\\', '/'))
            .ToList();
        if (scan.OrphanFiles.Count > maxPreview)
            lines.Add(Loc.F("Md.CleanOrphanMoreFmt", scan.OrphanFiles.Count - maxPreview));

        var confirm = await ThemeDialog.ConfirmAsync(
            Loc.F("Md.CleanOrphanConfirmFmt", scan.OrphanFiles.Count, string.Join("\n", lines)),
            okText: Loc.Get("Md.MoveToRecycleBin"),
            danger: true);
        if (!confirm) return;

        var owner = Window.GetWindow(this);
        IntPtr hwnd = owner != null ? new System.Windows.Interop.WindowInteropHelper(owner).Handle : IntPtr.Zero;
        if (_file == null || !overrides.ContainsKey(Path.GetFullPath(_file))) return;
        overrides[Path.GetFullPath(_file)] = ImageReferences(CurrentText);
        var verified = MdAssetCleaner.FindOrphanImages(docDir, overrides);
        if (verified.HadReadErrors || !verified.OrphanFiles.SequenceEqual(scan.OrphanFiles, StringComparer.OrdinalIgnoreCase))
        {
            await ShowAlertAsync(Loc.Get("Md.ErrorTitle"), Loc.Get("Md.CleanOrphanScanFailed"));
            return;
        }
        var res = MdAssetCleaner.MoveToRecycleBin(verified.OrphanFiles, hwnd);
        MdImageCache.Clear();

        if (res.FailedCount == 0)
            await ShowAlertAsync(Loc.Get("Md.CleanOrphanImages"), Loc.F("Md.CleanOrphanDoneFmt", res.MovedCount));
        else if (res.MovedCount > 0)
            await ShowAlertAsync(Loc.Get("Md.ErrorTitle"), Loc.F("Md.CleanOrphanPartialFmt", res.MovedCount, res.FailedCount));
        else
            await ShowAlertAsync(Loc.Get("Md.ErrorTitle"), Loc.Get("Md.CleanOrphanFailed"));
    }

    // ---------- 跨文档全文检索（按需建索引） ----------

    void SearchDocsBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseMoreCommandsPopup();
        ToggleFolderSearchPanel();
    }

    void CloseFolderSearchBtn_Click(object sender, RoutedEventArgs e) => CloseFolderSearchPanel();

    void CloseFolderSearchPanel() => CloseFolderSearchPanelCore(restoreFocus: true);

    void CloseFolderSearchPanelCore(bool restoreFocus)
    {
        FolderSearchPanel.Visibility = Visibility.Collapsed;
        ReleaseSearchAndImageCaches(clearFolderIndex: true);
        if (restoreFocus)
            FocusEditor();
    }

    void ToggleFolderSearchPanel()
    {
        bool open = FolderSearchPanel.Visibility != Visibility.Visible;
        if (!open)
        {
            CloseFolderSearchPanel();
            return;
        }

        if (IsNarrowSidebarWidth && OutlinePanel.Visibility == Visibility.Visible)
        {
            _outlineUserOpen = false;
            UpdateOutlineControls();
        }
        UpdateFolderSearchPanelWidth();
        FolderSearchPanel.Visibility = Visibility.Visible;
        if (string.IsNullOrEmpty(_folderIndex.CurrentFolder))
        {
            var savedFolder = AppSettings.Current.MdSearchFolder;
            if (!string.IsNullOrEmpty(savedFolder) && Directory.Exists(savedFolder))
            {
                _ = IndexFolderAsync(savedFolder, alertOnTruncated: true, saveSearchFolder: false);
            }
            else if (!string.IsNullOrEmpty(_file))
            {
                var dir = Path.GetDirectoryName(_file);
                if (!string.IsNullOrEmpty(dir))
                    _ = IndexFolderAsync(dir, alertOnTruncated: true, saveSearchFolder: true);
            }
        }
        FolderSearchBox.Focus();
        FolderSearchBox.SelectAll();
    }

    internal void ChooseSearchFolder()
    {
        if (FolderSearchPanel.Visibility != Visibility.Visible) ToggleFolderSearchPanel();
        PickSearchFolderBtn_Click(this, new RoutedEventArgs());
    }

    void PickSearchFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Loc.Get("Md.PickFolder") };
        if (!string.IsNullOrEmpty(_folderIndex.CurrentFolder))
            dlg.InitialDirectory = _folderIndex.CurrentFolder;
        else if (!string.IsNullOrEmpty(AppSettings.Current.MdSearchFolder) && Directory.Exists(AppSettings.Current.MdSearchFolder))
            dlg.InitialDirectory = AppSettings.Current.MdSearchFolder;
        else if (!string.IsNullOrEmpty(_file))
            dlg.InitialDirectory = Path.GetDirectoryName(_file);
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        _ = IndexFolderAsync(dlg.FolderName, alertOnTruncated: true, saveSearchFolder: true);
    }

    void RefreshIndexBtn_Click(object sender, RoutedEventArgs e)
    {
        var target = !string.IsNullOrEmpty(_folderIndex.CurrentFolder)
            ? _folderIndex.CurrentFolder
            : AppSettings.Current.MdSearchFolder;
        if (string.IsNullOrEmpty(target) || !Directory.Exists(target))
        {
            PickSearchFolderBtn_Click(sender, e);
            return;
        }
        _ = IndexFolderAsync(target, alertOnTruncated: true, saveSearchFolder: false);
    }

    async Task IndexFolderAsync(string folder, bool alertOnTruncated = true, bool saveSearchFolder = true)
    {
        _folderSearchCts?.Cancel();
        _folderSearchCts = new CancellationTokenSource();
        var ct = _folderSearchCts.Token;
        SearchFolderPathTb.Text = folder;
        if (saveSearchFolder)
        {
            var st = AppSettings.Current;
            if (!string.Equals(st.MdSearchFolder, folder, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(st.MdSearchFolder, folder, StringComparison.OrdinalIgnoreCase)
                    && Window.GetWindow(this) is MainWindow host) host.ClearSearchCache();
                st.MdSearchFolder = folder;
                st.Save();
            }
        }
        try
        {
            await _folderIndex.BuildOrRefreshAsync(folder, ct);
            ct.ThrowIfCancellationRequested();
            RunFolderQuery();
            if (_folderIndex.ReadErrorCount > 0)
            {
                await Task.Delay(1200, ct);
                await _folderIndex.BuildOrRefreshAsync(folder, ct);
                ct.ThrowIfCancellationRequested();
                RunFolderQuery();
            }
            if (_folderIndex.HadEnumerationErrors && _folderIndex.DocumentCount == 0)
            {
                _ = ShowAlertAsync(Loc.Get("Md.ErrorTitle"), Loc.Get("Md.IndexFailed"));
            }
            else if (alertOnTruncated && _folderIndex.IsTruncated)
            {
                var maxMb = Math.Max(1L, _folderIndex.MaxTotalBytes / (1024 * 1024));
                _ = ShowAlertAsync(
                    Loc.Get("Md.IndexTruncatedTitle"),
                    Loc.F("Md.IndexTruncatedMsgFmt", _folderIndex.MaxFiles, maxMb, _folderIndex.DocumentCount));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Error("MdFolderIndex", ex);
            _ = ShowAlertAsync(Loc.Get("Md.ErrorTitle"), Loc.Get("Md.IndexFailed"));
        }
    }

    void FolderSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        FolderSearchHintTb.Visibility = FolderSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _folderSearchTimer.Stop();
        _folderSearchTimer.Start();
    }

    void FolderSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseFolderSearchPanel();
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _folderSearchTimer.Stop();
            RunFolderQuery();
            if (FolderSearchResults.Items.Count > 0)
            {
                FolderSearchResults.SelectedIndex = 0;
                _ = OpenSelectedSearchHitAsync();
            }
        }
    }

    void RunFolderQuery()
    {
        if (string.IsNullOrEmpty(_folderIndex.CurrentFolder))
        {
            FolderSearchResults.ItemsSource = null;
            UpdateFolderSearchStatus(0);
            return;
        }

        var hits = _folderIndex.Search(FolderSearchBox.Text);
        FolderSearchResults.ItemsSource = hits.Select(h => new SearchHitItem { Hit = h }).ToList();
        UpdateFolderSearchStatus(hits.Count);
    }

    void UpdateFolderSearchStatus(int hitCount)
    {
        if (string.IsNullOrEmpty(_folderIndex.CurrentFolder))
        {
            FolderSearchStatusTb.Text = Loc.Get("Md.NoFolderPicked");
            return;
        }
        var stats = _folderIndex.IsTruncated
            ? Loc.F("Md.IndexTruncatedStatsFmt", _folderIndex.DocumentCount, hitCount)
            : Loc.F("Md.IndexStatsFmt", _folderIndex.DocumentCount, hitCount);
        // 部分目录读不了、已被跳过：追加提示，别让用户以为检索结果是完整的
        FolderSearchStatusTb.Text = _folderIndex.HadEnumerationErrors
            ? stats + " · " + Loc.Get("Md.IndexPartialHint")
            : stats;
        if (_folderIndex.ReadErrorCount > 0)
            FolderSearchStatusTb.Text += " · " + Loc.F("Md.IndexReadErrors", _folderIndex.ReadErrorCount);
    }

    void FolderSearchResults_Open(object sender, MouseButtonEventArgs e) => _ = OpenSelectedSearchHitAsync();

    void FolderSearchResults_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = OpenSelectedSearchHitAsync();
        }
    }

    async Task OpenSelectedSearchHitAsync()
    {
        if (_fileActionBusy) return;
        if (FolderSearchResults.SelectedItem is not SearchHitItem item) return;
        var hit = item.Hit;
        if (!File.Exists(hit.FilePath)) return;
        if (!string.Equals(_file, hit.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            _fileActionBusy = true;
            try
            {
                if (!await ConfirmDiscardAsync()) return;
                LoadFile(hit.FilePath, hit.LineNumber);
            }
            catch (Exception ex)
            {
                AppLog.Error("MdOpenSearchHit", ex, hit.FilePath);
            }
            finally
            {
                _fileActionBusy = false;
            }
        }
        else
        {
            JumpToLineAfterLoad(hit.LineNumber);
        }
    }

    // ---------- 图片解析与剪贴板图片粘贴 ----------

    /// <summary>
    /// 预览内相对链接的基目录（MarkdownLite.LinkBaseDir）：跟随当前文档所在目录，未命名文档用草稿目录，与 ResolveImage 同口径。
    /// 加载 / 另存 / 新建 / 恢复草稿改变 _file 时同步更新；预览项渲染时经 MdBlockHost 读取该附加属性。
    /// </summary>
    string? UpdateLinkBaseDir()
    {
        string? dir;
        try
        {
            dir = _file != null ? Path.GetDirectoryName(_file) : MdDraftStore.DraftDir;
            if (string.IsNullOrEmpty(dir)) dir = null;
        }
        catch (Exception ex)
        {
            AppLog.Warn("MdLinkBaseDir", $"Failed to resolve link base dir for {_file}", ex);
            dir = null;
        }
        PreviewList.SetValue(MarkdownLite.LinkBaseDirProperty, dir);
        return dir;
    }

    void UpdatePreviewInteractivity()
    {
        Action<MdBlock, bool>? toggleCallback = !_readOnly && !_fileLocked && !Editor.IsReadOnly
            ? OnPreviewTaskToggle
            : null;
        PreviewList.SetValue(MarkdownLite.TaskToggleCallbackProperty, toggleCallback);
    }

    void OnPreviewTaskToggle(MdBlock block, bool isChecked)
    {
        if (_readOnly || _fileLocked || Editor.IsReadOnly) return;

        if (_renderedRevision != _editorRevision || !_previewBlocks.Contains(block))
        {
            _splitRenderTimer.Stop();
            RenderPreviewFull();
            return;
        }

        int prevSelStart = Editor.SelectionStart;
        int prevSelLen = Editor.SelectionLength;
        if (!MarkdownLite.TryToggleTaskInTextBox(Editor, block.StartLine, isChecked))
            return;

        if (_splitActive && prevSelStart >= 0 && prevSelStart + prevSelLen <= Editor.Text.Length)
            Editor.Select(prevSelStart, prevSelLen);

        _splitRenderTimer.Stop();
        if (_previewMode || _splitActive)
            ApplyIncrementalPreviewUpdate();
    }

    bool OnPreviewLinkNavigate(Uri uri)
    {
        if (uri == null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeFile || uri.IsUnc)
            return false;

        var localPath = uri.LocalPath;
        var ext = Path.GetExtension(localPath);
        if (!ext.Equals(".md", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
            return false;

        _ = OpenRelativeNoteLinkAsync(localPath);
        return true;
    }

    async Task OpenRelativeNoteLinkAsync(string targetPath)
    {
        if (_fileActionBusy) return;
        if (MarkdownLite.IsUncPath(targetPath) || !File.Exists(targetPath)) return;
        if (string.Equals(_file, targetPath, StringComparison.OrdinalIgnoreCase)) return;

        _fileActionBusy = true;
        try
        {
            if (!await ConfirmDiscardAsync()) return;
            if (!File.Exists(targetPath)) return;
            if (LoadFile(targetPath) && !_previewMode && !_splitActive)
                EnterPreviewModeCore(persist: false);
        }
        catch (Exception ex)
        {
            AppLog.Error("MdOpenRelativeLink", ex, targetPath);
        }
        finally
        {
            _fileActionBusy = false;
        }
    }

    string? ResolveImage(string name)
    {
        try
        {
            if (MarkdownLite.IsUncPath(name)) return null;
            var dir = _file != null ? Path.GetDirectoryName(_file) : MdDraftStore.DraftDir;
            if (!string.IsNullOrEmpty(dir) && MarkdownLite.IsUncPath(dir)) return null;

            foreach (var cand in MdExport.EnumerateImageTargetCandidates(name))
            {
                if (MarkdownLite.IsUncPath(cand)) continue;
                if (Path.IsPathRooted(cand))
                {
                    if (File.Exists(cand)) return cand;
                    continue;
                }
                if (string.IsNullOrEmpty(dir)) continue;
                var p = Path.GetFullPath(Path.Combine(dir, cand.Replace('/', Path.DirectorySeparatorChar)));
                if (!MarkdownLite.IsUncPath(p) && File.Exists(p))
                    return p;
            }
            return null;
        }
        catch (Exception ex)
        {
            AppLog.Warn("MdResolveImage", $"Failed to resolve image path: {name}", ex);
            return null;
        }
    }

    void OnEditorPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (_fileLocked || _readOnly) return;
        try
        {
            if (TryHandleClipboardImagePaste())
                e.CancelCommand();
        }
        catch (Exception ex)
        {
            AppLog.Error("MdEditorPaste", ex);
        }
    }

    bool TryHandleClipboardImagePaste()
    {
        if (!ProtectDeferredDraft()) return false;
        if (!MdClipboard.TryPasteImages(_file, MdDraftStore.DraftAssetsDir, out var relPaths, out var blank))
            return false;

        if (relPaths.Count > 0)
        {
            var sb = new StringBuilder();
            foreach (var rel in relPaths)
                sb.Append($"![{Loc.Get("ImageAlt")}]({rel})\n");
            var insert = sb.ToString();
            RememberImages(insert);
            var start = Editor.SelectionStart;
            var selLen = Editor.SelectionLength;
            Editor.Text = Editor.Text.Remove(start, selLen).Insert(start, insert);
            Editor.CaretIndex = start + insert.Length;
            Editor.Focus();
        }

        if (blank)
            _ = ShowAlertAsync(Loc.Get("PasteBlankTitle"), Loc.Get("PasteBlankHint"));

        return true;
    }

    // ---------- 编辑器事件 ----------

    void Editor_TextChanged(object sender, TextChangedEventArgs e)
    {
        _editorRevision++;
        if(_matchOffsets.Length>0)_matchOffsets=[];
        if (_loading) return;
        SetDirty(true);
        int len = Editor.Text.Length;
        if (len <= 256_000)
            UpdateStatusSummary();

        if (_splitActive)
        {
            _splitRenderTimer.Stop();
            _splitRenderTimer.Start();
        }
        else if (!_previewMode)
        {
            if (len <= 65_536)
            {
                RefreshOutlineOnly();
            }
            else
            {
                _splitRenderTimer.Stop();
                _splitRenderTimer.Start();
            }
        }
    }

    void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.S) { e.Handled = true; Save(); }
        else if (e.Key == Key.E) { e.Handled = true; ToggleMode(); }
        else if (e.Key == Key.O) { e.Handled = true; OpenBtn_Click(sender, e); }
        else if (e.Key == Key.N) { e.Handled = true; NewBtn_Click(sender, e); }
        else if (e.Key == Key.V && !_fileLocked && !_readOnly)
        {
            try
            {
                if (TryHandleClipboardImagePaste())
                {
                    e.Handled = true;
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("MdEditorPasteKey", ex);
            }
        }
    }

    /// <summary>预览/编辑通用快捷键（挂在 UserControl 级）</summary>
    void View_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11 && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (!e.IsRepeat) ToggleReading();
            return;
        }
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (MoreCommandsPopup.IsOpen)
            {
                e.Handled = true;
                CloseMoreCommandsPopup();
                MoreCommandsBtn.Focus();
                return;
            }
            if (FindBar.Visibility == Visibility.Visible)
            {
                e.Handled = true;
                CloseFindBar();
                return;
            }
            if (FolderSearchPanel.Visibility == Visibility.Visible)
            {
                e.Handled = true;
                CloseFolderSearchPanel();
                return;
            }
            if (_reading) { e.Handled = true; LeaveReading(); return; }
        }

        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Enter)
        {
            e.Handled = true;
            if (!e.IsRepeat) ToTaskBtn_Click(sender, e);
            return;
        }

        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.F)
        {
            e.Handled = true;
            ToggleFolderSearchPanel();
            return;
        }

        if (e.Key==Key.F3 && FindBar.Visibility==Visibility.Visible &&
            Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            e.Handled=true;
            FindNext(Keyboard.Modifiers==ModifierKeys.Shift);
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.O) { e.Handled = true; OpenBtn_Click(sender, e); }
        else if (e.Key == Key.N) { e.Handled = true; NewBtn_Click(sender, e); }
        else if (e.Key == Key.E) { e.Handled = true; ToggleMode(); }
        else if (e.Key == Key.S) { e.Handled = true; Save(); }
        else if (e.Key == Key.H) { e.Handled = true; if(!e.IsRepeat)ReplaceText_Click(sender,e); }
        else if (e.Key == Key.F)
        {
            e.Handled = true;
            OpenFindBar();
        }
    }

    // ---------- 拖拽打开 ----------

    static bool TryGetDroppedNoteFile(IDataObject? data, out string filePath)
    {
        filePath = "";
        if (data == null || !data.GetDataPresent(DataFormats.FileDrop)) return false;
        if (data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return false;
        foreach (var f in files)
        {
            if (string.IsNullOrWhiteSpace(f) || MarkdownLite.IsUncPath(f)) continue;
            var ext = Path.GetExtension(f);
            if (!ext.Equals(".md", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!File.Exists(f))
                continue; // 忽略名为 demo.md 的目录或不存在路径
            filePath = f;
            return true;
        }
        return false;
    }

    void View_DragOver(object sender, DragEventArgs e)
    {
        // 非文件拖放（例如编辑器内部的文本选区拖拽）放行给 TextBox 原生逻辑处理
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = TryGetDroppedNoteFile(e.Data, out _) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    async void View_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;
        if (!TryGetDroppedNoteFile(e.Data, out var md)) return;
        if (_fileActionBusy) return;
        _fileActionBusy = true;
        try
        {
            if (!await ConfirmDiscardAsync()) return;
            if (LoadFile(md))
                EnterPreviewModeCore(persist: false);
        }
        catch (Exception ex)
        {
            AppLog.Error("MdViewDrop", ex, md);
        }
        finally
        {
            _fileActionBusy = false;
        }
    }

    void UpdateWindowTitle()
    {
        // 本视图不可见时窗口标题归 MainWindow.SwitchTool 管（切走时复位为 AppTitle）：
        // RefreshLocale 排队的回调若在切页后才执行，不得把 Md 文件名写回去；重新可见时由 SyncVisibilityState 补写
        if (!IsVisible) return;
        if (Window.GetWindow(this) is { } w)
            w.Title = (_file == null ? Loc.Get("MdUntitled") : Path.GetFileName(_file)) + " · " + Loc.Get("AppTitle");
    }
}
