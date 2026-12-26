using System.Windows;
using System.Windows.Media;
using TodoApp.Services;

namespace TodoApp.Views;

// A single drawing surface, with no per-frame work when idle.
public sealed class ProgressDial : FrameworkElement
{
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(
        nameof(Fraction), typeof(double), typeof(ProgressDial),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Fraction
    {
        get => (double)GetValue(FractionProperty);
        set
        {
            value = Math.Clamp(value, 0, 1);
            double prior = Fraction;
            if (prior == value && (double)GetAnimationBaseValue(FractionProperty) == value) return;
            SetValue(FractionProperty, value);
            BeginAnimation(FractionProperty, IsVisible && Motion.Enabled ? Motion.Transition(prior, value, 175) : null);
        }
    }

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(ProgressDial),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? Stroke { get => (Brush?)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        if (Stroke == null) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        double radius = Math.Min(center.X, center.Y) - 3;
        if (radius <= 0) return;
        var pen = new Pen(Stroke, 3.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.PushOpacity(.15);
        dc.DrawEllipse(null, pen, center, radius, radius);
        dc.Pop();
        var fraction = Fraction;
        if (fraction <= 0) return;
        if (fraction >= 1) { dc.DrawEllipse(null, pen, center, radius, radius); return; }
        var arc = new StreamGeometry();
        double theta = fraction * 2 * Math.PI;
        using (var g = arc.Open())
        {
            g.BeginFigure(new Point(center.X, center.Y - radius), false, false);
            g.ArcTo(new Point(center.X + Math.Sin(theta) * radius, center.Y - Math.Cos(theta) * radius),
                new Size(radius, radius), 0, fraction > .5, SweepDirection.Clockwise, true, false);
        }
        arc.Freeze();
        dc.DrawGeometry(null, pen, arc);
    }
}
