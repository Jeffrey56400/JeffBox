using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using TodoApp.Services;

namespace TodoApp.Views;

internal readonly record struct FocusDisplay(string Title, string Meta, string Time, string Glyph,
    string Hint, bool CanFinish, bool CanUndo, bool Active, double Fraction);

public partial class FocusBar : Window
{
    readonly MainWindow _main;
    internal bool Dismissing { get; set; }

    internal FocusBar(MainWindow main)
    {
        _main = main;
        InitializeComponent();
        Topmost = AppSettings.Current.FocusBarPinned;
        RefreshPin();
        WindowStartupLocation = WindowStartupLocation.Manual;
        var work = SystemParameters.WorkArea;
        Left = main.IsVisible ? main.Left + (main.ActualWidth - Width) / 2 : work.Left + (work.Width - Width) / 2;
        Top = main.IsVisible ? main.Top + 40 : work.Top + 40;
        if (!double.IsFinite(Left) || !double.IsFinite(Top) ||
            !new Rect(Left, Top, Width, Height).IntersectsWith(new Rect(SystemParameters.VirtualScreenLeft,
                SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight)))
        {
            Left = work.Left + (work.Width - Width) / 2;
            Top = work.Top + 40;
        }
    }

    internal void Refresh(FocusDisplay model)
    {
        TaskTitle.Text = model.Title;
        Meta.Text = model.Meta;
        Remaining.Text = model.Time;
        TimerGlyph.Text = model.Glyph;
        TimerBtn.ToolTip = model.Hint;
        AutomationProperties.SetName(TimerBtn, model.Hint);
        UndoBtn.Visibility = model.CanUndo ? Visibility.Visible : Visibility.Collapsed;
        DoneBtn.Visibility = model.CanFinish ? Visibility.Visible : Visibility.Collapsed;
        StopBtn.Visibility = model.Active ? Visibility.Visible : Visibility.Collapsed;
        var from = Fill.ScaleX;
        Fill.ScaleX = model.Fraction;
        if (IsVisible && Motion.Enabled && Math.Abs(from - model.Fraction) >= .01)
            Fill.BeginAnimation(ScaleTransform.ScaleXProperty, Motion.Transition(from, model.Fraction));
    }

    void RefreshPin()
    {
        PinGlyph.Text = Topmost ? "\uE77A" : "\uE718";
        PinGlyph.SetResourceReference(ForegroundProperty, Topmost ? "Accent" : "TextSub");
    }

    void Pin_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        RefreshPin();
        AppSettings.Current.FocusBarPinned = Topmost;
        AppSettings.Current.Save();
    }

    void MoveBar(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) _main.ShowFromTray();
        else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    void Window_Key(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; _main.ShowFromTray(); }
    }

    void Complete(object sender, RoutedEventArgs e) => _main.CompleteFocus();
    void Undo(object sender, RoutedEventArgs e) => _main.UndoFocus();
    void Clock(object sender, RoutedEventArgs e) => _main.ToggleFocusTimer();
    void Stop(object sender, RoutedEventArgs e) => _main.StopFocusTimer();
    void Expand(object sender, RoutedEventArgs e) => _main.ShowFromTray();
}
