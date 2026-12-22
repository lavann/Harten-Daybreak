using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Daybreak;

internal partial class Launcher
{
    internal FileSearchCache? FileCache { get; set; }
    internal bool InitialFiles { get; set; }
    private SearchFolders? _fileFolders;
    private FilePage? _filePage;
    private CancellationTokenSource? _fileRequest;
    private DispatcherTimer? _fileTimer;
    private string? _fileError;
    private bool _findingFiles;
    private bool WantsFiles => !_profile.PulsePrivate && !SwitchingWork &&
        (_scope == "Files" || (_scope == "All" && Query.Text.Trim().Length >= 2));

    private void StopFileSearch()
    {
        _fileTimer?.Stop();
        var pending = _fileRequest;
        _fileRequest = null;
        pending?.Cancel();
        pending?.Dispose();
        _findingFiles = false;
        _filePage = null;
        _fileError = null;
    }

    private void CheckFiles(object? sender, EventArgs args)
    {
        if (!_closed && !_busy && !_findingFiles && WantsFiles && FileCache?.NeedsRefresh == true &&
            _menu?.IsOpen != true && !Results.IsMouseCaptureWithin)
            SearchFiles(background: true);
    }

    private async void SearchFiles(bool force = false, bool background = false)
    {
        var previous = background ? _filePage : null;
        StopFileSearch();
        if (_closed || !WantsFiles || FileCache == null) return;
        _filePage = previous;
        _findingFiles = true;
        var request = _fileRequest = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var token = request.Token;
        string query = Query.Text;
        bool filesOnly = _scope == "Files";
        try
        {
            if (force) _fileFolders = null;
            _fileFolders ??= SearchFolders.Load(Profile.Folder);
            if (_fileFolders.Roots.Length == 0) { FileCache.Clear(); return; }
            if (!force && !background && query.Length > 0) await Task.Delay(95, token);
            var page = await FileCache.FindAsync(_fileFolders, query, filesOnly ? 100 : 8, force, token);
            token.ThrowIfCancellationRequested();
            _filePage = page;
            _fileError = page.Matches.Error;
            if (_fileTimer == null)
            {
                _fileTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1.5) };
                _fileTimer.Tick += CheckFiles;
            }
            _fileTimer.Start();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (request != _fileRequest) return;
            _filePage = null;
            _fileError = _fileFolders == null ? "Couldn’t read search.json. Your choices are unchanged." :
                "Couldn’t search these folders. Refresh or check folder access.";
        }
        finally
        {
            if (request == _fileRequest && !_closed)
            {
                _findingFiles = false;
                Refresh(_navigated || background, background);
            }
        }
    }

    private void ShowFileStatus(int displayed)
    {
        bool files = _scope == "Files";
        FileInfoBar.Visibility = files && !_profile.PulsePrivate ? Visibility.Visible : Visibility.Collapsed;
        if (!files)
        {
            if (_scope == "All" && WantsFiles)
            {
                if (_findingFiles) Caption.Text += "   ·   Searching files…";
                else if (_filePage?.Matches.Total is > 8) Caption.Text += $"   ·   See Files for {_filePage.Matches.Total:N0} file matches";
                else if (_fileError != null) Caption.Text += "   ·   Check Files";
                if (_filePage?.Truncated == true) Caption.Text += "   ·   Partial index";
                if (_error == null && _filePage?.Matches.Total > 0) Feedback.Text = "Enter  Open     Ctrl+Enter  Show file in folder";
            }
            return;
        }
        if (_profile.PulsePrivate) { Caption.Text = "Files hidden"; return; }
        int roots = _fileFolders?.Roots.Length ?? 0;
        string scope = roots == 1 ? Path.GetFileName(_fileFolders!.Roots[0]) : $"{roots} folders";
        FileStatus.Foreground = _fileError != null || _filePage?.Truncated == true ? Theme.Warning : Theme.Ink;
        FileStatus.Text = _fileError ?? (_findingFiles ? $"Searching {scope}…" :
            roots == 0 ? "File search is off" :
            $"{scope}  ·  {_filePage?.Count ?? 0:N0} files" + (_filePage?.Truncated == true ? "  ·  Index limit reached" : "") +
            (_filePage is { Skipped: > 0 } page ? $"  ·  {page.Skipped:N0} skipped" : ""));
        FileStatus.ToolTip = _filePage is { } index ?
            $"{index.Count:N0} indexed · {index.Excluded:N0} excluded entries or subtrees · {index.Skipped:N0} inaccessible\nF5 to rebuild" : FileStatus.Text;
        FileHelp.Text = roots == 0 ? "Select folders to search. Your files stay on this PC." :
            "Try report ext:pdf, in:\"Project notes\", \"exact phrase\" or -draft";
        int total = _filePage?.Matches.Total ?? 0;
        Caption.Text = _findingFiles ? "Searching locally…" : _fileError != null ? "Check search" :
            Query.Text.Trim().Length == 0 ? $"Recently modified  ·  {displayed:N0} shown" :
            total > displayed ? $"Best {displayed:N0} of {total:N0} results" : total == 1 ? "1 matching file" : $"{total:N0} matching files";
        if (_error == null) Feedback.Text = "Enter  Open or reveal     Ctrl+Enter  Show in folder     F5  Rebuild";
    }

    private bool ShowFileEmpty()
    {
        EmptyAction.Visibility = Visibility.Visible;
        if (_scope != "Files" && !(_scope == "All" && WantsFiles)) return false;
        if (_findingFiles)
        {
            EmptyTitle.Text = "Searching files…";
            EmptyHint.Text = "The first search builds a local index of the folders you chose.";
            EmptyAction.Visibility = Visibility.Collapsed;
        }
        else if (_profile.PulsePrivate)
        {
            EmptyTitle.Text = "Private display";
            EmptyHint.Text = "File search is paused. Filenames and paths are hidden.";
            EmptyAction.Content = "Privacy settings";
        }
        else if (_fileError != null)
        {
            EmptyTitle.Text = "Check file search";
            EmptyHint.Text = _fileError;
            EmptyAction.Content = Query.Text.Length > 0 ? "Clear search" : "Retry";
        }
        else if (_scope != "Files") return false;
        else if (_fileFolders?.Roots.Length == 0 || Query.Text.Trim().Length == 0)
        {
            EmptyTitle.Text = _fileFolders?.Roots.Length == 0 ? "Choose where to search" : "No files found";
            EmptyHint.Text = "Use the folder tree to include folders or exclude individual subfolders.";
            EmptyAction.Content = "Choose folders…";
        }
        else
        {
            EmptyTitle.Text = "No matching files";
            EmptyHint.Text = "Try fewer letters, remove a filter or check your search folders.";
            EmptyAction.Content = "Clear search";
        }
        return true;
    }

    private void FolderSettingsClick(object sender, RoutedEventArgs e) => EditSearchFolders();

    private void EditSearchFolders()
    {
        if (_closed || _busy || _profile.PulsePrivate || FileCache == null) return;
        _busy = true;
        try
        {
            var editor = new SearchFoldersEditor(this, SearchFolders.Load(Profile.Folder));
            if (editor.ShowDialog() != true || editor.Result is not { } selected) return;
            selected.Save(Profile.Folder);
            FileCache.Clear();
            _error = null;
            SearchFiles(force: true);
            Refresh(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or System.Security.SecurityException)
        {
            Notice("Couldn’t update search folders. Check search.json and folder access.");
        }
        finally { _busy = false; if (!_closed) Query.Focus(); }
    }

    private bool CurrentHit(FileHit hit) => WantsFiles && !_closed &&
        _filePage?.Matches.Hits.Any(item => ReferenceEquals(item, hit)) == true;

    private void FileMenu(Button target, FileHit hit)
    {
        if (!CurrentHit(hit) || _busy) return;
        var menu = new ContextMenu { PlacementTarget = target, Background = Theme.Card, Foreground = Theme.Ink };
        void Item(string text, FileIntent intent)
        {
            var option = new MenuItem { Header = text };
            option.Click += (_, _) => FileAction(hit, intent);
            menu.Items.Add(option);
        }
        if (FileResults.CanOpen(hit.File)) Item("Open", FileIntent.Open);
        Item("Show in folder", FileIntent.Reveal);
        Item("Copy full path", FileIntent.Copy);
        _menu = menu;
        menu.Closed += (_, _) => _menu = null;
        menu.IsOpen = true;
    }

    private void FileAction(FileHit hit, FileIntent intent)
    {
        if (!CurrentHit(hit) || _busy || _fileFolders == null) return;
        _busy = true;
        try
        {
            var selected = SearchFolders.Load(Profile.Folder);
            if (!FileSearchCache.Same(selected, _fileFolders) ||
                !FileInventory.IsCurrent(hit.File, selected.Roots, selected.Excluded))
            {
                FileCache?.Clear();
                SearchFiles(force: true);
                Refresh(false);
                Notice("The file or search scope changed. Refreshing the list…");
                return;
            }
            string path = hit.File.FullPath;
            if (intent == FileIntent.Copy)
            {
                Clipboard.SetText(path);
                Feedback.Text = "Path copied.";
                return;
            }
            // Never run a program, script, link or arbitrary file association from a search hit.
            var start = intent == FileIntent.Open && FileResults.CanOpen(hit.File)
                ? new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" }
                : new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                    { UseShellExecute = false, Arguments = $"/select,\"{path}\"" };
            using var process = Process.Start(start);
            Close();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException or ExternalException or System.Security.SecurityException)
        { Notice("Couldn’t open this file action. Refresh the results with F5."); }
        finally { _busy = false; }
    }
}
