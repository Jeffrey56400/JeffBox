using System.Windows;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    DropWindow? _dropWindow;
    internal void OpenDrop(string[]? files=null)
    {
        if(Presenting||!CanCapture||!IsEnabled||ThemeDialog.IsOpen)return;
        if(_dropWindow==null)
        {
            var window=_dropWindow=new DropWindow(this);
            window.Closed+=(_,_)=>_dropWindow=null;
            window.Show();
        }
        if(files is {Length:>0})_dropWindow.AddFiles(files);
        if(_dropWindow.WindowState==WindowState.Minimized)_dropWindow.WindowState=WindowState.Normal;
        _dropWindow.Activate();
    }
    ToolboxWindow? _toolbox;
    StudioLog? _log;
    internal StudioLog Operations
    {
        get
        {
            if(_log!=null)return _log;
            var value=new StudioLog();
            if(_settings.Toolbox.KeepOperations)value.Load();
            return _log=value;
        }
    }
    internal AppSettings ToolSettings => _settings;

    void Toolbox_Click(object sender, RoutedEventArgs e) => OpenToolbox();

    internal void OpenToolbox(string? tool = null, ToolInput? input = null)
    {
        if (Presenting) { _presenter?.Activate(); return; }
        if(tool=="Drop"){ OpenDrop(input?.Files);return; }
        if (!CanCapture || !IsEnabled || ThemeDialog.IsOpen) return;
        try
        {
            if (_toolbox == null)
            {
                var window = _toolbox = new ToolboxWindow(this);
                window.Closed += (_, _) => _toolbox = null;
                window.Show();
            }
            bool hidden=!_toolbox.IsVisible;
            if(hidden)_toolbox.Show();
            if (_toolbox.WindowState == WindowState.Minimized) _toolbox.WindowState = WindowState.Normal;
            _toolbox.Activate();
            if (tool != null) _toolbox.Open(tool, input);
            else if(hidden)_toolbox.Open("Desk");
        }
        catch (Exception ex)
        {
            AppLog.Error("Tools.Open", ex);
            ShowTrayWarning(Loc.Get("Kit.Error"));
        }
    }

    internal bool ToolboxReadyToExit()
    {
        if (_toolbox?.HasPendingWork != true) return true;
        if (!Presenting){if(!_toolbox.IsVisible)_toolbox.Show();_toolbox.Activate();}
        _toolbox.Report(ToolFiles.T("请先保存修改或停止操作，再关闭工具箱。", "Save changes or stop work, then close the toolbox."), true);
        return false;
    }

    internal void CloseToolboxServices()
    {
        _dropWindow?.Close();
        _toolbox?.Close();
        StopUtilityTasks();
        StopDesktopTools();
    }

    partial void StopUtilityTasks();
    partial void StopDesktopTools();
}
