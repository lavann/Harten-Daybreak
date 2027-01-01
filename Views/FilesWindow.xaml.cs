using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class FilesWindow : Window
{
    private sealed class Page(FilePane first)
    {
        internal FilePane First = first;
        internal FilePane? Second;
        internal FilePane Active = first;
        internal readonly TextBlock Label = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        internal readonly Border Header = new() { CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 4, 0), BorderThickness = new Thickness(1) };
        internal IEnumerable<FilePane> Panes()
        {
            yield return First;
            if (Second != null) yield return Second;
        }
    }

    private readonly List<Page> _pages = [];
    private Page _current = null!;
    private FilePane Current => _current.Active;
    private FilePane? Other => Current == _current.First ? _current.Second : _current.First;
    private readonly bool _shell;
    private bool _closed, _placesHidden, _drawer, _writing;
    private int _viewMode;
    internal int DefaultView=>_viewMode;
    internal string? FolderSettings=>PrivateSearch?null:_sizeSettings;
    private bool _largeThumbnails => _current==null ? _viewMode==2 : Current.CaptureView().Mode==2;
    private FilePane? _navigationNotice;
    internal bool Writing => _writing || _transferring;
    internal string StartFolder { get; }
    private readonly string _home;
    internal FileFavourites Favourites { get; }
    internal string? InitialSelection { get; init; }
    internal static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    internal static string LabelFor(string path) => FileShares.LabelFor(path);
    internal static bool Expected(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException or
        ArgumentException or InvalidOperationException or ExternalException or NotSupportedException or System.Security.SecurityException
        or Win32Exception or TimeoutException or OverflowException;

    internal FilesWindow(bool shell, string? folder = null)
    {
        _shell = shell;
        InitializeComponent();
        Activated+=(_,_)=>ClipboardUpdate();
        PreviewMouseWheel+=(_,e)=>{
            if(_current==null || Overlay.IsVisible || Keyboard.Modifiers!=ModifierKeys.Control || !Panes.IsMouseOver)return;
            e.Handled=true;
            SetView(Math.Clamp(Current.CaptureView().Mode+Math.Sign(e.Delta),0,2));
        };
        Overlay.IsVisibleChanged+=(_,_)=>{
            if(!_closed && _current!=null && !Overlay.IsVisible)
                foreach(var pane in _current.Panes())pane.ResumeRefresh();
        };
        PreviewMouseDown+=(_,e)=>{
            if(_current==null || Overlay.IsVisible || Current.Loading)return;
            if(e.ChangedButton==System.Windows.Input.MouseButton.XButton1)Current.Travel(-1);
            else if(e.ChangedButton==System.Windows.Input.MouseButton.XButton2)Current.Travel(1);
            else return;
            e.Handled=true;
        };
        Input.TextChanged += (_, _) => _nameChanged?.Invoke(Input.Text);
        Plan.SelectionChanged += (_, _) =>
        {
            if (_recycled != null) Confirm.IsEnabled = Plan.SelectedItems.Count > 0;
            if (_moveReview!=null)ReviewVersions.IsEnabled=Plan.SelectedItem is ReviewItem {Renamed:true};
        };
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        try { Favourites = new FileFavourites(shell ? null : Profile.Folder); }
        catch (Exception e) when (Expected(e))
        {
            Favourites = new FileFavourites(null);
            ShowNotice("Couldn’t load favourites. Changes will last for this window only.");
        }
        SourceInitialized+=SetupDevices;
        _home = LocalFolder(Environment.SpecialFolder.UserProfile) ?? Environment.SystemDirectory[..3];
        string? documents = LocalFolder(Environment.SpecialFolder.MyDocuments);
        StartFolder = folder ?? documents ?? _home;
        AddPlace(Places, _home, "Home", "\uE80F");
        AddPlace(Places, LocalFolder(Environment.SpecialFolder.DesktopDirectory), "Desktop", "\uE7F4");
        AddPlace(Places, documents, "Documents", "\uE8A5");
        AddPlace(Places, Path.Combine(_home, "Downloads"), "Downloads", "\uE896");
        AddPlace(Places, LocalFolder(Environment.SpecialFolder.MyPictures), "Pictures", "\uEB9F");
        var cloudRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in new[] { "OneDriveConsumer", "OneDriveCommercial", "OneDrive" })
        {
            if (Environment.GetEnvironmentVariable(key) is not { Length: > 3 } root) continue;
            try
            {
                var local = FileBrowser.Normalize(root);
                if (cloudRoots.Add(local) && !FileShares.IsMapped(local))
                    AddPlace(Places, local, key == "OneDriveCommercial" ? "OneDrive · Work" : "OneDrive", "\uE753");
            }
            catch (Exception e) when (Expected(e)) { }
        }
        PaintSaved();
        SizeChanged += (_, _) => { Adapt(); SizePlan(); };
        TrackSpace();
        StateChanged+=(_,_)=>UpdateSizeWork();
        Closing += (_, e) =>
        {
            if (Writing) { e.Cancel = true; ShowNotice("Wait for the file operation to finish."); }
        };
        Closed += (_, _) =>
        {
            _closed = true;
            StopInspector();
            if(_diskSession.Files==this)_diskSession.Files=null;
            _tabRestore?.Cancel();
            _previewJob?.Cancel();
            foreach (var pane in _pages.SelectMany(tab => tab.Panes())) pane.Dispose();
        };
        Loaded += (_, _) => _opening ??= OpenFirstPage(folder == null);
    }

    private async Task OpenFirstPage(bool useFallback)
    {
        if (_closed || _pages.Count != 0) return;
        LoadSizeChoice();
        var tab = AddPage();
        _ = LoadDrives();
        // A saved path must never go through interactive share resolution.
        // RestoreSessionAsync supplies the first verified listing directly.
        if (SessionStart) { _sessionSeed = tab; return; }
        await tab.First.Navigate(StartFolder, InitialSelection);
        if (useFallback && !tab.First.Loading && tab.First.Folder == null && !_closed)
            await tab.First.Navigate(_home);
    }

    private static string? LocalFolder(Environment.SpecialFolder folder)
    {
        try
        {
            string path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
            return FileShares.IsMapped(path) ? null : FileBrowser.Normalize(path);
        }
        catch (Exception e) when (Expected(e)) { return null; }
    }

    private async Task LoadDrives()
    {
        try
        {
            var (drives, mapped) = await Task.Run(() =>
            {
                var remote = FileShares.MappedRoots();
                var local = DriveInfo.GetDrives().Where(d => !remote.Contains(d.Name, StringComparer.OrdinalIgnoreCase) &&
                    FileBrowser.Local(d.DriveType)).Select(d => d.Name).ToArray();
                return (local, remote);
            });
            if (_closed) return;
            Drives.Children.Clear();Mapped.Children.Clear();_meters.Clear();
            foreach (string drive in drives) AddPlace(Drives, drive, drive, "\uEDA2");
            RefreshSpace();
            foreach (string drive in mapped) AddPlace(Mapped, drive, drive, "\uE968");
            PaintPlaces();
        }
        catch (Exception ex) when (Expected(ex)) { if (!_closed) ShowNotice("Some local drives are unavailable."); }
    }

    internal void Reveal(string folder, string? file)
    {
        if (_closed || _writing || Overlay.IsVisible) return;
        foreach (var page in _pages)
        {
            var open = page.Panes().FirstOrDefault(p => Same(p.Folder, folder));
            if (open == null) continue;
            page.Active = open;
            SelectPage(page);
            _ = open.Navigate(folder, file);
            return;
        }
        NewPage(folder, file);
    }

    private void NewPage(string path, string? select = null)
    {
        if (_pages.Count >= FilesSession.Limit) { ShowNotice("Close a tab before opening more than 16."); return; }
        var page = AddPage();
        _ = page.First.Navigate(path, select);
    }

    private Page AddPage()
    {
        var page = new Page(new FilePane(this));
        page.First.SetThumbnails(_viewMode);
        DropTarget(page.Header, () => page.Active.Loading ? null : page.Active.Folder);
        var choose = new Button
        {
            Style = (Style)FindResource("Flat"), Height = 34, Padding = new Thickness(10, 0, 5, 0),
            MinWidth = 72, MaxWidth = 157, Content = page.Label
        };
        WireTab(page,choose);
        choose.Click += (_, _) => SelectPage(page);
        // WireTab owns one menu for both tab management and disk usage.
        var close = new Button
        {
            Style = (Style)FindResource("Icon"), Width = 26, MinWidth = 26, Height = 30, FontSize = 10,
            Content = "\uE711", Margin = new Thickness(0, 0, 3, 0), ToolTip = "Close tab (Ctrl+W)"
        };
        close.Click += (_, _) => ClosePage(page);
        page.Header.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { choose, close } };
        page.Header.MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; ClosePage(page); }
        };
        _pages.Add(page);
        Tabs.Children.Add(page.Header);
        SelectPage(page);
        return page;
    }

    private void ClosePage(Page page)
    {
        if (_writing || !_pages.Contains(page)) return;
        if (_pages.Count == 1) { Close(); return; }
        int index = _pages.IndexOf(page);
        if(page.Active.Folder is {} closedPath)
        {
            _recentTabs.Insert(0,closedPath);
            if(_recentTabs.Count>12)_recentTabs.RemoveAt(12);
        }
        _pages.Remove(page);
        Tabs.Children.Remove(page.Header);
        foreach (var pane in page.Panes()) pane.Dispose();
        if (_current == page) SelectPage(_pages[Math.Min(index, _pages.Count - 1)]);
    }

    private void SelectPage(Page page)
    {
        if (!_pages.Contains(page)) return;
        _current = page;
        LeftPane.Content = page.First;
        RightPane.Content = page.Second;
        foreach (var tab in _pages)
        {
            tab.Header.Background = tab == page ? Theme.Card : Brushes.Transparent;
            tab.Header.BorderBrush = tab == page ? Theme.Line : Brushes.Transparent;
            tab.Label.Foreground = tab == page ? Theme.Ink : Theme.Muted;
            tab.Label.FontWeight = tab == page ? FontWeights.SemiBold : FontWeights.Normal;
        }
        _drawer = false;
        Adapt();
        Changed(Current);
        Dispatcher.InvokeAsync(() => { if (!_closed && _current == page) page.Header.BringIntoView(); });
    }

    private void ToggleSplit()
    {
        if (_current.Second == null)
        {
            if (Current.Folder == null) return;
            string path = Current.Folder;
            _current.Second = new FilePane(this);
            _current.Second.SetThumbnails(_viewMode);
            _current.Active = _current.Second;
            SelectPage(_current);
            _ = Current.Navigate(path);
        }
        else
        {
            // Keep the focused folder and its history when returning to one pane.
            Other!.Dispose();
            _current.First = Current;
            _current.Second = null;
            RightPane.Content = null;
            SelectPage(_current);
        }
    }

    internal void ActivatePane(FilePane pane)
    {
        if (_closed || _current == null || !_current.Panes().Contains(pane)) return;
        if (_drawer) { _drawer = false; Adapt(); }
        if (Current == pane) return;
        _current.Active = pane;
        Changed(pane);
    }

    private bool Narrow => ActualWidth-(Inspector.Visibility==Visibility.Visible?Math.Clamp(ActualWidth*.30,175,425):0) < (_current?.Second == null ? 735 : 1020);
    private void Adapt()
    {
        Inspector.Width=Math.Clamp(ActualWidth*.30,175,425);
        bool split = _current?.Second != null;
        bool show = Narrow ? _drawer : !_placesHidden;
        SidebarSpace.Width = new GridLength(show && !Narrow ? 194 : 0);
        Sidebar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Sidebar.Background = Narrow ? Theme.Card : Theme.Surface;
        RightSpace.Width = split ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Gutter.Width = new GridLength(split ? 8 : 0);
        SplitButton.Background = split ? Theme.Hover : Theme.Soft;
        SplitButton.ToolTip = split ? "Keep active pane (Ctrl+F6)" : "Split view (Ctrl+F6)";
        SplitText.Text = split ? "Single view" : "Split view";
        ViewText.Visibility = SplitText.Visibility = NewFolderText.Visibility = TabText.Visibility =
            ActualWidth < 725 ? Visibility.Collapsed : Visibility.Visible;
        Actions.Visibility = ActualHeight < 298 ? Visibility.Collapsed : Visibility.Visible;
        Preview.Visibility = ActualWidth < 855 ? Visibility.Collapsed : Visibility.Visible;
        ArchiveButton.Visibility = ActualWidth < 740 ? Visibility.Collapsed : Visibility.Visible;
        InfoButton.Visibility = ActualWidth < 650 ? Visibility.Collapsed : Visibility.Visible;
        Workspace.Margin = ActualHeight < 300 ? new Thickness(5) : new Thickness(12, 10, 12, 8);
        Toolbar.Margin = new Thickness(0, 0, 0, ActualHeight < 300 ? 3 : 10);
    }

    internal void Changed(FilePane pane)
    {
        if (_closed || _current == null) return;
        pane.ResumeRefresh();
        var page = _pages.FirstOrDefault(t => t.Active == pane);
        if (page == null) return;
        page.Label.Text = pane.Caption;
        page.Header.ToolTip = pane.Folder;
        if (page != _current) return;
        if (_navigationNotice != null && _navigationNotice != pane) NavigationNotice(_navigationNotice, null);
        foreach (var p in page.Panes())
        {
            p.Frame.BorderBrush = p == pane && page.Second != null ? Theme.Accent : Theme.Line;
            p.UpdateButtons();
        }
        PaintPlaces();
        var row = pane.Selected;
        ThumbButton.Background=pane.CaptureView().Mode>0?Theme.Hover:Theme.Soft;
        UpdateInspector();
        bool ready = !pane.Loading && pane.Folder != null;
        int count = pane.SelectedCount;
        bool local = ready && !FileShares.IsShare(pane.Folder);
        bool writableShare=DesktopFiles && ready && FileShares.IsShare(pane.Folder) && !FileShares.IsServer(pane.Folder);
        NewFolder.IsEnabled = !Writing && (local || writableShare);
        SplitButton.IsEnabled = ready || page.Second != null;
        bool ordinary = count > 0 && !pane.Items.SelectedItems.Cast<FileItem>().Any(item => item.ViewOnly);
        bool shellSelection=ordinary || (DesktopFiles && count>0 &&
            pane.Items.SelectedItems.Cast<FileItem>().All(x=>!x.ViewOnly || (x.Cloud && !x.Hidden)));
        Rename.IsEnabled = !Writing && (local || (writableShare && count==1)) && ordinary;
        Move.IsEnabled = ready && ordinary && !FileShares.IsServer(pane.Folder) && (local || DesktopFiles) && !_transferring;
        Recycle.IsEnabled = local && ordinary && !pane.LegacyIds;
        Recycle.ToolTip = pane.LegacyIds || FileShares.IsShare(pane.Folder)
            ? "Recycle Bin unavailable here. Use Shift+Delete for permanent deletion."
            : "Move to Recycle Bin (Delete) · Delete permanently (Shift+Delete)";
        ToolTipService.SetShowOnDisabled(Recycle, pane.LegacyIds);
        Rename.Content = count > 1 ? "Rename all" : "Rename";
        bool server=FileShares.IsServer(pane.Folder);
        Copy.IsEnabled = ready && !server && shellSelection && !_transferring;
        Preview.IsEnabled = ready && count == 1 && row is { IsFolder: false };
        InfoButton.IsEnabled = ready && !server && count > 0;
        bool extract = count == 1 && row != null && CanExtract(row);
        ArchiveButton.IsEnabled = local && ordinary;
        ArchiveButton.Content = extract ? "Extract" : "Zip";
        ArchiveButton.ToolTip = extract ? "Extract to a new folder" : "Compress selection to ZIP";
        Paste.IsEnabled = ready && !server && HasPaste && !_transferring;
        UndoFile.IsEnabled = !Writing && _history.CanUndo;
        RedoFile.IsEnabled = !Writing && _history.CanRedo;
        if (!_writing)
        {
            UndoFile.ToolTip = $"Undo {_history.UndoLabel} (Ctrl+Z)";
            RedoFile.ToolTip = $"Redo {_history.RedoLabel} (Ctrl+Y)";
        }
        Status.Text = _writing ? "Working…" : _pending is { } pending ?
            $"{(pending.Move ? "Move" : "Copy")} {pending.Label} · Choose a folder and paste" :
            pane.Loading ? "Loading…" : count > 1 ? $"{count:N0} selected" : row?.Name ?? pane.Folder ?? "Choose a folder";
        Status.ToolTip = _pending?.Label ?? (count > 1 ? Status.Text : row?.Path ?? pane.Folder);
    }

    private void TogglePlaces(object sender, RoutedEventArgs e)
    {
        if (Narrow) _drawer = !_drawer;
        else _placesHidden = !_placesHidden;
        Adapt();
    }

    private void AddPlace(Panel group, string? path, string text, string glyph)
    {
        if (path == null) return;
        var icon = new TextBlock { Text = glyph, Style = (Style)FindResource("ToolGlyph"), Width = 26, Foreground = Theme.Accent };
        var label = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var button = new Button
        {
            Style = (Style)FindResource("Flat"), Tag = path, Height = 37, ToolTip = path,
            Content = new DockPanel { Children = { icon, label } }, Padding = new Thickness(10, 0, 6, 0)
        };
        AutomationProperties.SetName(button, text);
        button.Click += async (_, _) =>
        {
            _drawer = false;
            Adapt();
            var pane = Current;
            await pane.Navigate(path);
            // A focused sidebar button looks like a selected location even
            // after Windows rejected it. Never steal focus from a newer click.
            if (!_closed && pane == Current && button.IsKeyboardFocused && !pane.Loading)
                pane.Items.Focus();
        };
        if (group != Mapped) DropTarget(button, () => path);
        var menu = FileMenu();
        AddAction(menu, "Open in new tab", () => NewPage(path));
        if(group!=Mapped) AddSpaceAction(menu,path);
        if(group==Drives)
        {
            AddMeter(button,icon,label,path);
            AddAction(menu,"Refresh free space",RefreshSpace);
        }
        if(DesktopFiles && (group==Drives || group==Mapped))
        {
            AddAction(menu,"Drive properties…",()=>WindowsProperties(path));
            AddAction(menu,"Windows drive actions…",()=>DriveActions(path));
        }
        if (group == Saved) AddAction(menu, "Remove from favourites", () => ToggleFavourite(path));
        button.ContextMenu = menu;
        group.Children.Add(button);
    }

    private void PaintPlaces()
    {
        if (_current == null) return;
        foreach (var panel in new[] { Places, Saved, Drives, Mapped })
            foreach (var b in panel.Children.OfType<Button>())
                b.Background = Same((string)b.Tag, Current.Folder) ? Theme.Hover : Brushes.Transparent;
    }

    private void PaintSaved()
    {
        Saved.Children.Clear();
        foreach (string folder in Favourites.Paths) AddPlace(Saved, folder, LabelFor(folder), "\uE735");
        SavePrompt.Visibility = Saved.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PaintPlaces();
    }

    internal void ToggleFavourite(string folder)
    {
        if (FileShares.IsServer(folder)) return;
        try
        {
            Favourites.Toggle(folder);
            PaintSaved();
            foreach (var pane in _pages.SelectMany(page => page.Panes())) pane.UpdateButtons();
            if (_shell) ShowNotice("Shell favourites last until this file window closes.");
        }
        catch (Exception ex) when (Expected(ex)) { ShowNotice(ex.Message); }
    }

    internal void ShowNotice(string text)
    {
        _navigationNotice = null;
        NoticeBar.Visibility = Visibility.Visible;
        Notice.Text = text;
        Notice.ToolTip = text;
    }
    internal void NavigationNotice(FilePane pane, string? text)
    {
        if (text == null)
        {
            if (_navigationNotice != pane) return;
            _navigationNotice = null;
            NoticeBar.Visibility = Visibility.Collapsed;
            Notice.Text = "";
            Notice.ToolTip = null;
            return;
        }
        if (_closed || _current == null || Current != pane) return;
        // A folder result must not erase feedback for a file operation.
        if (_navigationNotice == null && NoticeBar.Visibility == Visibility.Visible)
        {
            pane.Summary.Text = text;
            return;
        }
        ShowNotice(text);
        _navigationNotice = pane;
    }
    private void DismissNotice(object sender, RoutedEventArgs e) => NoticeBar.Visibility = Visibility.Collapsed;
    private void NewTabClick(object sender, RoutedEventArgs e) => NewPage(Current.Folder ?? _home);
    private void SplitClick(object sender, RoutedEventArgs e) => ToggleSplit();
    private void ThumbClick(object sender, RoutedEventArgs e) => SetView(_largeThumbnails ? 0 : 2);

    private void ViewClick(object sender, RoutedEventArgs e)
    {
        if (_closed || _writing) return;
        var menu = FileMenu();
        void Mode(string name, int mode)
        {
            var option = AddAction(menu, name, () => SetView(mode));
            option.IsCheckable = true;
            option.IsChecked = mode == Current.CaptureView().Mode;
            if (option.Icon is TextBlock icon) icon.Text = option.IsChecked ? "\uE73E" : "";
        }
        Mode("Details", 0);
        Mode("Small thumbnails", 1);
        Mode("Large thumbnails", 2);
        AddAction(menu,"Preview pane",()=>ToggleInspector(false),shortcut:"Alt+P");
        AddAction(menu,"Details pane",()=>ToggleInspector(true),shortcut:"Alt+Shift+P");
        AddAction(menu,"Group by type",()=>Current.GroupByType(true));
        AddAction(menu,"Remove grouping",()=>Current.GroupByType(false));
        if(_sizeSettings is {} root && !PrivateSearch && Current.Folder is {} folder && !FileShares.IsServer(folder))
        {
            var pane=Current;
            void StoreFolder(bool save)
            {
                if(pane!=Current || !Same(folder,pane.Folder) || pane.Loading)return;
                try
                {
                    FolderView.Store(root,folder,save?pane.CaptureView():null);
                    ShowNotice(save?"Saved view for this folder.":"Folder view forgotten. Reopen to use the default.");
                }
                catch(Exception ex) when(Expected(ex)){ShowNotice(ex.Message);}
            }
            AddAction(menu,"Save view for this folder",()=>StoreFolder(true));
            AddAction(menu,"Forget folder view",()=>StoreFolder(false));
        }
        menu.Items.Add(new Separator());
        AddHiddenChoice(menu);
        AddSizeChoice(menu);
        menu.PlacementTarget = ThumbButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void SetView(int mode, bool save = true)
    {
        _viewMode = mode is 1 or 2 ? mode : 0;
        if(save && _current!=null)Current.SetThumbnails(_viewMode);
        else foreach(var pane in _pages.SelectMany(page=>page.Panes()))pane.SetThumbnails(_viewMode);
        ThumbButton.Background = _viewMode > 0 ? Theme.Hover : Theme.Soft;
        if (save) SaveView();
    }
    private void TabWheel(object sender, MouseWheelEventArgs e)
    {
        TabScroller.ScrollToHorizontalOffset(TabScroller.HorizontalOffset - Math.Sign(e.Delta) * 142);
        e.Handled = true;
    }
}
