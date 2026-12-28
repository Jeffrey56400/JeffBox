using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TodoApp.Models;
using TodoApp.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using DataObject = System.Windows.DataObject;
using ComboBox = System.Windows.Controls.ComboBox;

namespace TodoApp;

public partial class MainWindow
{
    // 响应式右侧滑出详情抽屉（>=860px 并排推开，<860px 遮罩浮层）
    public const double DetailDrawerWidth = 368.0;
    public const double DetailSplitThresholdWidth = 860.0;

    TodoViewModel? _detailVm;
    bool _populatingDetail;
    bool _notesPreviewOn;
    long _overlayShownAt;      // 防双击误关浮层

    internal bool IsDetailSplitMode =>
        DetailOverlay != null &&
        DetailOverlay.Visibility == Visibility.Visible &&
        _tab == ToolTab.Todo &&
        GetEffectiveWindowWidth() >= DetailSplitThresholdWidth;

    void InitDetail()
    {
        HourCombo.ItemsSource = Enumerable.Range(0, 24).Select(i => $"{i:00}").ToList();
        MinCombo.ItemsSource = Enumerable.Range(0, 12).Select(i => $"{i * 5:00}").ToList();

        // 两个 Markdown 编辑框都支持 Ctrl+V 直接粘贴图片
        DataObject.AddPastingHandler(DetailNotesBox, OnNotesPaste);
    }

    void InitDetailOnInit()
    {
        DueDatePicker.DatePicked += DueDatePicker_DatePicked;
    }

