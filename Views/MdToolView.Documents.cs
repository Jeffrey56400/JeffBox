using System.IO;
using System.Security.Cryptography;
using System.Windows;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class MdToolView
{
    readonly HashSet<string> _undoImageLines = new(StringComparer.Ordinal);
    bool _deferredDraft;

    void RememberImages(string text, bool reset = false)
    {
        if (reset) _undoImageLines.Clear();
        if (!text.Contains("assets", StringComparison.OrdinalIgnoreCase)) return;
        foreach (var line in text.AsSpan().EnumerateLines())
            if (line.Contains("assets/", StringComparison.OrdinalIgnoreCase) ||
                line.Contains(@"assets\", StringComparison.OrdinalIgnoreCase))
                _undoImageLines.Add(line.ToString());
    }

    string ImageReferences(string text) => _undoImageLines.Count == 0
        ? text : text + "\n" + string.Join("\n", _undoImageLines);

    string? _baseDigest;

    internal string? DocumentPath => _file;
    internal string DocumentText => CurrentText;
    internal MdFolderIndex FolderIndex => _folderIndex;

    bool ProtectDeferredDraft()
    {
        if (!_deferredDraft) return true;
        try
        {
            MdDraftStore.ArchivePending();
            _deferredDraft = false;
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("MdArchiveDraft", ex);
            return false;
        }
    }

    internal async Task<bool> OpenGeneratedAsync(string text)
    {
        if (_fileActionBusy || _recoveringDraft) return false;
        _fileActionBusy = true;
        try
        {
            if (!await ConfirmDiscardAsync()) return false;
            if (!_recoveryChecked || _deferredDraft) MdDraftStore.ArchivePending();
            _deferredDraft = false;
            _recoveryChecked = true;
            _userNew = true;
            HideExternalBanner();
            RestoreDraft(new MdDraftData { Content = text });
            var saved = SaveDraftNow().Success;
            if (!saved) await ShowAlertAsync(Loc.Get("Shell.SaveFailedTitle"), Loc.Get("Shell.SaveFailedMsg"));
            return true;
        }
        finally { _fileActionBusy = false; }
    }

    internal async Task<bool> OpenArchivedAsync(SavedDraft saved)
    {
        if (IsFileActionBusy || _recoveringDraft) return false;
        _fileActionBusy = true;
        try
        {
            if (!await ConfirmDiscardAsync()) return false;
            var data = MdDraftStore.Activate(saved.Id);
            _deferredDraft = false;
            _recoveryChecked = true;
            HideExternalBanner();
            RestoreDraft(data);
            return true;
        }
        finally { _fileActionBusy = false; }
    }

    void ShowConflict()
    {
        ExternalBannerMsgTb.Text = Loc.Get("Md.Conflict");
        ExternalReloadBtn.Visibility = File.Exists(_file) ? Visibility.Visible : Visibility.Collapsed;
        ExternalBanner.Visibility = Visibility.Visible;
    }

    async void CompareBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_fileActionBusy || _file == null) return;
        _fileActionBusy = true;
        var path = _file;
        try
        {
            byte[]? bytes = File.Exists(path) ? File.ReadAllBytes(path) : null;
            var expected = bytes == null ? "missing" : Convert.ToHexString(SHA256.HashData(bytes));
            var diskText = bytes == null ? Loc.Get("Md.ExternalDeleted") : MdFileIo.DecodeSmart(bytes).Text;
            var view = new NoteConflictWindow(path, CurrentText, diskText, !_fileLocked && !_readOnly)
                { Owner = Window.GetWindow(this) };
            if (view.ShowDialog() != true || path != _file) return;
            if (!view.ReplaceDisk) { SaveAs(); return; }
            if (await ThemeDialog.ConfirmAsync(Loc.F("Md.ConfirmReplace", path), Loc.Get("Md.ReplaceDisk"), danger: true)
                && path == _file)
                WriteDocument(path, expected);
        }
        catch (Exception ex)
        {
            AppLog.Error("MdCompare", ex, path);
            await ShowAlertAsync(Loc.Get("Md.ErrorTitle"), Loc.F("Md.OpenFailedFmt", path));
        }
        finally { _fileActionBusy = false; }
    }

    internal static int OffsetForLine(string text, int line)
    {
        int i = 0;
        while (i < text.Length && line > 0)
        {
            var ch = text[i++];
            if (ch == '\r')
            {
                if (i < text.Length && text[i] == '\n') i++;
                line--;
            }
            else if (ch == '\n') line--;
        }
        return i;
    }

    static int LogicalLineAt(string text, int offset)
    {
        int line = 0;
        for (int i = 0; i < Math.Min(offset, text.Length); i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n'))) line++;
        }
        return line;
    }
}
