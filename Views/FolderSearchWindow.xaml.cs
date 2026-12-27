using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class FilesWindow
{
    internal bool PrivateSearch { get; init; }
    private FolderSearchWindow? _folderSearch;

    internal void SearchSubfolders()
    {
        if (PrivateSearch || _closed || _writing || Current.Loading || Overlay.IsVisible || Current.Folder is not { } folder) return;
        if (!SearchFolders.Canonical(folder, out var root) || FileShares.IsShare(folder))
        {
            ShowNotice("Choose a local folder below a fixed drive root to search its subfolders.");
            return;
        }
        if (_folderSearch?.Root == root) { _folderSearch.Activate(); _folderSearch.Query.Focus(); return; }
        _folderSearch?.Close();
        var search = new FolderSearchWindow(this, root, Current.Query.Text);
        _folderSearch = search;
        search.Closed += (_, _) => _folderSearch = null;
        search.Show();
    }
}

// An explicit, temporary names-only scope. Opening this tool never reads or
// changes the user's persistent Start roots or grants document access.
internal sealed partial class FolderSearchWindow : Window
{
    private static WeakReference<FolderSearchWindow>? _active;
    internal static SearchIndexStats? LocalStats =>
        _active != null && _active.TryGetTarget(out var window) && !window._closed ? window._cache.Stats : null;

