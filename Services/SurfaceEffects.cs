using System.Windows;
using System.Windows.Media.Effects;

namespace TodoApp.Services;

public static class SurfaceEffects
{
    static readonly DependencyProperty SavedShadow = DependencyProperty.RegisterAttached("SavedShadow",
        typeof(DropShadowEffect),typeof(SurfaceEffects));
    public static readonly DependencyProperty DisabledProperty = DependencyProperty.RegisterAttached("Disabled",
        typeof(bool),typeof(SurfaceEffects),new PropertyMetadata(false,PowerChanged));

    public static bool GetDisabled(DependencyObject obj) => (bool)obj.GetValue(DisabledProperty);
    public static void SetDisabled(DependencyObject obj,bool value) => obj.SetValue(DisabledProperty,value);

    static void PowerChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        if (element.IsInitialized) Update(element);
        else element.Initialized += OnInitialized;
    }

    static void OnInitialized(object? sender, EventArgs e)
    {
        if (sender is not FrameworkElement element) return;
        element.Initialized -= OnInitialized;
        Update(element);
    }

    static void Update(FrameworkElement element)
    {
        if (GetDisabled(element))
        {
            if (element.Effect is not DropShadowEffect shadow) return;
            element.SetValue(SavedShadow,shadow);
            element.Effect = null;
        }
        else if (element.GetValue(SavedShadow) is DropShadowEffect saved)
        {
            element.Effect = saved;
            element.ClearValue(SavedShadow);
        }
    }
}
