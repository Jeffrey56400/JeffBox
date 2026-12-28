using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TodoApp.Services;

namespace TodoApp.Views;

internal sealed class TrendHistory
{
    // 60 seconds at the fastest supported sampling period (500 ms), with room for jitter.
    const int Capacity = 128;
    readonly (long Time, double? Primary, double? Secondary)[] _points = new (long, double?, double?)[Capacity];
    int _first;
    public int Count { get; private set; }
    public void Clear() { _first = 0; Count = 0; }
    public long Time(int i) => _points[(_first + i) % Capacity].Time;
    public double? Value(int i, bool secondary) => secondary
        ? _points[(_first + i) % Capacity].Secondary : _points[(_first + i) % Capacity].Primary;

    internal (double Average,double Peak,int Samples)? Summary(long now,bool secondary)
    {
        double mean=0,peak=0;
        int samples=0;
        for(int i=0;i<Count;i++)
        {
            var age=now-Time(i);
            if(age is <0 or >60_000 || Value(i,secondary) is not double value)continue;
            mean+=(value-mean)/++samples;
            peak=Math.Max(peak,value);
        }
        return samples==0?null:(mean,peak,samples);
    }

    public void Append(long ms, double? primary, double? secondary)
    {
        static double? Valid(double? v) => v is >= 0 && double.IsFinite(v.Value) ? v : null;
        if (Count > 0 && ms < Time(Count - 1)) Clear();
        while (Count > 0 && (ms - Time(0) > 60_000 || Count == Capacity))
        {
            _first = (_first + 1) % Capacity;
            Count--;
        }
        _points[(_first + Count++) % Capacity] = (ms, Valid(primary), Valid(secondary));
    }
}

internal sealed class MetricTrend(int metric) : FrameworkElement
{
    readonly TrendHistory _history = new();
    public int SampleCount => _history.Count;
    public void Clear() { _history.Clear(); InvalidateVisual(); }
    internal IEnumerable<string> Describe(long now)
    {
        string Name(bool secondary) => metric switch
        {
            0 => secondary ? ToolUi.L("CPU 温度","CPU temperature") : "CPU",
            1 => secondary ? ToolUi.L("GPU 温度","GPU temperature") : "GPU",
            2 => ToolUi.L("内存","RAM"),
            3 => ToolUi.L("显存","VRAM"),
            4 => secondary ? ToolUi.L("上传","Upload") : ToolUi.L("下载","Download"),
            _ => ToolUi.L("磁盘","Disk")
        };
        for(int series=0;series<2;series++)
        {
            bool secondary=series!=0;
            if (_history.Summary(now,secondary) is not {} stats)continue;
            string Value(double value) => metric==4 ? ToolFiles.Size((long)Math.Round(value))+"/s" :
                value.ToString("0.#")+(secondary?" °C":"%");
            yield return Name(secondary)+"    "+Value(stats.Average)+"   /   "+Value(stats.Peak)+"    ·    "+stats.Samples;
        }
    }
    public void Append(long ms, double? primary, double? secondary)
    {
        _history.Append(ms, primary, secondary);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (SampleCount == 0 || !IsVisible) return;
        var latest = _history.Time(SampleCount - 1);
        double width = Math.Max(1, ActualWidth - 4), height = Math.Max(1, ActualHeight - 4);
        double maximum = 100;
        if (metric == 4)
        {
            maximum = 1;
            for (int i = 0; i < SampleCount; i++)
                maximum = Math.Max(maximum, Math.Max(_history.Value(i, false) ?? 0, _history.Value(i, true) ?? 0));
        }
        void Draw(bool secondary, Brush brush)
        {
            var path = new StreamGeometry();
            Point? last = null, peak=null;
            double peakValue=double.NegativeInfinity;
            bool gap = true;
            using (var g = path.Open())
            {
                for (int i = 0; i < SampleCount; i++)
                {
                    if (_history.Value(i, secondary) is not double v) { gap = true; continue; }
                    var point = new Point(2 + width * (1 - (latest - _history.Time(i)) / 60_000d),
                        2 + height * (1 - Math.Min(1, v / maximum)));
                    if (gap || _history.Time(i) - _history.Time(i - 1) > 12_000)
                        g.BeginFigure(point, false, false);
                    else g.LineTo(point, true, false);
                    gap = false;
                    last = point;
                    if(v>peakValue){peak=point;peakValue=v;}
                }
            }
            if (last == null) return;
            path.Freeze();
            var line = new Pen(brush, 1.35) { LineJoin = PenLineJoin.Round };
            if (secondary) line.DashStyle = DashStyles.Dash;
            dc.DrawGeometry(null, line, path);
            if(!secondary && SampleCount>4 && peak is {} top && top.X+5<last.Value.X && top.Y+3<last.Value.Y)
                dc.DrawEllipse(null,line,top,1.65,1.65);
            if (!gap) dc.DrawEllipse(brush, null, last.Value, 1.65, 1.65);
        }

        Draw(false, Theme.Brush("Accent"));
        if (metric is 0 or 1 or 4)
            Draw(true, Theme.Brush(metric == 4 ? "Success" : "Danger"));
    }
}

