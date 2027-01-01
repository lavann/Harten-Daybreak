using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Daybreak;

internal sealed class FileListBox : ListBox
{
    // Restore a large selection with one SelectionChanged notification.
    internal void SelectBatch(FileItem[] items) => SetSelectedItems(items);
}

internal sealed class FilesGlyph : IValueConverter
{
    public object Convert(object value, Type type, object parameter, CultureInfo culture) =>
        value is not FileItem item ? "" : item.IsFolder ? "\uE8B7" : Path.GetExtension(item.Name).ToLowerInvariant() switch
        {
            ".jpg" or ".png" or ".gif" or ".webp" or ".bmp" or ".jpeg" => "\uEB9F",
            ".mp3" or ".flac" or ".wav" => "\uE8D6",
            ".cs" or ".js" or ".cpp" or ".py" or ".json" or ".ts" => "\uE943",
            ".zip" or ".7z" or ".rar" or ".tar" or ".tgz" or ".gz" => "\uF012",
            _ => "\uE8A5"
        };
    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => Binding.DoNothing;
}

internal sealed partial class FilePane : UserControl, IDisposable
{
    private readonly FilesWindow _host;
    private readonly FolderHistory _history = new();
    private FolderListing? _listing;
    private CancellationTokenSource? _load, _filter;
    private string _order = "Name";
    private bool _descending, _closed, _setting;

