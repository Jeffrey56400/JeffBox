using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class MetricTrendsTests
{
    [Fact]
    public void History_AgesOutByTimeAndPreservesSensorGapsWithoutGrowing()
    {
        var type=typeof(HardwareMonitorWindow).Assembly.GetType("TodoApp.Views.TrendHistory");
        Assert.NotNull(type);
        var history=Activator.CreateInstance(type)!;
        void Add(long ms,double? value) => history.Call("Append",ms,value,null);
        int Count() => (int)type.GetProperty("Count")!.GetValue(history)!;
        Add(0,30);
        Add(1500,double.NaN);
        Add(3000,12);
        Assert.Equal(3,Count());
        Assert.Null(history.Call("Value",1,false));
        Add(62000,90);
        Assert.Equal(2,Count());
        for(int i=1;i<=300;i++) Add(62000+i*500,10);
        Assert.InRange(Count(),120,121);
        Add(999999,20);
        Assert.Equal(1,Count());
    }

    [Fact]
    public void Overlay_UsesExistingSamplesOnlyWhenEnabledAndVisible()
    {
        using var sandbox = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var w=new HardwareMonitorWindow();
            try
            {
                var group=(StackPanel)w.FindName("HGroupCpu");
                int before=group.Children.Count;
                var method=typeof(HardwareMonitorWindow).GetMethod("SetTrends");
                Assert.NotNull(method);
                method.Invoke(w,[true]);
                w.Show();
                WpfStaHost.Pump();
                w.UpdateMetrics(23,45,67,78,55,33);
                Assert.Equal(before+1,group.Children.Count);
                var chart=group.Children[before];
                int Count()=> (int)chart.GetType().GetProperty("SampleCount")!.GetValue(chart)!;
                Assert.Equal(1,Count());
                w.Hide();
                w.UpdateMetrics(55,45,42,59,25,11);
                Assert.Equal(1,Count());
                method.Invoke(w,[false]);
                Assert.Equal(before,group.Children.Count);
            }
            finally {w.Close();}
        });
    }
}
