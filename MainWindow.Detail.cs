using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TodoApp.Models;
using TodoApp.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using DataObject = System.Windows.DataObject;

namespace TodoApp;

public partial class MainWindow
{
    // 详情浮层（实时编辑）
    TodoViewModel? _detailVm;
    bool _populatingDetail;
    bool _notesPreviewOn;
    long _overlayShownAt;      // 防双击误关浮层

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
        if (DetailOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            CloseDetail();
            e.Handled = true;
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
        PriorityLabelTb.Text = Loc.Get("PriorityLabel");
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

    void RefreshDetailOnLanguageChanged()
    {
        // 预览开着时切语言：用新语言重渲染
        if (_detailVm != null)
        {
            DetailMetaText.Text = Loc.F("CreatedAtFmt", _detailVm.CreatedText);
            SubtasksLabelTb.Text = $"{Loc.Get("SubtasksLabel")} {_detailVm.Children.Count}";
            BreadcrumbTb.Text = _detailVm.Parent == null ? "" : Loc.F("BreadcrumbFmt", _detailVm.Breadcrumb);
            if (_notesPreviewOn)
            {
                MarkdownLite.Render(NotesPreviewPanel, _detailVm.Details, name => Attachments.GetPath(_detailVm.Id, name));
            }
        }
    }

    // ---------- 详情浮层（实时编辑，任意层级） ----------

    void OpenDetail(TodoViewModel vm)
    {
        _detailVm = vm;
        _populatingDetail = true;

        DetailOverlay.DataContext = vm;
        BreadcrumbTb.Text = vm.Parent == null ? "" : Loc.F("BreadcrumbFmt", vm.Breadcrumb);
        BreadcrumbTb.Visibility = vm.Parent == null ? Visibility.Collapsed : Visibility.Visible;

        DueDatePicker.SelectedDate = vm.DueAt?.Date;
        HourCombo.SelectedIndex = vm.DueAt?.Hour ?? 9;
        MinCombo.SelectedIndex = vm.DueAt is { } d ? Math.Clamp((int)Math.Round(d.Minute / 5.0), 0, 11) : 0;
        SetPriorityRadio(vm.Priority);

        OverlaySubList.ItemsSource = vm.Children;
        SubtasksLabelTb.Text = $"{Loc.Get("SubtasksLabel")} {vm.Children.Count}";
        AddSubtaskBox.Clear();

        DetailMetaText.Text = Loc.F("CreatedAtFmt", vm.CreatedText);
        SetNotesPreview(false);
        _populatingDetail = false;

        DetailOverlay.Visibility = Visibility.Visible;
        _overlayShownAt = Environment.TickCount64;
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180));
        var scale = new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        OverlayMask.BeginAnimation(UIElement.OpacityProperty, fade);
        OverlayCard.BeginAnimation(UIElement.OpacityProperty, fade);
        OverlayScale.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
        OverlayScale.BeginAnimation(ScaleTransform.ScaleYProperty, scale);

        DetailTitleBox.Focus();
        DetailTitleBox.CaretIndex = DetailTitleBox.Text.Length;
    }

    void CloseDetail()
    {
        // 标题/详情是 LostFocus 触发更新：Esc、遮罩、✕ 都不会转移焦点，
        // 必须在这里强制写回数据源，否则最后一段编辑会丢
        DetailTitleBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        DetailNotesBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        Save();
        DetailOverlay.Visibility = Visibility.Collapsed;
        _detailVm = null;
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
            int m = MinCombo.SelectedIndex >= 0 ? MinCombo.SelectedIndex * 5 : 0;
            due = dd.Date.AddHours(h).AddMinutes(m);
        }
        _detailVm.DueAt = due;
    }

    void DetailP_Checked(object sender, RoutedEventArgs e)
    {
        if (_populatingDetail || _detailVm == null) return;
        _detailVm.Priority = CheckedPriority();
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
            RemoveVm(sub);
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
        var child = _detailVm.AddChild(new TodoItem { Text = text });
        Attach(child);
        Save();
        AddSubtaskBox.Clear();
        SubtasksLabelTb.Text = $"{Loc.Get("SubtasksLabel")} {_detailVm.Children.Count}";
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
            _tray?.ShowBalloonTip(2500, Loc.Get("ImportFailed"), ofd.FileName,
                System.Windows.Forms.ToolTipIcon.Warning);
        }
    }

    void PreviewBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_detailVm == null) return;
        if (!_notesPreviewOn)
        {
            DetailNotesBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            MarkdownLite.Render(NotesPreviewPanel, DetailNotesBox.Text, name => Attachments.GetPath(_detailVm.Id, name));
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
            RemoveVm(vm);
        }
    }

    void ClearDueBtn_Click(object sender, RoutedEventArgs e)
    {
        DueDatePicker.SelectedDate = null;
        DueDatePicker.FocusField();
    }
}
