using System.Windows;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    bool _paletteOpen;
    PaletteWindow? _activePalette;
    MdFolderIndex? _paletteIndex;
    MdFolderIndex? _quickIndex;
    MdFolderIndex? _journalIndex;
    System.Windows.Threading.DispatcherTimer? _indexExpiry;

    internal MdFolderIndex TakeSearchIndex()
    {
        _indexExpiry?.Stop();
        var folder = _settings.MdSearchFolder;
        if (string.IsNullOrWhiteSpace(folder))
        {
            ClearExternalIndex();
            return new MdFolderIndex();
        }
        if (_paletteIndex != null && !string.Equals(_paletteIndex.CurrentFolder, folder, StringComparison.OrdinalIgnoreCase))
            ClearExternalIndex();
        if (_mdView is { FolderIndex.DocumentCount: > 0 } notes &&
            string.Equals(notes.FolderIndex.CurrentFolder, folder, StringComparison.OrdinalIgnoreCase))
        {
            ClearExternalIndex();
            return notes.FolderIndex;
        }
        return _paletteIndex ??= new MdFolderIndex();
    }

    internal void ReleaseSearchIndex()
    {
        if (_settings.LowPowerMode || _shutdown.IsClosingCommitted || _lifecycleCts.IsCancellationRequested)
        {
            ClearSearchCache();
            return;
        }
        if (_paletteIndex != null && (_paletteIndex.DocumentCount == 0 || _paletteIndex.TotalBytes > 16L * 1024 * 1024 ||
            !string.Equals(_settings.MdSearchFolder, _paletteIndex.CurrentFolder, StringComparison.OrdinalIgnoreCase)))
            ClearExternalIndex();
        if (_quickIndex is { } quick && (quick.DocumentCount == 0 || quick.TotalBytes + (_paletteIndex?.TotalBytes ?? 0) > 16L * 1024 * 1024))
        {
            quick.Clear();
            _quickIndex = null;
        }
        if (_journalIndex is { } local && (local.DocumentCount == 0 ||
            local.TotalBytes + (_quickIndex?.TotalBytes ?? 0) + (_paletteIndex?.TotalBytes ?? 0) > 16L * 1024 * 1024))
        {
            local.Clear();
            _journalIndex = null;
        }
        if (_paletteIndex == null && _quickIndex == null && _journalIndex == null) return;
        if (_indexExpiry == null)
        {
            _indexExpiry = new() { Interval = TimeSpan.FromMinutes(2) };
            _indexExpiry.Tick += (_, _) => ClearSearchCache();
        }
        _indexExpiry.Start();
    }

    internal void ClearSearchCache()
    {
        _indexExpiry?.Stop();
        _quickIndex?.Clear();
        _quickIndex = null;
        _journalIndex?.Clear();
        _journalIndex = null;
        ClearExternalIndex();
    }

    void ClearExternalIndex()
    {
        _paletteIndex?.Clear();
        _paletteIndex = null;
    }

    internal QuickSearch SearchSnapshot(MdFolderIndex index)
    {
        MdFolderIndex LocalIndex() => new(maxTotalBytes: (_settings.LowPowerMode ? 4L : 16L) * 1024 * 1024) { CapturesOnly = true };
        var captures = string.Equals(_settings.MdSearchFolder.TrimEnd('\\','/'), QuickCapture.Root, StringComparison.OrdinalIgnoreCase)
            ? index : _quickIndex ??= LocalIndex();
        return new(_all.Select(t => t.Item), _launchView?.Data ?? LauncherStorage.Load(), _settings.RecentFiles,
            index, _settings.SmartLists, captures, _journalIndex ??= LocalIndex(), _settings.Toolbox);
    }

    void OpenGlobalPalette() => ShowSearch(_settings.CompactGlobalSearch);
    void OpenPalette() => ShowSearch(false);

    void PaletteBtn_Click(object sender, RoutedEventArgs e) => OpenPalette();

    internal async void ShowSearch(bool compact)
    {
        if (Presenting) return;
        if (_activePalette is { IsVisible: true } active) { active.Activate(); return; }
        if (_paletteOpen || !IsEnabled || ThemeDialog.IsOpen || _shutdown.IsClosingCommitted) return;
        _paletteOpen = true;
        var previous = compact ? Native.GetForegroundWindow() : IntPtr.Zero;
        try
        {
            if (!compact && (!IsVisible || WindowState == WindowState.Minimized || !IsActive)) ShowFromTray();
            if (_detailVm != null) CommitDetailEdits();
            var index = TakeSearchIndex();
            var palette = new PaletteWindow(SearchSnapshot(index), index, this);
            _activePalette = palette;
            if (compact)
            {
                palette.UseCompactLayout();
            }
            else palette.Owner = this;
            bool accepted = palette.ShowDialog() == true;
            if (_shutdown.IsClosingCommitted || _lifecycleCts.IsCancellationRequested) return;
            if (accepted && palette.Selection is { } selected)
            {
                if (compact && (!IsVisible || !IsActive || WindowState == WindowState.Minimized)) ShowFromTray();
                await ActivateSearchResultAsync(selected);
            }
            else if (compact && previous != IntPtr.Zero && Native.IsWindowVisible(previous)
                 && (Native.GetForegroundWindow() == IntPtr.Zero || WindowZOrder.IsForegroundOwnedByCurrentProcess()))
                Native.SetForegroundWindow(previous);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Error("Palette", ex);
            if (!_shutdown.IsClosingCommitted)
                await ThemeDialog.AlertAsync(Loc.Get("Palette.Title"), Loc.Get("Palette.Errors"));
        }
        finally
        {
            _activePalette = null;
            _paletteOpen = false;
            ReleaseSearchIndex();
        }
    }

    internal async Task ActivateSearchResultAsync(SearchResult result)
    {
        switch (result.Kind)
        {
            case SearchKind.Todo:
                if (Guid.TryParse(result.Key, out var id) && FindVmById(id) is { } task) RevealTask(task);
                break;
            case SearchKind.CreateTask:
                await CreateLinkedTaskAsync(result.Key, null, result.Schedule);
                break;
            case SearchKind.SmartList:
                if (_settings.SmartLists.FirstOrDefault(r => r.Id == result.Key) is { } rule)
                {
                    CloseOverlaysBeforeToolSwitch();
                    UseSmartList(rule.Options);
                }
                break;
            case SearchKind.Note:
                if (!await Task.Run(() => MdDraftStore.IsAcceptableDraftFilePath(result.Key)))
                {
                    await ThemeDialog.AlertAsync(Loc.Get("NavMd"), Loc.Get("Notes.SourceError"));
                    return;
                }
                if (await EnsureMdView().OpenAtAsync(result.Key, result.Line))
                {
                    CloseOverlaysBeforeToolSwitch();
                    SwitchTool(ToolTab.Md);
                }
                break;
            case SearchKind.CreateNote:
                if (await EnsureMdView().OpenGeneratedAsync("# " + result.Key + "\n\n"))
                {
                    CloseOverlaysBeforeToolSwitch();
                    SwitchTool(ToolTab.Md);
                }
                break;
            case SearchKind.Shortcut:
                var launcher = EnsureLaunchView();
                var item = launcher.AllShortcuts().FirstOrDefault(t => t.Item.Id == result.Key);
                if (item != null && await ThemeDialog.ConfirmAsync(Loc.F("Palette.Confirm",
                        item.Name, item.TargetSummary), Loc.Get("Palette.Open")))
                    await launcher.LaunchCoreAsync(item, keepOpen: false);
                break;
            case SearchKind.Workspace:
                CloseOverlaysBeforeToolSwitch();
                SwitchTool(ToolTab.Launch);
                EnsureLaunchView().ShowWorkspaces(result.Key);
                break;
            case SearchKind.Command:
                if(result.PersonalId is Guid linked && result.Key is "Home" or "Cards")
                {
                    if(_settings.Toolbox.PersonalSearch)OpenToolbox(result.Key,new ToolInput(Source:linked.ToString("N")));
                    break;
                }
                if (result.Key == "Kit.Title" || ToolCatalog.Find(result.Key) != null)
                {
                    OpenToolbox(ToolCatalog.Find(result.Key)?.Id);
                    break;
                }
                switch (result.Key)
                {
                    case "Layout.GoFocus":
                    case "Layout.GoSide":
                    case "Layout.GoTabs":
                        CloseOverlaysBeforeToolSwitch();
                        SwitchTool(ToolTab.Launch);
                        EnsureLaunchView().SelectLayout(result.Key switch
                        {
                            "Layout.GoFocus" => "focus",
                            "Layout.GoSide" => "sidebar",
                            _ => "tabs"
                        });
                        break;
                    case "Timeline.Go":
                        CloseOverlaysBeforeToolSwitch();
                        SwitchTool(ToolTab.Todo);
                        SetTodoPresentation(calendar: false, timeline: true, save: true);
                        ShowTimelineDay(DateTime.Today);
                        break;
                    case "Recovery.Title": await ShowRecoveryAsync(); break;
                    case "Workspace.Title":
                        CloseOverlaysBeforeToolSwitch();
                        SwitchTool(ToolTab.Launch);
                        EnsureLaunchView().ShowWorkspaces();
                        break;
                    case "Palette.OpenFolder":
                        CloseOverlaysBeforeToolSwitch();
                        SwitchTool(ToolTab.Md);
                        EnsureMdView().ChooseSearchFolder();
                        break;
                    case "SettingsTitle": ShowSettings(); break;
                    case "Activity.Title": ShowActivity(); break;
                    case "Hours.Title": ShowWorkReview(); break;
                    case "Capture.Title": OpenCapture(); break;
                    case "Quick.Inbox": ShowInbox(); break;
                    case "Tpl.Title": ShowTemplates(_tab == ToolTab.Md ? _mdView : null); break;
                    case "Focus.Mini": ShowFocusBar(); break;
                    case "Focus.Timer":
                        CloseOverlaysBeforeToolSwitch();
                        SwitchTool(ToolTab.Todo);
                        if (_calMode) SetCalendarMode(false, true);
                        ToggleFocusTimer();
                        break;
                    case "Todo.ReviewDaily": await OpenReviewInNotesAsync(false); break;
                    case "Todo.ReviewWeekly": await OpenReviewInNotesAsync(true); break;
                }
                break;
        }
    }
}
