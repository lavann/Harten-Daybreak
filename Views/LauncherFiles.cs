using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

// Keep the three file-search surfaces on the same typing and refresh cadence.
// A warm name lookup can start sooner without pulling document reads forward.
internal static class SearchFeedback
{
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1.5);
    internal const int ContentDelay = 450;
    internal const string RefreshText = "F5 to refresh contents";
    internal const string TimingHint = "Name matching time excludes indexing, typing delay and document reads.";
    internal static int Delay(FileSearchCache cache) => cache.Stats.Files > 0 ? 40 : 95;
    internal static string Timing(string engine, double ms) =>
        string.IsNullOrEmpty(engine) || ms < 0 || !double.IsFinite(ms) ? "" :
        $"  ·  {engine}  ·  {(ms < .05 ? "<0.1" : ms.ToString("N1"))} ms for names";
}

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
    private enum SearchMode { Names, Both, Contents }
    private SearchMode? _chosenMode;
    private bool _readingContents, _contentsStale;
    private ContentMatches? _inside;
    private int _nameCount;
    private bool ContentEnabled => _scope == "Files" && !_profile.PulsePrivate && _fileFolders is { ContentRoots.Length: > 0 };
    private SearchMode Mode => ContentEnabled ? _chosenMode ?? SearchMode.Both : SearchMode.Names;
    private string FilePrompt => Mode switch
    {
        SearchMode.Both => "Search names, paths or file contents…",
        SearchMode.Contents => "Find text inside selected folders…",
        _ => "Search filenames or paths…"
    };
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
        _readingContents = false;
        _contentsStale = false;
        _inside = null;
        _nameCount = 0;
        _filePage = null;
        _fileError = null;
    }

    private void CheckFiles(object? sender, EventArgs args)
    {
        if (_closed || _busy || _findingFiles || _readingContents || !WantsFiles || FileCache?.NeedsRefresh != true ||
            _menu?.IsOpen == true || Results.IsMouseCaptureWithin) return;
        // A busy directory must never start repeated document reads on a timer.
        if (Mode == SearchMode.Contents)
        {
            _contentsStale = true;
            UpdateModes();
            _fileTimer?.Stop();
            return;
        }
        SearchFiles(background: true);
    }

    private void ModeClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed || !ContentEnabled) return;
        _chosenMode = sender == ContentsMode ? SearchMode.Contents : sender == BothMode ? SearchMode.Both : SearchMode.Names;
        _navigated = false;
        SearchFiles();
        Refresh(false);
        Query.Focus();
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
        long started = Environment.TickCount64;
        try
        {
            if (force) _fileFolders = null;
            _fileFolders ??= SearchFolders.Load(Profile.Folder);
            if (_fileFolders.Roots.Length == 0) { FileCache.Clear(); return; }
            if (!force && !background && query.Length > 0) await Task.Delay(SearchFeedback.Delay(FileCache), token);
            var scope = _fileFolders;
            var mode = Mode;
            var page = await FileCache.FindAsync(scope, query, filesOnly ? 100 : 8, force, token,
                includeNames: mode != SearchMode.Contents);
            token.ThrowIfCancellationRequested();
            _filePage = page;
            _nameCount = page.Matches.Total;
            _fileError = page.Matches.Error;
            if (_fileTimer == null)
            {
                _fileTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = SearchFeedback.RefreshInterval };
                _fileTimer.Tick += CheckFiles;
            }
            _fileTimer.Start();
            if (mode == SearchMode.Names || _fileError != null || !ContentSearch.CanSearch(query)) return;
            // Watchers refresh only filenames. In Both mode discard old text
            // snippets instead of associating them with a changed file.
            if (background) { _contentsStale = true; return; }

            _findingFiles = false;
            _readingContents = true;
            Refresh(_navigated);
            long delay = SearchFeedback.ContentDelay - (Environment.TickCount64 - started);
            if (!force && delay > 0) await Task.Delay((int)delay, token);
            token.ThrowIfCancellationRequested();
            if (!ScopeCurrent(scope)) return;
            var content = await FileCache.FindContentsAsync(page, scope, query, 100, token);
            token.ThrowIfCancellationRequested();
            if (!ScopeCurrent(scope)) return;
            _inside = content;
            _filePage = page with { Matches = FileResults.Combine(page.Matches, content) };
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (request != _fileRequest) return;
            if (_readingContents)
            {
                _inside = new([], 0, 0, 0, false, "Couldn’t read contents. Try F5.");
                return;
            }
            _filePage = null;
            _fileError = _fileFolders == null ? "Couldn’t read search.json. Your choices are unchanged." :
                "Couldn’t search these folders. Refresh or check folder access.";
        }
        finally
        {
            if (request == _fileRequest && !_closed)
            {
                _findingFiles = false;
                _readingContents = false;
                Refresh(_navigated || background || _inside != null, background || _inside != null);
            }
        }
    }

    private bool ScopeCurrent(SearchFolders expected)
    {
        try
        {
            if (FileSearchCache.Same(expected, SearchFolders.Load(Profile.Folder))) return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Security.SecurityException) { }
        _fileFolders = null;
        _filePage = null;
        _fileError = "Search folders changed or are unavailable. Refresh with F5.";
        FileCache?.Clear();
        return false;
    }

    private void ShowFileStatus(int displayed)
    {
        bool files = _scope == "Files";
        Caption.ToolTip = null;
        FileInfoBar.Visibility = files && !_profile.PulsePrivate ? Visibility.Visible : Visibility.Collapsed;
        if (!files)
        {
            if (_scope == "All" && WantsFiles)
            {
                if (!_findingFiles && _fileError == null && _filePage is { } result)
                    Caption.ToolTip = $"{result.Count:N0} indexed" + SearchFeedback.Timing(result.Engine, result.QueryMilliseconds) +
                        "\n" + SearchFeedback.TimingHint;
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
        if (!_findingFiles && _fileError == null && Mode != SearchMode.Contents && _filePage is { } results)
            FileStatus.Text += SearchFeedback.Timing(results.Engine, results.QueryMilliseconds);
        FileStatus.ToolTip = _filePage is { } index ?
            $"{index.Count:N0} indexed · {index.Excluded:N0} excluded entries or subtrees · {index.Skipped:N0} inaccessible\n" +
            SearchFeedback.TimingHint + "\nF5 to rebuild" : FileStatus.Text;
        FileHelp.Text = roots == 0 ? "Select folders to search. Your files stay on this PC." :
            Mode == SearchMode.Names ? "Try report ext:pdf, in:\"Project notes\", \"exact phrase\" or -draft" :
            "File text uses literal words or \"quoted phrases\". Narrow with ext: or in:";
        UpdateModes();
        int total = _filePage?.Matches.Total ?? 0;
        Caption.Text = _findingFiles ? "Searching locally…" : _fileError != null ? "Check search" :
            Query.Text.Trim().Length == 0 ? $"Recently modified  ·  {displayed:N0} shown" :
            total > displayed ? $"Best {displayed:N0} of {total:N0} results" : total == 1 ? "1 matching file" : $"{total:N0} matching files";
        if (_inside != null)
            Caption.Text = Mode == SearchMode.Contents ?
                $"{_inside.Total:N0} content matches  ·  {displayed:N0} shown" :
                $"{_nameCount:N0} name matches  ·  {_inside.Total:N0} content matches  ·  {displayed:N0} files shown";
        else if (!_findingFiles && Mode == SearchMode.Contents && _fileError == null)
            Caption.Text = _readingContents ? "Searching inside files…" : "Search within documents";
        if (_error == null) Feedback.Text = "Enter  Open or reveal     Ctrl+Enter  Show in folder     F5  Rebuild";
    }

    private void UpdateModes()
    {
        FileModes.Visibility = _fileFolders?.Roots.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (button, mode) in new[] { (NamesMode, SearchMode.Names), (BothMode, SearchMode.Both),
            (ContentsMode, SearchMode.Contents) })
        {
            button.IsEnabled = ContentEnabled || mode == SearchMode.Names;
            bool selected = Mode == mode;
            button.Background = selected ? Theme.Accent : Brushes.Transparent;
            button.Foreground = selected ? Theme.AccentInk : Theme.Ink;
            AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
        }
        const string off = "Tick Contents for a folder in Choose folders.";
        BothMode.ToolTip = ContentEnabled ? "Show names first, then text matches" : off;
        ContentsMode.ToolTip = ContentEnabled ? "Search text inside opted-in folders" : off;
        string allowed = _fileFolders?.ContentRoots.Length == 1 ? "1 content folder" :
            $"{_fileFolders?.ContentRoots.Length ?? 0} content folders";
        ContentStatus.Foreground = _contentsStale || _inside is { Truncated: true } or { Error: not null } ? Theme.Warning : Theme.Muted;
        ContentStatus.Text = !ContentEnabled ? off :
            Mode == SearchMode.Names ? "Names only · No document reads" :
            _contentsStale ? SearchFeedback.RefreshText :
            _readingContents ? "Searching inside files…" :
            _inside?.Error ?? (_inside == null ? $"{allowed} · Type a word of 3+ characters" :
                $"{_inside.Inspected:N0} read" +
                (_inside.Skipped > 0 ? $" · {_inside.Skipped:N0} skipped" : "") +
                (_inside.Truncated ? " · Partial results. Narrow the search." : $" · {allowed}"));
        ContentStatus.ToolTip = ContentEnabled ?
            "Only opted-in folders. Plain text, source, Office and OpenDocument files up to 2 MiB. PDF and image text are not searched. Newest files first. F5 to refresh." : off;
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
        else if (_readingContents)
        {
            EmptyTitle.Text = "Searching inside files…";
            EmptyHint.Text = "Checking the most recently modified eligible files first.";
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
        else if (_contentsStale)
        {
            EmptyTitle.Text = Mode == SearchMode.Both ? "No matching filenames" : "Refresh document matches";
            EmptyHint.Text = "Press F5 to search the updated document contents.";
            EmptyAction.Visibility = Visibility.Collapsed;
        }
        else if (Mode == SearchMode.Contents && _inside == null)
        {
            EmptyTitle.Text = "Find text inside files";
            EmptyHint.Text = "Type a word or phrase with at least three characters. Use ext: to filter file types.";
            EmptyAction.Visibility = Visibility.Collapsed;
        }
        else if (_inside != null)
        {
            EmptyTitle.Text = _inside.Truncated || _inside.Skipped > 0 ? "No matches in the files checked" : "No matching files";
            EmptyHint.Text = _inside.Error ?? (_inside.Truncated ? "Try in: or ext: to narrow the search." :
                "Check the folders marked Contents. Only supported local files up to 2 MiB are searched.");
            EmptyAction.Content = "Clear search";
        }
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
        StopFileSearch();
        Refresh(false);
        try
        {
            var editor = new SearchFoldersEditor(this, SearchFolders.Load(Profile.Folder));
            if (editor.ShowDialog() != true || editor.Result is not { } selected) return;
            selected.Save(Profile.Folder);
            FileCache.Clear();
            _error = null;
            _chosenMode = null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or System.Security.SecurityException)
        {
            Notice("Couldn’t update search folders. Check search.json and folder access.");
        }
        finally
        {
            _busy = false;
            _fileFolders = null;
            if (!_closed) { SearchFiles(); Refresh(false); Query.Focus(); }
        }
    }

    internal Action<string, string?>? ShowFolder { get; set; }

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
            if (!FileSearchCache.Same(selected, _fileFolders) || (hit.InContents && !selected.AllowsContent(hit.File.FullPath)) ||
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
            if (intent == FileIntent.Open && FileResults.CanOpen(hit.File))
            {
                using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" });
            }
            else if (ShowFolder != null && Path.GetDirectoryName(path) is string directory)
            {
                Close();
                ShowFolder(directory, path);
                return;
            }
            else { Notice("Folder unavailable."); return; }
            Close();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException or ExternalException or System.Security.SecurityException)
        { Notice("Couldn’t open this file action. Refresh the results with F5."); }
        finally { _busy = false; }
    }
}
