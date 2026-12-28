using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TodoApp.Services;

internal static class Motion
{
    public static bool Enabled => Theme.Surface.Animations && !AppSettings.Current.LowPowerMode && SystemParameters.ClientAreaAnimation &&
                                  !SystemParameters.HighContrast && !SystemParameters.IsRemoteSession &&
                                  RenderCapability.Tier >= 0x10000;

    public static TimeSpan Duration(int ms) => TimeSpan.FromMilliseconds(Enabled ? Math.Clamp(ms, 120, 180) : 0);

    public static DoubleAnimation Transition(double from, double to, int ms = 150) =>
        new(from, to, Duration(ms))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

    public static void Pulse(UIElement element)
    {
        if (!Enabled || !element.IsVisible) return;
        var scale = new ScaleTransform();
        element.RenderTransformOrigin = new Point(.5, .5);
        element.RenderTransform = scale;
        var pulse = Transition(.82, 1, 170);
        pulse.EasingFunction = new BackEase { Amplitude = .75, EasingMode = EasingMode.EaseOut };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }

    internal static void Enter(UIElement target)
    {
        if (!target.IsVisible || !Enabled) return;
        target.BeginAnimation(UIElement.OpacityProperty, Transition(.78,1,135));
    }

    internal static void ListSelection(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox { IsVisible:true } list || !ReferenceEquals(e.OriginalSource,sender)
            || e.AddedItems.Count!=1 || !list.IsKeyboardFocusWithin && !list.IsMouseOver || !Enabled) return;
        if (list.ItemContainerGenerator.ContainerFromItem(e.AddedItems[0]) is ListBoxItem container &&
            container.Template?.FindName("RowIndicator",container) is FrameworkElement indicator)
            RevealSelection(indicator,true);
    }

    internal static void RevealSelection(FrameworkElement marker, bool vertical)
    {
        if (!Enabled) return;
        var scale = new ScaleTransform();
        marker.RenderTransformOrigin = new Point(.5,.5);
        marker.RenderTransform = scale;
        scale.BeginAnimation(vertical ? ScaleTransform.ScaleYProperty : ScaleTransform.ScaleXProperty,
            Transition(.25,1,140));
    }

    // Only inspect realized containers. Never force generation for off-screen items.
    internal static Action? CaptureRows(ListBox list)
    {
        if (!list.IsVisible || !Enabled || list.Items.Count == 0) return null;
        var positions = new Dictionary<Guid,double>();
        static Panel? FindPanel(DependencyObject node)
        {
            if (node is Panel { IsItemsHost:true } panel) return panel;
            for (int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                if (FindPanel(VisualTreeHelper.GetChild(node,i)) is { } found) return found;
            return null;
        }
        static Guid? Id(ListBoxItem item) => item.Content switch
        {
            TodoViewModel vm => vm.Id,
            TimelineRow row => row.Task.Id,
            _ => null
        };
        void Visit(Action<ListBoxItem,Guid,double> apply)
        {
            if (FindPanel(list) is not { } panel) return;
            int count = 0;
            foreach (UIElement element in panel.Children)
            {
                if (++count > 96) break;
                if (element is not ListBoxItem { IsVisible:true, IsArrangeValid:true } row || Id(row) is not Guid id) continue;
                double y = row.TranslatePoint(new Point(),list).Y;
                if (y > -row.ActualHeight && y < list.ActualHeight) apply(row,id,y);
            }
        }
        Visit((_,id,y) => positions[id]=y);
        if (positions.Count==0) return null;
        return () => list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!list.IsVisible || !Enabled) return;
            Visit((row,id,y) =>
            {
                if (!positions.TryGetValue(id,out double from) || Math.Abs(from-y)<1 || Math.Abs(from-y)>list.ActualHeight) return;
                if (row.RenderTransform is { } existing && existing != Transform.Identity && existing is not TranslateTransform) return;
                var shift = new TranslateTransform();
                row.RenderTransform=shift;
                shift.BeginAnimation(TranslateTransform.YProperty,Transition(Math.Clamp(from-y,-96,96),0,155));
            });
        });
    }
}