public partial class HardwareMonitorWindow
{
    MetricTrend[]? _trends;

    internal string TrendSnapshot()
    {
        if(_trends==null || !IsVisible)return "";
        long now=Environment.TickCount64;
        return string.Join(Environment.NewLine,_trends.Where(t=>t.IsVisible).SelectMany(t=>t.Describe(now)));
    }

    public void SetTrends(bool enabled)
    {
        if (_isClosed || enabled == (_trends != null)) return;
        if (enabled)
        {
            _trends = Enumerable.Range(0, 6).Select(i => new MetricTrend(i) { IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Center }).ToArray();
            VerticalPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }
        else
        {
            foreach (var chart in _trends!)
                if (chart.Parent is Panel panel) panel.Children.Remove(chart);
            _trends = null;
            VerticalPanel.ColumnDefinitions.RemoveAt(VerticalPanel.ColumnDefinitions.Count - 1);
        }
        ApplyMetricVisibility();
        if (IsVisible) RefreshLayoutAndReposition(reEnumerateMonitors: false);
    }

    void LayoutTrends(bool[] groups)
    {
        if (_trends == null) return;
        StackPanel[] panels = [HGroupCpu, HGroupGpu, HGroupRam, HGroupVram, HGroupNet, HGroupDisk];
        for (int i = 0; i < panels.Length; i++)
        {
            var chart = _trends[i];
            Panel target = _verticalLayout ? VerticalPanel : panels[i];
            if (chart.Parent != target)
            {
                if (chart.Parent is Panel old) old.Children.Remove(chart);
                Grid.SetColumn(chart, 3);
                Grid.SetRow(chart, i);
                target.Children.Add(chart);
            }
            chart.Width = Math.Clamp(4 * _fontSize, 40, 72);
            chart.Height = Math.Clamp(1.55 * _fontSize, 16, 32);
            chart.Margin = new Thickness(5, 0, 0, 0);
            chart.Visibility = groups[i] ? Visibility.Visible : Visibility.Collapsed;
            if (!groups[i]) chart.Clear();
        }
    }

    void RecordTrends()
    {
        if (_trends == null || !IsVisible) return;
        long now = Environment.TickCount64;
        if (_showCpu) _trends[0].Append(now, _cpuUsage, _cpuTemp);
        if (_showGpu) _trends[1].Append(now, _gpuUsage, _gpuTemp);
        if (_showRam) _trends[2].Append(now, _ramUsage, null);
        if (_showVram) _trends[3].Append(now, _vramUsage, null);
        if (_showNet) _trends[4].Append(now, _netDownBytesPerSec, _netUpBytesPerSec);
        if (_showDisk) _trends[5].Append(now, _diskUsage, null);
    }
}