    bool TryHandleDetailKey(KeyEventArgs e)
    {
        if (MoveOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            CloseMoveOverlay();
            e.Handled = true;
            return true;
        }
        if (DetailOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Z && e.KeyboardDevice.Modifiers == ModifierKeys.Control && _pendingUndo is { Count: > 0 })
            {
                if (Keyboard.FocusedElement is TextBox tb && tb.CanUndo)
                    return false;
                UndoPendingDelete();
                e.Handled = true;
                return true;
            }
            if (e.Key == Key.Escape)
            {
                if (TryCloseOpenDetailDropdown(e.OriginalSource as DependencyObject, out bool deferToControl))
                {
                    if (!deferToControl)
                        e.Handled = true;
                    return !deferToControl;
                }
                if (IsDetailSplitMode &&
                    !IsDescendantOrOwnedPopup(Keyboard.FocusedElement as DependencyObject, DetailOverlay) &&
                    ((ReferenceEquals(Keyboard.FocusedElement, SearchBox) && SearchBox.Text.Length > 0) ||
                     HasOpenTodoDropdownOrNewDetails() ||
                     (_calMode && _calQuickAddGrid?.Visibility == Visibility.Visible && ReferenceEquals(Keyboard.FocusedElement, _calQuickAddBox))))
                {
                    return false;
                }
                CloseDetail();
                e.Handled = true;
                return true;
            }
        }
        return false;
    }

    bool TryCloseOpenDetailDropdown(DependencyObject? source, out bool deferToControl)
    {
        deferToControl = false;
        if (source != null && FindParent<ContextMenu>(source) != null)
        {
            deferToControl = true;
            return true;
        }
        if (HourCombo.IsDropDownOpen)
        {
            HourCombo.IsDropDownOpen = false;
            HourCombo.Focus();
            return true;
        }
        if (MinCombo.IsDropDownOpen)
        {
            MinCombo.IsDropDownOpen = false;
            MinCombo.Focus();
            return true;
        }
        if (DetailRecurrenceCombo.IsDropDownOpen)
        {
            DetailRecurrenceCombo.IsDropDownOpen = false;
            DetailRecurrenceCombo.Focus();
            return true;
        }
        if (DetailRemindAdvanceCombo.IsDropDownOpen)
        {
            DetailRemindAdvanceCombo.IsDropDownOpen = false;
            DetailRemindAdvanceCombo.Focus();
            return true;
        }
        if (DueDatePicker.FindName("CalPopup") is Popup { IsOpen: true } calPopup)
        {
            calPopup.IsOpen = false;
            DueDatePicker.FocusField();
            return true;
        }
        if (source != null &&
            (FindParent<ComboBox>(source) is { IsDropDownOpen: true } ||
             FindParent<Popup>(source) is { IsOpen: true }))
        {
            deferToControl = true;
            return true;
        }
        return false;
    }

    void ApplyDetailLanguage()
    {
        DetailTitleTb.Text = Loc.Get("DetailTitle");
        DetailsLabelTb.Text = Loc.Get("DetailsLabel");
        InsertImageBtn.Content = Loc.Get("InsertImage");
        ImportMdBtn.Content = Loc.Get("ImportMd");
        PreviewBtn.Content = Loc.Get(_notesPreviewOn ? "Edit" : "Preview");
        DueLabelTb.Text = Loc.Get("DueLabel");
        NoDeadlineBtn.Content = Loc.Get("NoDeadline");
        RemindLabelTb.Text = Loc.Get("RemindLabel");
        RemindTextTb.Text = Loc.Get("RemindText");
        RemindHintTb.Text = Loc.Get("RemindHint");
        DetailSnooze15mBtn.Content = Loc.Get("Todo.Snooze15m");
        DetailSnooze1hBtn.Content = Loc.Get("Todo.Snooze1h");
        DetailSnoozeTomorrowBtn.Content = Loc.Get("Todo.SnoozeTomorrow");
        PriorityLabelTb.Text = Loc.Get("PriorityLabel");
        DetailRecurrenceLabelTb.Text = Loc.Get("Todo.RecurrenceLabel");
        DetailP0.Content = Loc.PriorityName(0);
        DetailP1.Content = Loc.PriorityName(1);
        DetailP2.Content = Loc.PriorityName(2);
        DetailP3.Content = Loc.PriorityName(3);
        SubtasksLabelTb.Text = Loc.Get("SubtasksLabel");
        AddSubHintTb.Text = Loc.Get("AddSubtaskPlaceholder");
        DetailDeleteBtn.Content = Loc.Get("Delete");
        DetailDoneBtn.Content = Loc.Get("Done");
        DueDatePicker.RefreshLocale();
    }

    internal static string FormatDetailMetaText(TodoViewModel vm)
    {
        var created = Loc.F("CreatedAtFmt", vm.CreatedText);
        if (vm.IsDone && !string.IsNullOrEmpty(vm.CompletedText))
            return $"{created} · {Loc.F("Todo.CompletedAtFmt", vm.CompletedText)}";
        return created;
    }

    void RefreshDetailOnLanguageChanged()
    {
        // 预览开着时切语言：用新语言重渲染
        if (_detailVm != null)
        {
            UpdateDetailRemindEnabled(_detailVm.DueAt != null);
            DetailMetaText.Text = FormatDetailMetaText(_detailVm);
            PlanStatus.Text = _detailVm.PlanText;
            SubtasksLabelTb.Text = $"{Loc.Get("SubtasksLabel")} {_detailVm.Children.Count}";
            BreadcrumbTb.Text = _detailVm.Parent == null ? "" : Loc.F("BreadcrumbFmt", _detailVm.Breadcrumb);
            if (_notesPreviewOn)
            {
                RenderDetailNotesPreview();
            }
        }
    }

    /// <summary>
    /// 强制提交详情浮层中所有 UpdateSourceTrigger=LostFocus 的输入框修改。
    /// 关闭详情、重入切换详情任务、直接退出窗口/注销/导出导入备份前统一调用，防止未失焦编辑丢失。
    /// </summary>
    internal void CommitDetailEdits()
    {
        if (_detailVm == null) return;
        DetailTitleBox?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        DetailNotesBox?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (OverlaySubList != null)
        {
            foreach (var tb in FindChildren<TextBox>(OverlaySubList))
                tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        }
    }

    // ---------- 响应式右侧滑出详情抽屉（实时编辑，任意层级） ----------

    internal void UpdateDetailDrawerLayout(bool animateMask = false)
    {
        if (TodoView == null || DetailOverlay == null || OverlayMask == null || OverlayCard == null)
            return;

        if (DetailOverlay.Visibility != Visibility.Visible)
        {
            KeyboardNavigation.SetTabNavigation(DetailOverlay, KeyboardNavigationMode.Cycle);
            TodoView.Margin = new Thickness(0);
            OverlayMask.BeginAnimation(UIElement.OpacityProperty, null);
            OverlayMask.Opacity = 0;
            OverlayMask.IsHitTestVisible = false;
            OverlayCard.Effect = null;
            return;
        }

        bool split = _tab == ToolTab.Todo && GetEffectiveWindowWidth() >= DetailSplitThresholdWidth;
        KeyboardNavigation.SetTabNavigation(DetailOverlay, split ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.Cycle);
        if (split)
        {
            TodoView.Margin = new Thickness(0, 0, DetailDrawerWidth, 0);
            OverlayMask.BeginAnimation(UIElement.OpacityProperty, null);
            OverlayMask.Opacity = 0;
            OverlayMask.IsHitTestVisible = false;
            OverlayCard.Effect = null;
        }
        else
        {
            TodoView.Margin = new Thickness(0);
            OverlayMask.IsHitTestVisible = true;
            if (animateMask && Motion.Enabled)
            {
                var maskFade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150));
                OverlayMask.BeginAnimation(UIElement.OpacityProperty, maskFade);
            }
            else
            {
                OverlayMask.BeginAnimation(UIElement.OpacityProperty, null);
                OverlayMask.Opacity = 1;
            }
            UpdateDetailDrawerShadow();
        }
    }

    internal void UpdateDetailDrawerShadow()
    {
        if (OverlayCard == null || DetailOverlay?.Visibility != Visibility.Visible || IsDetailSplitMode)
            return;

        OverlayCard.Effect = _settings.LowPowerMode || SystemParameters.HighContrast ? null : new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 24,
            ShadowDepth = 6,
            Direction = 180,
            Opacity = Theme.IsDark ? 0.44 : 0.20,
            Color = Theme.Color("ShadowColor"),
        };
    }

    void OpenDetail(TodoViewModel vm)
    {
        _hoverTimer.Stop();
        _popupCloseTimer.Stop();
        ClosePreview();
        bool wasAlreadyOpen = DetailOverlay.Visibility == Visibility.Visible;
        if (_detailVm != null)
            CommitDetailEdits();

        _detailVm = vm;
        _populatingDetail = true;

        DetailOverlay.DataContext = vm;
        bool linked = vm.Item.InboxKeys is { Count: > 0 };
        SourceNotePanel.Visibility = vm.Item.SourceNote == null && !linked && vm.Item.LifeLink==null ? Visibility.Collapsed : Visibility.Visible;
        PersonalSource.Visibility=vm.Item.LifeLink!=null?Visibility.Visible:Visibility.Collapsed;
        SourceNoteBtn.Visibility = RelinkSource.Visibility = vm.Item.SourceNote == null ? Visibility.Collapsed : Visibility.Visible;
        RelatedSources.Visibility = linked ? Visibility.Visible : Visibility.Collapsed;
        SourceNoteBtn.ToolTip = vm.Item.SourceNote?.FilePath;
        PlanStatus.Text = vm.PlanText;
        BreadcrumbTb.Text = vm.Parent == null ? "" : Loc.F("BreadcrumbFmt", vm.Breadcrumb);
        BreadcrumbTb.Visibility = vm.Parent == null ? Visibility.Collapsed : Visibility.Visible;

        DueDatePicker.SelectedDate = vm.DueAt?.Date;
        HourCombo.SelectedIndex = vm.DueAt?.Hour ?? 9;
        SetMinuteCombo(MinCombo, vm.DueAt?.Minute ?? 0);
        PopulateRemindAdvanceCombo(DetailRemindAdvanceCombo, vm.RemindAdvanceMinutes);
        UpdateDetailRemindEnabled(vm.DueAt != null);
        SetPriorityRadio(vm.Priority);
        if (_combosReady) DetailRecurrenceCombo.SelectedIndex = (int)vm.Recurrence;

        OverlaySubList.ItemsSource = vm.Children;
        SubtasksLabelTb.Text = $"{Loc.Get("SubtasksLabel")} {vm.Children.Count}";
        AddSubtaskBox.Clear();

        DetailMetaText.Text = FormatDetailMetaText(vm);
        SetNotesPreview(false);
        _populatingDetail = false;

        DetailOverlay.Visibility = Visibility.Visible;
        UpdateDetailDrawerLayout(animateMask: !wasAlreadyOpen);
        DetailOverlay.UpdateLayout();
        DetailTitleBox.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        DetailNotesBox.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        _overlayShownAt = Environment.TickCount64;

        double startX = wasAlreadyOpen ? 10.0 : 28.0;
        double startOpacity = wasAlreadyOpen ? 0.85 : 0.0;
        OverlayCard.Opacity = 1;
        OverlaySlide.X = 0;
        OverlayCard.BeginAnimation(UIElement.OpacityProperty, Motion.Enabled ? Motion.Transition(startOpacity, 1) : null);
        OverlaySlide.BeginAnimation(TranslateTransform.XProperty, Motion.Enabled ? Motion.Transition(startX, 0, 160) : null);

        DetailTitleBox.Focus();
        DetailTitleBox.CaretIndex = DetailTitleBox.Text.Length;
    }

    void CloseDetail()
    {
        CommitDetailEdits();
        var closedId = _detailVm?.Id;
        DetailOverlay.Visibility = Visibility.Collapsed;
        _detailVm = null;
        UpdateDetailDrawerLayout();
        if (closedId is Guid id)
            FocusTaskItem(id);
    }

    void DueDatePicker_DatePicked() => CommitDue();

    void TimeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => CommitDue();

    void CommitDue()
    {
        if (_populatingDetail || _detailVm == null) return;
        DateTime? due = DueDatePicker.SelectedDate;
        if (due is DateTime dd)
        {
            int h = HourCombo.SelectedIndex >= 0 ? HourCombo.SelectedIndex : 9;
            int m = ReadMinuteCombo(MinCombo);
            due = DateTime.SpecifyKind(dd.Date.AddHours(h).AddMinutes(m), DateTimeKind.Unspecified);
        }
        else
        {
            _detailVm.Remind = false;
        }
        UpdateDetailRemindEnabled(due != null);
        _detailVm.DueAt = due;
    }

    /// <summary>分钟下拉默认 5 分钟一档。不是整档的截止时间单独加一项，避免打开详情或改小时时被四舍五入。</summary>
    static List<string> MinuteLabels(int minute)
    {
        var values = Enumerable.Range(0, 12).Select(i => i * 5).ToList();
        var exact = Math.Clamp(minute, 0, 59);
        if (!values.Contains(exact))
        {
            values.Add(exact);
            values.Sort();
        }
        return values.Select(v => $"{v:00}").ToList();
    }

    void SetMinuteCombo(ComboBox combo, int minute)
    {
        var labels = MinuteLabels(minute);
        combo.ItemsSource = labels;
        combo.SelectedItem = $"{Math.Clamp(minute, 0, 59):00}";
    }

    static int ReadMinuteCombo(ComboBox combo)
    {
        if (combo.SelectedItem is string label &&
            int.TryParse(label, out var minute) &&
            minute is >= 0 and <= 59)
            return minute;
        return combo.SelectedIndex >= 0 ? Math.Clamp(combo.SelectedIndex, 0, 11) * 5 : 0;
    }

    static void PopulateRemindAdvanceCombo(ComboBox combo, int currentMinutes)
    {
        if (combo == null) return;
        int target = Math.Max(0, currentMinutes);
        var values = TodoQuery.RemindAdvancePresets.ToList();
        if (!values.Contains(target))
        {
            values.Add(target);
            values.Sort();
        }
        combo.Items.Clear();
        int selIdx = 0;
        for (int i = 0; i < values.Count; i++)
        {
            int v = values[i];
            if (v == target) selIdx = i;
            combo.Items.Add(new ComboBoxItem { Content = TodoQuery.RemindAdvanceLabel(v), Tag = v });
        }
        combo.SelectedIndex = selIdx;
    }

    void DetailRemindAdvanceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_populatingDetail || !_combosReady || _detailVm == null) return;
        if (DetailRemindAdvanceCombo.SelectedItem is not ComboBoxItem { Tag: int mins }) return;
        _detailVm.RemindAdvanceMinutes = mins;
    }

    void UpdateDetailRemindEnabled(bool hasDue)
    {
        RemindToggle.IsEnabled = hasDue;
        RemindToggle.Opacity = hasDue ? 1.0 : 0.45;
        RemindTextTb.Opacity = hasDue ? 1.0 : 0.55;
        RemindHintTb.Opacity = hasDue ? 1.0 : 0.55;
        if (DetailRemindAdvanceCombo != null)
        {
            DetailRemindAdvanceCombo.IsEnabled = hasDue;
            DetailRemindAdvanceCombo.Opacity = hasDue ? 1.0 : 0.45;
        }
        var next = _detailVm?.Item.SnoozedUntil;
        DetailSnoozeInfo.Visibility = hasDue && next > DateTime.Now ? Visibility.Visible : Visibility.Collapsed;
        if (next != null) DetailSnoozeInfo.Text = Loc.F("Todo.SnoozedUntil", next.Value.ToString("g"));
        DetailSnoozePanel.Visibility = hasDue && _detailVm is { IsDone: false }
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    void DetailSnooze15m_Click(object sender, RoutedEventArgs e)
    {
        if (_detailVm is { } vm) SnoozeTaskBy(vm, DateTime.Now.AddMinutes(15));
    }

    void DetailSnooze1h_Click(object sender, RoutedEventArgs e)
    {
        if (_detailVm is { } vm) SnoozeTaskBy(vm, DateTime.Now.AddHours(1));
    }

    void DetailSnoozeTomorrow_Click(object sender, RoutedEventArgs e)
    {
        if (_detailVm is not { } vm) return;
        var time = vm.DueAt is DateTime cur ? cur.TimeOfDay : TimeSpan.FromHours(9);
        SnoozeTaskBy(vm, DateTime.Today.AddDays(1).Add(time));
    }

    void DetailP_Checked(object sender, RoutedEventArgs e)
    {
        if (_populatingDetail || _detailVm == null) return;
        _detailVm.Priority = CheckedPriority();
    }

    void DetailRecurrenceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_populatingDetail || !_combosReady || _detailVm == null) return;
        if (DetailRecurrenceCombo.SelectedItem is not ComboBoxItem { Tag: TodoRecurrence r }) return;
        _detailVm.Recurrence = r;
    }

    int CheckedPriority()
    {
        if (DetailP1.IsChecked == true) return 1;
        if (DetailP2.IsChecked == true) return 2;
        if (DetailP3.IsChecked == true) return 3;
        return 0;
    }

    void SetPriorityRadio(int p)
    {
        DetailP0.IsChecked = p == 0;
        DetailP1.IsChecked = p == 1;
        DetailP2.IsChecked = p == 2;
        DetailP3.IsChecked = p == 3;
    }

    void OverlaySubDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TodoViewModel sub }) return;
        // 详情浮层子任务 vs 创建卡子任务草稿，按归属分流
        if (_detailVm != null && _detailVm.Children.Contains(sub))
        {
            DeleteWithUndo([sub]);
            if (_detailVm != null)
                SubtasksLabelTb.Text = $"{Loc.Get("SubtasksLabel")} {_detailVm.Children.Count}";
        }
        else if (_newSubs.Contains(sub))
        {
            _newSubs.Remove(sub);
            UpdateNewSubsLabel();
        }
    }

    void AddSubtaskBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _detailVm == null) return;
        var text = AddSubtaskBox.Text.Trim();
        if (text.Length == 0) return;
        e.Handled = true;
        if (!CanAddChildUnder(_detailVm))
        {
            ShowTrayWarning(Loc.F("Todo.MaxDepthReachedFmt", MaxTodoDepth));
            return;
        }
        var child = _detailVm.AddChild(new TodoItem { Text = text });
        Attach(child);
        AddSubtaskBox.Clear();
        SubtasksLabelTb.Text = $"{Loc.Get("SubtasksLabel")} {_detailVm.Children.Count}";
        ApplyFilter();
        RescheduleReminderTimer();
        AddSubtaskBox.Focus();
    }

    void SetNotesPreview(bool on)
    {
        _notesPreviewOn = on;
        DetailNotesBox.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        NotesPreviewHost.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        PreviewBtn.Content = Loc.Get(on ? "Edit" : "Preview");
    }

    void InsertImageBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_detailVm != null)
            InsertImageFor(DetailNotesBox, _detailVm.Id);
    }

    void ImportMdBtn_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Filter = Loc.Get("FilterMd"),
            Title = Loc.Get("ImportMd"),
        };
        if (ofd.ShowDialog(this) != true) return;
        try
        {
            DetailNotesBox.Text = File.ReadAllText(ofd.FileName);
            DetailNotesBox.CaretIndex = DetailNotesBox.Text.Length;
            DetailNotesBox.Focus();
        }
        catch
        {
            ShowTrayWarning($"{Loc.Get("ImportFailed")} · {ofd.FileName}");
        }
    }

    void RenderDetailNotesPreview()
    {
        if (_detailVm == null) return;
        var todoId = _detailVm.Id;
        MarkdownLite.Render(
            NotesPreviewPanel,
            DetailNotesBox.Text,
            name => Attachments.GetPath(todoId, name),
            onTaskToggle: OnDetailNotesTaskToggled);
    }

    void OnDetailNotesTaskToggled(MdBlock block, bool isChecked)
    {
        if (_detailVm == null) return;
        if (!MarkdownLite.TryToggleTaskInTextBox(DetailNotesBox, block.StartLine, isChecked))
            return;
        DetailNotesBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (_notesPreviewOn)
            RenderDetailNotesPreview();
    }

    void PreviewBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_detailVm == null) return;
        if (!_notesPreviewOn)
        {
            DetailNotesBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            RenderDetailNotesPreview();
            SetNotesPreview(true);
        }
        else
            SetNotesPreview(false);
    }

    void OverlayMask_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (Environment.TickCount64 - _overlayShownAt < 400) return; // 防双击误关
        CloseDetail();
    }

    void DetailCloseBtn_Click(object sender, RoutedEventArgs e) => CloseDetail();

    void DetailDoneBtn_Click(object sender, RoutedEventArgs e) => CloseDetail();

    void DetailDeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_detailVm is { } vm)
        {
            CloseDetail();
            DeleteWithUndo([vm]);
        }
    }

    void ClearDueBtn_Click(object sender, RoutedEventArgs e)
    {
        DueDatePicker.Clear();
        DueDatePicker.FocusField();
    }
}