    private readonly FilesWindow _files;
    private readonly SearchFolders _scope;
    private readonly FileSearchCache _cache = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = SearchFeedback.RefreshInterval };
    private CancellationTokenSource? _pending;
    private bool _closed, _revealing;
    internal string Root => _scope.Roots[0];

    internal FolderSearchWindow(FilesWindow files, string root, string initial)
    {
        InitializeComponent();
        _files = files;
        Owner = files;
        _scope = new() { Roots = [root] };
        Location.Text = root;
        Location.ToolTip = root;
        Query.Text = initial;
        MinWidth = Math.Min(files.ActualWidth, MinWidth);
        MinHeight = Math.Min(files.ActualHeight, MinHeight);
        Width = Math.Min(files.ActualWidth, Width);
        Height = Math.Min(files.ActualHeight, Height);
        _timer.Tick += (_, _) =>
        {
            if (!_closed && !_revealing && _pending == null && !Results.IsMouseCaptureWithin && _cache.NeedsRefresh)
                Search(background: true);
        };
        Loaded += (_, _) =>
        {
            _active = new(this);
            _timer.Start();
            Query.Focus();
            Query.SelectAll();
            Search();
        };
        _files.IsVisibleChanged += OwnerHidden;
        _files.StateChanged += OwnerState;
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized && !_closed) Close(); };
        Closed += (_, _) =>
        {
            _closed = true;
            _files.IsVisibleChanged -= OwnerHidden;
            _files.StateChanged -= OwnerState;
            _timer.Stop();
            _pending?.Cancel();
            _cache.Dispose();
            if (_active?.TryGetTarget(out var window) == true && window == this) _active = null;
        };
    }

    private void OwnerHidden(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!_closed && !_files.IsVisible) Close();
    }

    private void OwnerState(object? sender, EventArgs e)
    {
        if (!_closed && _files.WindowState == WindowState.Minimized) Close();
    }

    private void Typed(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) Search();
    }

    private async void Search(bool rebuild = false, bool background = false)
    {
        if (_closed || _revealing) return;
        _pending?.Cancel();
        using var job = _pending = new CancellationTokenSource();
        var token = job.Token;
        var term = Query.Text;
        Hint.Visibility = term.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        if (!background)
        {
            Results.ItemsSource = null;
            Status.Text = "Searching local file names…";
            Status.ToolTip = null;
        }
        try
        {
            if (!rebuild && !background && term.Length > 0) await Task.Delay(SearchFeedback.Delay(_cache), token);
            if (!await Task.Run(() => FileInventory.SafeRoot(Root), token))
            {
                if (token.IsCancellationRequested) return;
                _cache.Clear();
                Results.ItemsSource = null;
                Status.ToolTip = null;
                Status.Text = "Choose an available folder on a fixed local drive. Hidden, linked and build folders are excluded.";
                return;
            }
            var page = await _cache.FindAsync(_scope, term, 100, rebuild, token);
            if (token.IsCancellationRequested) return;
            var previous = background ? (Results.SelectedItem as FileHit)?.File : null;
            var matches = page.Matches;
            Results.ItemsSource = matches.Hits;
            Results.SelectedItem = previous == null ? matches.Hits.FirstOrDefault() :
                matches.Hits.FirstOrDefault(h => h.File == previous);
            if (Results.SelectedItem != null) Results.ScrollIntoView(Results.SelectedItem);
            var stats = _cache.Stats;
            string found = matches.Total > 100 ? $"First 100 of {matches.Total:N0} matches" :
                matches.Total == 1 ? "1 match" : $"{matches.Total:N0} matches";
            Status.Text = matches.Error ?? $"{found}  ·  {page.Count:N0} indexed" +
                SearchFeedback.Timing(page.Engine, page.QueryMilliseconds) +
                (page.Truncated || page.Skipped != 0 ? "  ·  Partial results" : "");
            Status.ToolTip = $"{(stats.Incremental ? "Update" : "Index")} {stats.Milliseconds:N1} ms\n" +
                SearchFeedback.TimingHint;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (FilesWindow.Expected(e))
        {
            if (token.IsCancellationRequested) return;
            Results.ItemsSource = null;
            Status.ToolTip = null;
            Status.Text = "Folder unavailable. Press F5 to retry.";
        }
        finally { if (_pending == job) _pending = null; }
    }

    private void Selected(object sender, SelectionChangedEventArgs e) =>
        ShowFile.IsEnabled = !_revealing && Results.SelectedItem is FileHit;

    private void Rebuild(object sender, RoutedEventArgs e) => Search(true);
    private void Done(object sender, RoutedEventArgs e) => Close();
    private void Choose(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && sender is ListBoxItem { IsSelected: true }) Reveal();
    }
    private void SelectFile(object sender, RoutedEventArgs e) => Reveal();

    private void Keys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.F5 && !e.IsRepeat) Search(true);
        else if (e.Key == Key.Enter && Keyboard.FocusedElement is not Button && !e.IsRepeat) Reveal();
        else if (e.Key == Key.Down && Query.IsKeyboardFocusWithin && Results.HasItems)
        {
            Results.SelectedIndex = Math.Max(0, Results.SelectedIndex);
            Results.ScrollIntoView(Results.SelectedItem);
            Results.UpdateLayout();
            (Results.ItemContainerGenerator.ContainerFromIndex(Results.SelectedIndex) as ListBoxItem)?.Focus();
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F) { Query.Focus(); Query.SelectAll(); }
        else return;
        e.Handled = true;
    }

    private async void Reveal()
    {
        if (_closed || _revealing || Results.SelectedItem is not FileHit hit) return;
        _revealing = true;
        _pending?.Cancel();
        ShowFile.IsEnabled = Results.IsEnabled = Query.IsEnabled = false;
        bool ready;
        try { ready = await Task.Run(() => FileInventory.IsCurrent(hit.File, _scope.Roots)).WaitAsync(TimeSpan.FromSeconds(8)); }
        catch (Exception ex) when (FilesWindow.Expected(ex)) { ready = false; }
        if (_closed) return;
        if (ready && !_files.Writing && !_files.Overlay.IsVisible)
        {
            Close();
            _files.Activate();
            _files.Reveal(Path.GetDirectoryName(hit.File.FullPath)!, hit.File.FullPath);
            return;
        }
        _revealing = false;
        Results.IsEnabled = Query.IsEnabled = true;
        if (!ready) { _cache.Clear(); Results.ItemsSource = null; }
        ShowFile.IsEnabled = ready;
        Status.Text = ready ? "Finish the current action in Files, then try again." : "The file changed. Press F5 to refresh.";
    }
}
