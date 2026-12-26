using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class MdToolView
{
    bool _reading;
    bool _readingRefreshQueued;
    bool _priorPreview;
    bool _priorSplit;
    bool? _priorOutline;

    void Reading_Click(object sender, RoutedEventArgs e) => ToggleReading();

    void ToggleReading()
    {
        if (_reading) { LeaveReading(); return; }
        if (IsFileActionBusy || _recoveringDraft) return;
        CloseMoreCommandsPopup();
        CloseFolderSearchPanelCore(restoreFocus: false);
        _priorPreview = _previewMode;
        _priorSplit = _splitWanted;
        _priorOutline = _outlineUserOpen;
        _reading = true;
        _outlineUserOpen = ActualWidth >= 550 && _outline.Count > 0;
        if (!_previewMode || _splitActive) EnterPreviewModeCore(false);
        else { UpdateOutlineControls(); UpdateReadingChrome(); }
        PreviewList.Focus();
    }

    void LeaveReading()
    {
        if (!_reading) return;
        _reading = false;
        _outlineUserOpen = _priorOutline;
        if (!_priorPreview && !_readOnly)
        {
            EnterEditModeCore(false);
            _splitWanted = _priorSplit;
            if (_splitWanted) UpdateSplitState();
        }
        else
        {
            UpdateOutlineControls();
            UpdateReadingChrome();
        }
    }

    void UpdateReadingChrome()
    {
        ApplyReadingAppearance(AppSettings.Current.Appearance);
        CommandBarBorder.Visibility = _reading ? Visibility.Collapsed : Visibility.Visible;
        ReadingBtn.Content = _reading ? "\uE73F" : "\uE736";
        var label = Loc.Get(_reading ? "Reader.Exit" : "Reader.Enter");
        ReadingBtn.ToolTip = label;
        AutomationProperties.SetName(ReadingBtn, label);
        ReaderChapters.Visibility = _reading ? Visibility.Visible : Visibility.Collapsed;
        ReadingTrack.Visibility = ReadingPercent.Visibility =
            _previewMode || _splitActive ? Visibility.Visible : Visibility.Collapsed;
        if (!_previewMode && !_splitActive) OutlineList.SelectedIndex = -1;
        QueueReadingPosition();
    }

    internal void ApplyReadingAppearance(AppearancePreferences preferences)
    {
        PreviewColumnMaxWidth = _reading ? preferences.ReadingWidth :
            _splitActive ? double.PositiveInfinity : SinglePanePreviewMaxWidth;
        PreviewList.Resources["ReaderGap"] = new Thickness(0,0,0,_reading ? preferences.ParagraphGap : 0);
        preferences.ApplyPaper(PreviewList,_reading);
        ReadingStyleButton.Visibility = _reading ? Visibility.Visible : Visibility.Collapsed;
    }

    void ReadingStyle_Click(object sender, RoutedEventArgs e) =>
        (Window.GetWindow(this) as MainWindow)?.ShowAppearance();

    void QueueReadingPosition()
    {
        if (_readingRefreshQueued || !(_previewMode || _splitActive) || _previewHost == null) return;
        _readingRefreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _readingRefreshQueued = false;
            if (!(_previewMode || _splitActive) || _previewHost == null) return;
            var height = _previewHost.ScrollableHeight;
            bool bottom = height > 0 && _previewHost.VerticalOffset >= height - 1;
            var ratio = height <= 0 || bottom ? 1d : Math.Clamp(_previewHost.VerticalOffset / height, 0, 1);
            ReadingFill.ScaleX = ratio;
            var percent = $"{(int)(ratio * 100)}%";
            if (ReadingPercent.Text != percent) ReadingPercent.Text = percent;
            if (OutlineList.Items.Count == 0) return;
            // Only inspect realized blocks. Heading indices stay sorted by their source line.
            int line = bottom ? int.MaxValue : _previewHost.VerticalOffset <= 0 ? 0 : GetPreviewTopSourceLine();
            int lo = 0, hi = Math.Min(OutlineList.Items.Count, _doc.Outline.Count);
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (_doc.Outline[mid].StartLine <= line) lo = mid + 1;
                else hi = mid;
            }
            if (OutlineList.SelectedIndex == lo - 1) return;
            OutlineList.SelectedIndex = lo - 1;
            if (OutlineList.SelectedItem != null && _reading && !OutlineList.IsMouseOver)
                OutlineList.ScrollIntoView(OutlineList.SelectedItem);
        });
    }

    void RelatedTasks_Click(object sender, RoutedEventArgs e)
    {
        if (_file == null || Window.GetWindow(this) is not MainWindow host) return;
        var menu = new ContextMenu { PlacementTarget = RelatedTasksBtn, Placement = PlacementMode.Bottom, MaxWidth = 420 };
        foreach (var row in host.LinkedTasks(_file))
        {
            Guid id = row.Id;
            var item = new MenuItem { Header = (row.IsDone ? "✓  " : "○  ") + row.Text, ToolTip = row.Breadcrumb };
            item.Click += (_, _) => host.OpenLinkedTask(id);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header = Loc.Get("Reader.NoLinks"), IsEnabled = false });
        RelatedTasksBtn.ContextMenu = menu;
        menu.IsOpen = true;
    }
}