    public static readonly DependencyProperty ModifiedColumnProperty = Column(nameof(ModifiedColumn));
    public static readonly DependencyProperty TypeColumnProperty = Column(nameof(TypeColumn));
    public static readonly DependencyProperty SizeColumnProperty = Column(nameof(SizeColumn));
    private static DependencyProperty Column(string name) =>
        DependencyProperty.Register(name, typeof(Visibility), typeof(FilePane), new PropertyMetadata(Visibility.Visible));
    public Visibility ModifiedColumn => (Visibility)GetValue(ModifiedColumnProperty);
    public Visibility TypeColumn => (Visibility)GetValue(TypeColumnProperty);
    public Visibility SizeColumn => (Visibility)GetValue(SizeColumnProperty);
    // Keep the last address for retrying, but never expose a failed refresh
    // as a destination for Paste, New folder or a drop.
    internal string? Folder => _listing == null ? null : _history.Current;
    internal bool LegacyIds => _listing?.LegacyIds == true;
    internal void Relocate(string original, string destination) => _history.Relocate(original, destination);
    internal FileItem? Selected => Items.SelectedItem as FileItem;
    internal int SelectedCount => Items.SelectedItems.Count;
    internal FileItem[] Selection()
    {
        var chosen = Items.SelectedItems.Cast<FileItem>().ToHashSet();
        return Items.Items.Cast<FileItem>().Where(chosen.Contains).ToArray();
    }
    internal void SelectPaths(string[] paths)
    {
        if (paths.Length == 0) return;
        var wanted = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = Items.Items.Cast<FileItem>().Where(i => wanted.Contains(i.Path)).ToArray();
        if (selected.Length == 0) return;
        _setting = true;
        try
        {
            Items.SelectBatch(selected);
            Items.ScrollIntoView(selected[0]);
        }
        finally { _setting = false; _host.Changed(this); }
    }
    public static readonly DependencyProperty RowHeightProperty = DependencyProperty.Register(nameof(RowHeight),
        typeof(double), typeof(FilePane), new PropertyMetadata(40d));
    public static readonly DependencyProperty ImageWidthProperty = DependencyProperty.Register(nameof(ImageWidth),
        typeof(double), typeof(FilePane), new PropertyMetadata(26d));
    public double RowHeight => (double)GetValue(RowHeightProperty);
    public double ImageWidth => (double)GetValue(ImageWidthProperty);
    private DataTemplate? _details;
    private ItemsPanelTemplate? _list;
    private int _viewMode;
    internal FolderView CaptureView()=>new(_viewMode,_order,_descending,_grouped);
    internal void SetThumbnails(int mode)
    {
        if (_viewMode == mode) return;
        _details ??= Items.ItemTemplate;
        _list ??= Items.ItemsPanel;
        _viewMode = mode;
        SetValue(RowHeightProperty, mode == 2 ? 208d : mode == 1 ? 126d : 40d);
        Headings.Visibility = mode == 0 && ActualHeight >= 153 ? Visibility.Visible : Visibility.Collapsed;
        Items.ItemTemplate = mode == 0 ? _details : (DataTemplate)FindResource("Tile");
        Items.ItemsPanel = mode == 0 ? _list : (ItemsPanelTemplate)FindResource("TileGrid");
        if (Selected is { } row) Dispatcher.InvokeAsync(() =>
        {
            if (!_closed && Selected == row) Items.ScrollIntoView(row);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }
    internal bool Loading => _load != null || _filter != null;
    internal string Caption => Folder == null ? "Files" : FilesWindow.LabelFor(Folder);

    internal FilePane(FilesWindow host)
    {
        _host = host;
        InitializeComponent();
        WidthGrip(DateHeader,DateWidthProperty);
        WidthGrip(TypeHeader,TypeWidthProperty);
        WidthGrip(SizeHeader,SizeWidthProperty);
        IsVisibleChanged+=(_,_)=>ResumeRefresh();
        InitSizes();
        host.AttachSpaceMenu(Location, () => Loading ? null : Folder);
        host.AttachSpaceMenu(Ancestor, () => !Loading && Folder is { } folder ? FileBrowser.Parent(folder) : null);
        PreviewMouseDown += (_, _) => _host.ActivatePane(this);
        GotKeyboardFocus += (_, _) => _host.ActivatePane(this);
        SizeChanged += (_, e) =>
        {
            double w = e.NewSize.Width;
            SetValue(ModifiedColumnProperty, DateHeader.Visibility = w >= 485 ? Visibility.Visible : Visibility.Collapsed);
            SetValue(TypeColumnProperty, TypeHeader.Visibility = w >= 675 ? Visibility.Visible : Visibility.Collapsed);
            SetValue(SizeColumnProperty, SizeHeader.Visibility = w >= 320 ? Visibility.Visible : Visibility.Collapsed);
            Forward.Visibility = w >= 340 ? Visibility.Visible : Visibility.Collapsed;
            UpdateAncestor();
            RefreshButton.Visibility = w >= 300 ? Visibility.Visible : Visibility.Collapsed;
            Summary.Visibility = e.NewSize.Height >= 185 ? Visibility.Visible : Visibility.Collapsed;
            Headings.Visibility = _viewMode == 0 && e.NewSize.Height >= 153 ? Visibility.Visible : Visibility.Collapsed;
            SearchBox.Visibility = e.NewSize.Height >= 125 ? Visibility.Visible : Visibility.Collapsed;
        };
        UpdateButtons();
        ClearQuery.Visibility = Visibility.Collapsed;
    }

    private void UpdateAncestor()
    {
        string? parent = Folder == null ? null : FileBrowser.Parent(Folder);
        AncestorText.Text = parent == null ? "" : FilesWindow.LabelFor(parent);
        Ancestor.ToolTip = parent;
        Ancestor.Visibility = ActualWidth >= 540 && parent != null && !FilesWindow.Same(Folder, _host.StartFolder)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void UpdateButtons()
    {
        Back.IsEnabled = _history.Back != null;
        Forward.IsEnabled = _history.Forward != null;
        Up.IsEnabled = Folder != null && FileBrowser.Parent(Folder) != null;
        RefreshButton.IsEnabled = _history.Current != null;
        FavouriteButton.IsEnabled = Folder != null && !FileShares.IsServer(Folder);
        DeepSearch.Visibility = _host.PrivateSearch ? Visibility.Collapsed : Visibility.Visible;
        DeepSearch.IsEnabled = !_host.PrivateSearch && !Loading && FavouriteButton.IsEnabled && !FileShares.IsShare(Folder) && Folder is { Length: > 3 };
        bool saved = FavouriteButton.IsEnabled && Folder != null && _host.Favourites.Contains(Folder);
        FavouriteButton.Content = saved ? "\uE735" : "\uE734";
        FavouriteButton.Foreground = saved ? Theme.Accent : Theme.Ink;
        FavouriteButton.ToolTip = saved ? "Remove from favourites" : "Add to favourites";
    }

    internal async Task Navigate(string path, string? select = null, int history = 0, bool refresh = false)
    {
        if (_closed) return;
        StopSizes();
        _load?.Cancel();
        _filter?.Cancel();
        using var job = new CancellationTokenSource();
        _load = job;
        var token = job.Token;
        _setting = true;
        Items.IsEnabled = Query.IsEnabled = false;
        Summary.Text = "Opening folder…";
        _host.Changed(this);
        try
        {
            string term = refresh ? Query.Text : "";
            string order = refresh?_order:"Name";
            bool descending = refresh && _descending;
            bool hidden = _host.ShowHidden;
            var settings=refresh?null:_host.FolderSettings;
            FolderView? view=null;
            var (listing, result) = await Task.Run(() =>
            {
                var folder = FileBrowser.Browse(path, token, hidden);
                if(settings!=null && !FileShares.IsServer(folder.Path))
                {
                    try {view=FolderView.Load(settings,folder.Path);}
                    catch(Exception error) when(FilesWindow.Expected(error)){}
                }
                return (folder, FileBrowser.Filter(folder.Items,term,view?.Sort??order,view?.Descending??descending,token));
            }, token).WaitAsync(TimeSpan.FromSeconds(15), token);
            if (token.IsCancellationRequested || _closed) return;
            if (history < 0) _history.Previous();
            else if (history > 0) _history.Next();
            else _history.Visit(listing.Path);
            if(!refresh)
            {
                SetThumbnails(view?.Mode??_host.DefaultView);
                _grouped=view?.Group==true;
                SetSort(view?.Sort??order,view?.Descending??descending);
            }
            Present(listing, result, term, select);
            _host.NavigationNotice(this, select != null && Selected == null && !refresh
                ? "The item is no longer listed in this folder." : null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (TimeoutException)
        {
            job.Cancel();
            if (!_closed && _load == job) NavigationFailed(path, refresh, "The folder didn’t respond in time.");
        }
        catch (Exception ex) when (FilesWindow.Expected(ex))
        {
            if (token.IsCancellationRequested || _closed) return;
            NavigationFailed(path, refresh, ex is ArgumentException or IOException ? ex.Message :
                "Check the path and permissions.");
        }
        finally
        {
            if (_load == job)
            {
                _load = null;
                _setting = false;
                Items.IsEnabled = Query.IsEnabled = true;
                UpdateButtons();
                _host.Changed(this);
                QueueSizes();
            }
        }
    }

    private void Present(FolderListing listing, FileItem[] result, string term, string? select)
    {
        StopSizes(clear:true);
        _listing = listing;
        WatchLocation(listing.Path);
        Query.Text = term;
        LocationText.Text = Caption;
        UpdateAncestor();
        Location.ToolTip = listing.Path + "\nEdit address · Ctrl+L";
        AutomationProperties.SetName(Location, "Current folder " + listing.Path);
        Prompt.Text = "Search " + Caption;
        Show(result, select);
        QueueSizes();
    }

    private void NavigationFailed(string path, bool refresh, string detail)
    {
        string destination = path.Trim().ReplaceLineEndings(" ");
        string message = string.IsNullOrEmpty(destination) ? "Enter a folder address." : $"“{destination}” is unavailable.";
        if (!refresh && !_host.Writing && _listing != null && FilesWindow.Same(_listing.Path, Folder) &&
            !FilesWindow.Same(Folder, path))
        {
            // Navigation never committed. Retain the listing, query, selection
            // and history together, and identify the folder still on screen.
            ShowSummary(Items.Items.Count);
            message += $" Still showing “{Folder}”.";
        }
        else
        {
            StopWatching();
            _listing = null;
            Items.ItemsSource = null;
            Empty.Text = "Choose an available folder.";
            Summary.Text = "Folder unavailable";
            LocationText.Text = "Choose a folder";
            Location.ToolTip = "Edit address · Ctrl+L";
            AutomationProperties.SetName(Location, "Choose a folder");
            Prompt.Text = "Search this folder";
            UpdateAncestor();
        }
        _host.NavigationNotice(this, message + " " + detail);
    }

    private void Show(FileItem[] result, string? select)
    {
        Items.ItemsSource = result;
        if(_grouped)GroupByType(true);
        var match = select == null ? null : result.FirstOrDefault(i => FilesWindow.Same(i.Path, select));
        Items.SelectedItem = match;
        if (result.Length > 0) Items.ScrollIntoView(match ?? result[0]);
        Empty.Text = result.Length > 0 ? "" : Query.Text.Length != 0 ? "No matching names." :
            FileShares.IsServer(Folder) ? @"No visible shares. Try entering \\server\share directly." : "This folder has no visible items.";
        ShowSummary(result.Length);
    }

    private void ShowSummary(int count)
    {
        Summary.Text = $"{count:N0} {(count == 1 ? "item" : "items")}" +
            (FileShares.IsServer(Folder) ? "  ·  Open a shared folder to transfer files" : "") +
            (LegacyIds ? "  ·  FAT/exFAT · Recycle Bin unavailable" : "") +
            (_listing?.Truncated == true ? $"  ·  First {FileBrowser.Limit:N0} items only" : "") +
            (_listing?.Skipped > 0 ? $"  ·  {_listing.Skipped:N0} hidden or unavailable" : "");
    }

    private async Task Filter(bool delay)
    {
        if (_listing == null || _closed || _setting) return;
        StopSizes();
        _filter?.Cancel();
        using var job = new CancellationTokenSource();
        _filter = job;
        var token = job.Token;
        var data = _listing.Items;
        var term = Query.Text;
        var sort = _order;
        var sizes=sort=="Size" && _measured!=null
            ? new System.Collections.Generic.Dictionary<FileItem,FolderSize>(_measured,System.Collections.Generic.ReferenceEqualityComparer.Instance)
            : null;
        bool descending = _descending;
        var selected = Items.SelectedItems.Cast<FileItem>().Select(i => i.Path).ToArray();
        _host.Changed(this);
        try
        {
            if (delay) await Task.Delay(115, token);
            var filtered = await Task.Run(() => FileBrowser.Filter(data, term, sort, descending, token,sizes), token);
            if (!token.IsCancellationRequested && !_closed)
            {
                Show(filtered, null);
                SelectPaths(selected);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (FilesWindow.Expected(ex))
        {
            if (!token.IsCancellationRequested) _host.NavigationNotice(this, "Couldn’t filter this folder.");
        }
        finally
        {
            if (_filter == job) { _filter = null; _host.Changed(this); QueueSizes(); }
        }
    }

    private void SortClick(object sender, RoutedEventArgs e)
    {
        if (_load != null) return;
        string key = (string)((Button)sender).Tag;
        SetSort(key, key == _order ? !_descending : key == "Modified");
        _ = Filter(false);
    }

    private void SetSort(string key, bool descending)
    {
        _descending = descending;
        _order = key;
        foreach (var button in new[] { NameHeader, DateHeader, TypeHeader, SizeHeader })
        {
            string name = (string)button.Tag;
            button.Content = name == key ? name + (_descending ? "  ↓" : "  ↑") : name;
        }
    }

    internal void Search() { Query.Focus(); Query.SelectAll(); }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        Prompt.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearQuery.Visibility = Query.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_setting) _ = Filter(true);
    }

    private void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Query.Clear(); Items.Focus(); e.Handled = true; }
        if (e.Key is not (Key.Enter or Key.Down) || Loading || Items.Items.Count == 0) return;
        Items.SelectedIndex = 0;
        Items.ScrollIntoView(Selected);
        Items.UpdateLayout();
        (Items.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
        if (e.Key == Key.Enter && Selected is { } row &&
            (row.IsFolder || !Path.GetExtension(row.Name).Equals(".exe", StringComparison.OrdinalIgnoreCase)))
            _host.OpenSelected();
        e.Handled = true;
    }

    internal void EditAddress()
    {
        Address.Text = _history.Current ?? "";
        Address.Visibility = Visibility.Visible;
        Crumbs.Visibility = Visibility.Collapsed;
        Address.Focus();
        Address.SelectAll();
    }

    private void EditPath(object sender, RoutedEventArgs e) => EditAddress();
    private void EndEditing(object sender, KeyboardFocusChangedEventArgs e)
    {
        Address.Visibility = Visibility.Collapsed;
        Crumbs.Visibility = Visibility.Visible;
    }

    private void AddressKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        string input = Address.Text.Trim();
        Crumbs.Visibility = Visibility.Visible;
        Location.Focus();
        if (e.Key == Key.Enter) _ = Navigate(input);
    }

    internal void Travel(int direction)
    {
        if (direction < 0 && _history.Back is string back) _ = Navigate(back, history: -1);
        if (direction > 0 && _history.Forward is string forward) _ = Navigate(forward, history: 1);
        if (direction == 0 && Folder != null && FileBrowser.Parent(Folder) is string parent) _ = Navigate(parent, Folder);
    }
    internal void RefreshVisibility()
    {
        if (!_host.ShowHidden && _listing is { } listing && listing.Items.Any(row => row.Hidden))
        {
            _listing = listing with { Items = listing.Items.Where(row => !row.Hidden).ToArray() };
            Items.ItemsSource = Items.Items.Cast<FileItem>().Where(row => !row.Hidden).ToArray();
        }
        Reload();
    }
    internal void Reload() { if (_history.Current is { } path) _ = Navigate(path, Selected?.Path, refresh: true); }
    private void ClearSearch(object sender, RoutedEventArgs e) { Query.Clear(); Query.Focus(); }
    private void SearchTree(object sender, RoutedEventArgs e) { _host.ActivatePane(this); _host.SearchSubfolders(); }
    private void BackClick(object sender, RoutedEventArgs e) => Travel(-1);
    private void ForwardClick(object sender, RoutedEventArgs e) => Travel(1);
    private void UpClick(object sender, RoutedEventArgs e) => Travel(0);
    private void RefreshClick(object sender, RoutedEventArgs e) { _host.RefreshSpace(); Reload(); }
    private void FavouriteClick(object sender, RoutedEventArgs e) { if (Folder != null) _host.ToggleFavourite(Folder); }
    private void SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_setting) _host.Changed(this); }

    private FileItem? Hit(DependencyObject source) =>
        (ItemsControl.ContainerFromElement(Items, source) as ListBoxItem)?.DataContext as FileItem;

    private void ItemDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || Hit((DependencyObject)e.OriginalSource) is not { } row || row != Selected) return;
        e.Handled = true;
        _host.OpenSelected();
    }

    private void SelectAtPointer(object sender, MouseButtonEventArgs e)
    {
        var row = Hit((DependencyObject)e.OriginalSource);
        if (row != null && Items.SelectedItems.Contains(row)) return;
        Items.UnselectAll();
        Items.SelectedItem = row;
    }
    private void OpenMenu(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        _host.ActivatePane(this);
        _host.ShowMenu(Items, true, e.OriginalSource is DependencyObject source ? Hit(source) : null);
    }

    public void Dispose()
    {
        _closed = true;
        StopWatching();
        StopSizes(clear:true);
        _load?.Cancel();
        _filter?.Cancel();
    }
}
