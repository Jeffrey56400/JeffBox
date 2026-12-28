using System.IO;
using System.Windows;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class LaunchToolView
{
    internal LauncherData Data => _data;

    internal bool AddRecoveredGroup(LaunchCategory group, List<LaunchWorkspace> plans)
    {
        if (LauncherStorage.LastLoadFailed || LauncherStorage.SuppressSaveForRestore || _savingEdit || _modalOpBusy)
            return false;
        _data.Categories.Add(group);
        _data.Workspaces.AddRange(plans);
        SaveData();
        if (!LauncherStorage.TryFlush().Success)
        {
            _data.Categories.Remove(group);
            foreach (var plan in plans) _data.Workspaces.Remove(plan);
            SaveData();
            return false;
        }
        _cats.Add(new CatVm { Cat = group });
        SyncSidebar();
        if (MixedItems || IsSearching) RenderTiles();
        else UpdateDock();
        return true;
    }

    internal IEnumerable<TileVm> AllShortcuts() =>
        _data.Categories.SelectMany(c => c.Items.Select(i => new TileVm { Category = c, Item = i }));

    internal async Task<bool> StartByIdAsync(string id, CancellationToken ct)
    {
        var matches = AllShortcuts().Where(t => t.Item.Id == id).Take(2).ToArray();
        if (matches.Length != 1) return false;
        var item = matches[0];
        var target = item.Item.Path;
        var work = item.Item.WorkingDir;
        var valid = await Task.Run(() =>
        {
            if (LauncherTarget.Classify(target, out _, out _) is LaunchTargetKind.Empty or LaunchTargetKind.Invalid)
                return false;
            return string.IsNullOrWhiteSpace(work) ||
                Directory.Exists(Environment.ExpandEnvironmentVariables(LauncherTarget.UnwrapOuterQuotes(work)));
        }, ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
        ct.ThrowIfCancellationRequested();
        if (!valid || !item.Category.Items.Contains(item.Item)) return false;
        return await StartTileAsync(item, keepOpen: true, runAsAdmin: false, silent: true);
    }

    internal void ShowWorkspaces(string? selectedId = null)
    {
        var owner = Window.GetWindow(this);
        if (owner?.IsEnabled != true || ThemeDialog.IsOpen || _modalOpBusy) return;
        _modalOpBusy = true;
        WorkspaceWindow? window = null;
        try
        {
            window = new WorkspaceWindow(this, selectedId) { Owner = owner };
            window.ShowDialog();
        }
        finally
        {
            _modalOpBusy = false;
            RefreshLaunchHistory();
        }
        RefreshProject();
        if (owner is MainWindow host && window?.ProjectRequest is { } request)
            _ = host.OpenProjectAsync(request.Plan, request.Target);
    }

    internal bool TrySaveWorkspaces(List<LaunchWorkspace> replacement)
    {
        if (LauncherStorage.LastLoadFailed || LauncherStorage.SuppressSaveForRestore) return false;
        var previous=_data.Workspaces;
        _data.Workspaces=replacement;
        SaveData();
        if (LauncherStorage.TryFlush().Success) return true;
        _data.Workspaces=previous;
        SaveData();
        return false;
    }

    void WorkspacesBtn_Click(object sender, RoutedEventArgs e) => ShowWorkspaces();
}
