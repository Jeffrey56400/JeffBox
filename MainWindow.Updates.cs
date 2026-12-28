using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    DispatcherTimer? _updateTimer;
    CancellationTokenSource? _updateOperation;
    bool _manualUpdate;
    UpdateCheckResult? _deferredUpdate;
    UpdateDiagnostics _routes = new();
    bool _readingFeed;
    CancellationTokenSource? _probing;
    RouteReport? _lastProbe;
    DateTime _probeTime;
    string? _probeMessage;

    string ProbeText() => _lastProbe == null ? "" : $"JeffBox {AppVersion}  ·  {_probeTime:g}" +
        Environment.NewLine + _lastProbe;

    void RenderProbe()
    {
        TestRoutes.Content=Loc.Get(_probing==null ? "P.Health" : "Update.Cancel");
        ProbeResult.Text=_probeMessage==null ? ProbeText() : Loc.Get(_probeMessage);
        ProbeResult.Visibility=ProbeResult.Text.Length==0 ? Visibility.Collapsed : Visibility.Visible;
        CopyProbe.Visibility=_lastProbe==null ? Visibility.Collapsed : Visibility.Visible;
        ProbeCopyState.Text="";
    }

    void CopyProbe_Click(object sender,RoutedEventArgs e)
    {
        if (_lastProbe==null || _probing!=null) return;
        try
        {
            AppClipboard.SetText(ProbeText());
            ProbeCopyState.Text=Loc.Get("Kit.Copy");
        }
        catch (Exception) { ProbeCopyState.Text=Loc.Get("P.HealthCopyBusy"); }
    }

    async void TestRoutes_Click(object sender,RoutedEventArgs e)
    {
        if (_probing!=null) { _probing.Cancel(); return; }
        if (_checkingUpdates || _lifecycleCts.IsCancellationRequested || _shutdown.IsClosingCommitted) return;
        using var op=_probing=CancellationTokenSource.CreateLinkedTokenSource(_lifecycleCts.Token);
        UpdateMirrorsToggle.IsEnabled=CheckUpdateBtn.IsEnabled=SampleDownload.IsEnabled=false;
        _lastProbe=null;
        _probeMessage="P.HealthBusy";
        RenderProbe();
        try
        {
            var report=await UpdateChecker.ProbeRoutesAsync(_settings.UseUpdateMirrors, SampleDownload.IsChecked==true,op.Token);
            op.Token.ThrowIfCancellationRequested();
            _lastProbe=report;
            _probeTime=DateTime.Now;
            _probeMessage=null;
        }
        catch(OperationCanceledException){ _probeMessage="Update.Cancelled"; }
        catch(Exception) { _probeMessage="Route.Network"; }
        finally
        {
            _probing=null;
            RenderProbe();
            ProbeResult.ScrollToHome();
            UpdateMirrorsToggle.IsEnabled=CheckUpdateBtn.IsEnabled=SampleDownload.IsEnabled=true;
        }
    }

    void RouteDetails_Expanded(object sender, RoutedEventArgs e) => RenderRoutes();

    void RenderRoutes()
    {
        if (_readingFeed && !_lifecycleCts.IsCancellationRequested &&
            _routes.Snapshot().Any(r => r.Stage == RouteStage.Alternate))
            UpdateStatusText.Text = Loc.Get("Route.CrossCheck");
        if (RouteDetails?.IsExpanded != true || RouteSummary == null || _lifecycleCts.IsCancellationRequested) return;
        string report = _routes.ToString();
        RouteSummary.Text = report.Length == 0 ? Loc.Get("Route.Empty") : report;
        RouteSummary.ScrollToEnd();
    }

    void ReportRoute()
    {
        if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(RenderRoutes, DispatcherPriority.Background);
    }

    internal static bool UpdateCheckDue(DateTime? lastUtc, DateTime nowUtc) =>
        lastUtc == null || lastUtc > nowUtc || nowUtc - lastUtc >= TimeSpan.FromDays(1);

    void ConfigureUpdateChecks()
    {
        _updateTimer?.Stop();
        if (!_settings.AutoCheckUpdates || AppPaths.IsSandbox || App.SkipStartupForTests ||
            AppSettings.LastLoadFailed || _lifecycleCts.IsCancellationRequested) return;
        if (_updateTimer == null)
        {
            _updateTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            _updateTimer.Tick += async (_, _) =>
            {
                _updateTimer.Interval = TimeSpan.FromHours(1);
                if (UpdateCheckDue(_settings.LastUpdateCheckUtc, DateTime.UtcNow) && !_checkingUpdates &&
                    !ThemeDialog.IsOpen && IsEnabled)
                    await RunUpdateAsync(false);
            };
            Activated += (_, _) => TryPresentDeferredUpdate();
        }
        _updateTimer.Interval = TimeSpan.FromSeconds(25);
        _updateTimer.Start();
    }

    async void TryPresentDeferredUpdate()
    {
        if (_deferredUpdate == null || _checkingUpdates || !IsEnabled || ThemeDialog.IsOpen ||
            !_settings.AutoCheckUpdates || _shutdown.IsClosingCommitted) return;
        await RunUpdateAsync(false, _deferredUpdate);
    }

    void UpdatePolicy_Click(object sender, RoutedEventArgs e)
    {
        _settings.AutoCheckUpdates = AutoUpdateToggle.IsChecked == true;
        _settings.UseUpdateMirrors = UpdateMirrorsToggle.IsChecked == true;
        if (!_settings.AutoCheckUpdates)
        {
            _deferredUpdate = null;
            if (!_manualUpdate) _updateOperation?.Cancel();
        }
        _settings.Save();
        ConfigureUpdateChecks();
    }

    async void CheckUpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_checkingUpdates) { _updateOperation?.Cancel(); return; }
        await RunUpdateAsync(true);
    }

    async Task RunUpdateAsync(bool manual, UpdateCheckResult? deferred = null)
    {
        if (_checkingUpdates || _probing!=null || _shutdown.IsClosingCommitted || _lifecycleCts.IsCancellationRequested) return;
        _manualUpdate = manual;
        if (deferred == null) _routes = new UpdateDiagnostics();
        _routes.Changed += ReportRoute;
        RenderRoutes();
        _checkingUpdates = true;
        _deferredUpdate = null;
        using var op = _updateOperation = CancellationTokenSource.CreateLinkedTokenSource(_lifecycleCts.Token);
        var ct = op.Token;
        bool mirrors = _settings.UseUpdateMirrors;
        CheckUpdateBtn.Content = Loc.Get("Update.Cancel");
        UpdateMirrorsToggle.IsEnabled = false;
        TestRoutes.IsEnabled = false;
        UpdateStatusText.Text = Loc.Get("Update.Reading");
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateProgress.IsIndeterminate = true;
        try
        {
            UpdateCheckResult result;
            _readingFeed = deferred == null;
            try
            {
                result = deferred ?? await UpdateChecker.CheckLatestAsync(AppVersion, ct, useMirrors: mirrors, diagnostics: _routes);
            }
            finally { _readingFeed = false; }
            ct.ThrowIfCancellationRequested();
            UpdateProgress.Visibility = Visibility.Collapsed;
            if (result.Status == UpdateStatus.Failed)
            {
                _routes.Record(RouteStage.Failed);
                UpdateStatusText.Text = DescribeUpdateFailure(result.ErrorMessage);
                if (manual && await ThemeDialog.ConfirmAsync(UpdateStatusText.Text, Loc.Get("Update.OpenWeb")))
                    OpenRelease(UpdateChecker.ReleasesPageUrl);
                return;
            }
            if (deferred == null && _settings.AutoCheckUpdates)
            {
                _settings.LastUpdateCheckUtc = DateTime.UtcNow;
                _settings.Save();
            }
            UpdateStatusText.Text = Loc.F("Update.Checked", result.Source ?? "GitHub", result.LatestVersion ?? "");
            if (result.Status == UpdateStatus.UpToDate)
            {
                if (manual) await ThemeDialog.AlertAsync(Loc.Get("Shell.UpdateTitle"),
                    Loc.F("Shell.UpdateUpToDateFmt", result.CurrentVersion));
                return;
            }

            var message = Loc.F("Update.Available", result.LatestVersion!, result.CurrentVersion);
            if (!manual && (!IsActive || !IsVisible || WindowState == WindowState.Minimized ||
                           !IsEnabled || ThemeDialog.IsOpen))
            {
                _deferredUpdate = result;
                ShowTrayInfo("JeffBox", message, ShowFromTray);
                return;
            }

            int choice = await ThemeDialog.ChooseAsync(message,
                [Loc.Get("Update.Get"), Loc.Get("Update.OpenWeb")]);
            ct.ThrowIfCancellationRequested();
            if (choice == 1) OpenRelease(result.ReleaseUrl!);
            if (choice != 0) return;
            ShowSettings();
            ScrollToSettingsSection(SettingsSecData, SettingsNavDataBtn);
            SettingsScrollViewer.ScrollToBottom();
            var name = UpdateInstaller.AssetName(result.LatestVersion!);
            UpdateProgress.Visibility = Visibility.Visible;
            var reporter = new Progress<DownloadProgress>(p =>
            {
                if (op != _updateOperation || ct.IsCancellationRequested || !UpdateProgress.IsVisible) return;
                UpdateProgress.IsIndeterminate = p.Total <= 0;
                if (p.Total > 0) UpdateProgress.Value = 100.0 * p.Bytes / p.Total;
                UpdateStatusText.Text = Loc.F("Update.DownloadProgress", p.Host, p.Attempt,
                    (p.Bytes / 1048576d).ToString("0.0"));
            });
            VerifiedUpdate verified;
            try
            {
                verified = await UpdateChecker.DownloadAsync(result, name, Path.Combine(Path.GetTempPath(),
                    "JeffBoxUpdates"), mirrors, reporter, ct, diagnostics: _routes);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _routes.Record(RouteStage.Failed, failure: ex);
                AppLog.Warn("Update", "Download failed", ex);
                UpdateProgress.Visibility = Visibility.Collapsed;
                UpdateStatusText.Text = Loc.Get("Update.Failed");
                if (await ThemeDialog.ConfirmAsync(UpdateStatusText.Text, Loc.Get("Update.OpenWeb")))
                    OpenRelease(result.ReleaseUrl!);
                return;
            }
            ct.ThrowIfCancellationRequested();
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateStatusText.Text = Loc.F("Update.Done", verified.Path);
            bool apply = UpdateInstaller.CanReplace && !AppPaths.IsSandbox;
            string action = Loc.Get(UpdateInstaller.Installed ? "Update.Setup" : "Update.Install");
            int next = await ThemeDialog.ChooseAsync(apply ? Loc.F("Update.File", name, verified.Host) :
                Loc.Get("Update.NotEnabled"), apply ? [action, Loc.Get("Update.ShowFolder")] : [Loc.Get("Update.ShowFolder")]);
            ct.ThrowIfCancellationRequested();
            if (next < 0) return;
            if (!apply || next == 1)
            {
                Process.Start(new ProcessStartInfo(Path.GetDirectoryName(verified.Path)!) { UseShellExecute = true });
                return;
            }
            await InstallVerifiedAsync(verified);
        }
        catch (OperationCanceledException)
        {
            _routes.Record(RouteStage.Cancelled);
            UpdateStatusText.Text = Loc.Get("Update.Cancelled");
        }
        catch (Exception ex)
        {
            AppLog.Error("MainWindow.CheckUpdate", ex);
            _routes.Record(RouteStage.Failed, failure: ex);
            if (!ct.IsCancellationRequested && manual)
                await ThemeDialog.AlertAsync(Loc.Get("Shell.UpdateTitle"), DescribeUpdateFailure(ex.Message));
        }
        finally
        {
            _routes.Changed -= ReportRoute;
            RenderRoutes();
            _checkingUpdates = _manualUpdate = false;
            _updateOperation = null;
            UpdateMirrorsToggle.IsEnabled = true;
            TestRoutes.IsEnabled = true;
            UpdateProgress.Visibility = Visibility.Collapsed;
            CheckUpdateBtn.Content = Loc.Get("Shell.UpdateBtn");
        }
    }

    static void OpenRelease(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    async Task InstallVerifiedAsync(VerifiedUpdate update)
    {
        UpdateInstaller.PendingInstall? pending = null;
        try
        {
            if (Application.Current is not App app || _shutdown.IsClosingCommitted)
                throw new InvalidOperationException("The current session cannot be restarted.");
            UpdateStatusText.Text = Loc.Get("Update.Backup");
            SaveWindowBounds();
            if (!TrySaveSession()) throw new IOException("Uncommitted changes.");
            CommitPendingUndo();
            if (!TrySaveSession()) throw new IOException("Uncommitted deletion.");
            DataBackup.ExportToTemp();
            pending = UpdateInstaller.Prepare(update);
            PrepareSavedExit();
            app.ShutdownForUpdate(pending);
        }
        catch (Exception ex)
        {
            if (pending != null)
            {
                pending.Dispose();
                CancelSavedExit();
            }
            AppLog.Error("Update.Install", ex, update.Path);
            UpdateStatusText.Text = Loc.F("Update.ApplyFailed", update.Path);
            await ThemeDialog.AlertAsync(Loc.Get("Shell.UpdateTitle"), UpdateStatusText.Text);
        }
    }
}
