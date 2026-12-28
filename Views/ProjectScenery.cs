using System.Windows;
using System.Windows.Media;

namespace TodoApp.Views;

// A handful of cached paths, only redrawn on size or theme changes.
public sealed class ProjectScenery : FrameworkElement
{
    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(nameof(Ink), typeof(Brush),
        typeof(ProjectScenery), new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush Ink { get => (Brush)GetValue(InkProperty); set => SetValue(InkProperty, value); }

    static Geometry Ridge(string path)
    {
        var value = Geometry.Parse(path);
        value.Freeze();
        return value;
    }
    static readonly Geometry Far = Ridge("M0,98 L68,69 87,74 147,42 169,50 185,46 232,67 259,58 302,78 343,49 358,53 431,18 469,40 515,22 560,30 560,110 0,110Z");
    static readonly Geometry Mid = Ridge("M0,108 L76,84 120,88 212,58 260,72 316,89 391,52 418,63 481,47 520,48 560,35 560,110 0,110Z");
    static readonly Geometry Near = Ridge("M0,110 Q110,86 198,92 T343,85 L390,84 459,76 478,79 560,50 560,110Z");
    static readonly Geometry Front = Ridge("M100,110 Q212,94 300,101 T437,94 Q504,97 560,75 L560,110Z");

    protected override void OnRender(DrawingContext dc)
    {
        if (RenderSize.Width < 1 || RenderSize.Height < 1 || SystemParameters.HighContrast) return;
        var brush = Ink;
        dc.PushClip(new RectangleGeometry(new Rect(-18, 0, RenderSize.Width + 18, RenderSize.Height), 10, 10));
        var x = RenderSize.Width * (RenderSize.Width < 340 ? .36 : .47);
        double r = Math.Min(RenderSize.Height * .19, RenderSize.Width * .065);
        var center = new Point(x, RenderSize.Height * .40);
        dc.PushOpacity(.13);
        dc.DrawEllipse(brush, null, center, r * 2.2, r * 2.2);
        dc.Pop();
        dc.PushOpacity(.24);
        dc.DrawEllipse(brush, null, center, r * 1.5, r * 1.5);
        dc.Pop();
        dc.DrawEllipse(Brushes.PeachPuff, null, center, r, r);
        dc.PushTransform(new ScaleTransform(RenderSize.Width / 560, RenderSize.Height / 110));
        void Draw(Geometry path, double alpha)
        {
            dc.PushOpacity(alpha);
            dc.DrawGeometry(brush, null, path);
            dc.Pop();
        }
        Draw(Far, .17);
        Draw(Mid, .28);
        Draw(Near, .45);
        Draw(Front, .46);
        dc.Pop();
        var pen = new Pen(brush, 1.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.PushOpacity(.8);
        if (RenderSize.Width > 275)
            for (int i = 0; i < 2; i++)
            {
                var origin = new Point(x - 80 + i * 19, RenderSize.Height * .27 + i * 10);
                dc.DrawLine(pen, origin, new Point(origin.X + 6, origin.Y + 2));
                dc.DrawLine(pen, new Point(origin.X + 6, origin.Y + 2), new Point(origin.X + 12, origin.Y - 2));
            }
        dc.Pop();
        dc.Pop();
    }
}
