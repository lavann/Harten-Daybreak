using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class SearchFoldersEditor : Window
{
    private sealed class Branch(string path, CheckBox? check, CheckBox? contents)
    {
        internal readonly string Path = path;
        internal readonly CheckBox? Check = check;
        internal readonly CheckBox? Contents = contents;
        internal bool Populated;
    }

    private readonly List<Branch> _branches = [];
    private readonly CancellationTokenSource _stop = new();
    private SearchFolders _draft;
    private string? _documents;
    private bool _closed;
    internal SearchFolders? Result { get; private set; }

    internal SearchFoldersEditor(Window owner, SearchFolders current)
    {
        InitializeComponent();
        if (owner.IsVisible) Owner = owner;
        ShowInTaskbar = Owner == null;
        if (Owner != null) WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        _draft = current with
        {
            Roots = current.Roots.ToArray(), Excluded = current.Excluded.ToArray(),
            ContentRoots = current.ContentRoots.ToArray(), ContentExcluded = current.ContentExcluded.ToArray()
        };
        Refresh();
        Folders.AddHandler(TreeViewItem.ExpandedEvent, new RoutedEventHandler(Expand));
        Loaded += Discover;
        Closed += (_, _) => { _closed = true; _stop.Cancel(); _stop.Dispose(); };
    }

    private void AdaptHeight(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Height < 390;
        Intro.Text = compact ? "Select Names first. Contents is optional and searches supported files in memory." :
            "Select Names first. Contents is optional and searches supported files in memory. Choices include subfolders. A dash means a partial selection.";
        Limits.ToolTip = Limits.Text;
        Limits.TextTrimming = TextTrimming.CharacterEllipsis;
        Limits.MaxHeight = compact ? 36 : double.PositiveInfinity;
    }

    private static bool Unavailable(Exception e) => e is IOException or UnauthorizedAccessException or
        SecurityException or ArgumentException or NotSupportedException or COMException;

    // Resolve the Windows Downloads known folder even if it has been relocated.
    private static string? Downloads()
    {
        var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        int hr = SHGetKnownFolderPath(in downloads, 0x4000, 0, out var ptr); // KF_FLAG_DONT_VERIFY
        try { return hr == 0 ? Marshal.PtrToStringUni(ptr) : null; }
        finally { Marshal.FreeCoTaskMem(ptr); }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);

    private async void Discover(object sender, RoutedEventArgs e)
    {
        Loaded -= Discover;
        try
        {
            var locations = await Task.Run(() =>
            {
                string? Known(string? path) => SearchFolders.Canonical(path, out var full) && FileInventory.SafeRoot(full)
                    ? full : null;
                var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                    .Select(d => d.Name).ToArray();
                return (Documents: Known(SearchFolders.Documents()),
                    Desktop: Known(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory,
                        Environment.SpecialFolderOption.DoNotVerify)), Downloads: Known(Downloads()), Drives: drives);
            });
            if (!_closed) Populate(locations.Documents, locations.Desktop, locations.Downloads, locations.Drives);
        }
        catch (Exception ex) when (Unavailable(ex))
        {
            if (!_closed) Loading.Text = "Locations unavailable. Use Browse to choose folders.";
        }
    }

    private void Populate(string? documents, string? desktop, string? downloads, string[] drives)
    {
        _documents = documents;
        DefaultButton.IsEnabled = documents != null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, title) in new[] { (documents, "Documents"), (desktop, "Desktop"), (downloads, "Downloads") })
        {
            if (path == null || !seen.Add(path)) continue;
            var item = CreateBranch(path, title, false);
            Folders.Items.Add(item);
            if (path == documents && _draft.State(path) != false) item.IsExpanded = true;
        }
        foreach (string drive in drives)
            Folders.Items.Add(CreateBranch(drive, $"Local drive ({drive[..2]})", true));
        if (Folders.Items.Count == 0) Loading.Text = "No fixed drives available.";
        else Loading.Visibility = Visibility.Collapsed;
    }

    private TreeViewItem CreateBranch(string path, string name, bool drive)
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        CheckBox? Box() => drive ? null : new CheckBox
        {
            Style = (Style)FindResource("FolderCheck"), Focusable = false, IsTabStop = false,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Cursor = Cursors.Hand
        };
        var node = new Branch(path, Box(), Box());
        _branches.Add(node);
        var item = new TreeViewItem { Header = header, ToolTip = path, Tag = node, Padding = new Thickness(0) };
        AutomationProperties.SetName(item, name);
        AutomationProperties.SetHelpText(item, path);
        void AddCheck(CheckBox check, bool contents)
        {
            Grid.SetColumn(check, contents ? 2 : 1);
            AutomationProperties.SetName(check, $"Search {(contents ? "contents" : "names")} in {name}");
            AutomationProperties.SetAcceleratorKey(check, contents ? "Ctrl+Space" : "Space");
            ToolTipService.SetShowOnDisabled(check, true);
            check.Click += (_, e) =>
            {
                e.Handled = true;
                item.IsSelected = true;
                item.Focus();
                Toggle(node, contents);
            };
            header.Children.Add(check);
        }
        if (node.Check != null && node.Contents != null)
        {
            AddCheck(node.Check, false);
            AddCheck(node.Contents, true);
            Sync(node);
        }
        var label = new DockPanel();
        label.Children.Add(new TextBlock
        {
            Text = drive ? "\uEDA2" : "\uE8B7", FontSize = 16,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = Theme.Accent,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0)
        });
        label.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = drive ? FontWeights.SemiBold : FontWeights.Normal });
        header.Children.Add(label);
        item.Items.Add(Message("Reading folders…"));
        return item;
    }

    private static TreeViewItem Message(string message) => new()
    {
        Header = new TextBlock { Text = message, Foreground = Theme.Muted, FontSize = 13 },
        Focusable = false, IsEnabled = false
    };

    private static (string[] Names, bool More) Children(Branch node, CancellationToken token)
    {
        const int max = 1024;
        if (node.Check == null ? new DriveInfo(node.Path).DriveType != DriveType.Fixed : !FileInventory.SafeRoot(node.Path))
            throw new IOException();
        var options = new EnumerationOptions { IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint | FileAttributes.Offline };
        var names = new List<string>();
        foreach (var child in new DirectoryInfo(node.Path).EnumerateDirectories("*", options))
        {
            token.ThrowIfCancellationRequested();
            if (FileInventory.ExcludedAttributes(child.Attributes) || FileInventory.ExcludedDirectory(child.Name)) continue;
            if (names.Count == max) return (names.Order(StringComparer.CurrentCultureIgnoreCase).ToArray(), true);
            names.Add(child.Name);
        }
        return (names.Order(StringComparer.CurrentCultureIgnoreCase).ToArray(), false);
    }

    private async void Expand(object sender, RoutedEventArgs e)
    {
        if (_closed || e.OriginalSource is not TreeViewItem { Tag: Branch node } item || node.Populated) return;
        node.Populated = true;
        var token = _stop.Token;
        try
        {
            var children = await Task.Run(() => Children(node, token), token);
            if (_closed) return;
            item.Items.Clear();
            foreach (var name in children.Names)
            {
                var child = CreateBranch(Path.Combine(node.Path, name), name, false);
                // Indent the expander only, keeping both check columns aligned.
                child.Padding = new Thickness(Math.Min(84, item.Padding.Left + 14), 0, 0, 0);
                item.Items.Add(child);
            }
            if (children.More) item.Items.Add(Message("Showing 1,024 folders. Use Browse for others."));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (Unavailable(ex))
        {
            if (_closed) return;
            item.Items.Clear();
            item.Items.Add(Message("Folder unavailable."));
            node.Populated = false;
        }
    }

    private void FolderKeys(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Control) ||
            Folders.SelectedItem is not TreeViewItem { Tag: Branch node }) return;
        e.Handled = true;
        if (!e.IsRepeat && node.Check != null) Toggle(node, Keyboard.Modifiers == ModifierKeys.Control);
    }

    private void Sync(Branch node)
    {
        if (node.Check == null || node.Contents == null) return;
        node.Check.IsChecked = _draft.State(node.Path);
        node.Check.IsEnabled = !_draft.Blocked(node.Path);
        node.Check.ToolTip = !node.Check.IsEnabled ? "Select the excluded parent first." :
            node.Check.IsChecked == null ? "Include this folder and all its subfolders." : node.Path;
        node.Contents.IsChecked = _draft.ContentState(node.Path);
        node.Contents.IsEnabled = _draft.CanSelectContent(node.Path);
        node.Contents.ToolTip = !node.Contents.IsEnabled ? "Select Names here and include any excluded parent first." :
            _draft.ContentSelected(node.Path) ? "Turn off contents in this folder and its subfolders." :
            "Search the contents of supported files in this folder and included subfolders.";
    }

    private void Toggle(Branch node, bool contents)
    {
        try
        {
            if (contents && !_draft.CanSelectContent(node.Path))
                throw new InvalidDataException("Select Names here and include any excluded parent first.");
            _draft = contents ? _draft.SelectContent(node.Path, !_draft.ContentSelected(node.Path))
                              : _draft.Select(node.Path, _draft.State(node.Path) != true);
            Refresh();
        }
        catch (InvalidDataException error) { Sync(node); Warn(error.Message); }
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new OpenFolderDialog { Title = "Select search folders", Multiselect = true, AddToRecent = false };
            if (picker.ShowDialog(this) != true) return;
            var next = _draft;
            foreach (var path in picker.FolderNames.OrderBy(path => path.Length))
            {
                if (!SearchFolders.Canonical(path, out var full) || !FileInventory.SafeRoot(full))
                {
                    Warn("Choose available folders on a fixed drive, below the drive root. No folders were added.");
                    return;
                }
                next = next.Select(full, true);
            }
            _draft = next;
            Refresh();
        }
        catch (InvalidDataException error) { Warn(error.Message); }
        catch (Exception error) when (Unavailable(error)) { Warn("Couldn’t read the selected folders. Try again."); }
    }

    private void ClearAll(object sender, RoutedEventArgs e)
    {
        _draft = _draft.NamesOnly();
        Refresh();
    }

    private void UseDocuments(object sender, RoutedEventArgs e)
    {
        if (_documents == null) return;
        _draft = _draft.NamesOnly(_documents);
        Refresh();
        if (Folders.Items[0] is TreeViewItem item)
        {
            item.IsExpanded = item.IsSelected = true;
            item.BringIntoView();
        }
    }

    private void Refresh()
    {
        Notice.Visibility = Visibility.Collapsed;
        foreach (var branch in _branches) Sync(branch);
        Paths.Children.Clear();
        void PathsFor(string[] roots, string[] exclusions, bool contents)
        {
            foreach (var root in roots)
            {
                AddPath(root, true, contents);
                foreach (var path in exclusions.Where(p => p.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)))
                    AddPath(path, false, contents);
            }
        }
        PathsFor(_draft.Roots, _draft.Excluded, false);
        PathsFor(_draft.ContentRoots, _draft.ContentExcluded, true);
        Count.Text = $"Names {_draft.Roots.Length}  ·  Contents {_draft.ContentRoots.Length}";
        Count.ToolTip = "Up to 32 selected folders and 128 subfolder exclusions in each column.";
        ClearButton.IsEnabled = _draft.Roots.Length > 0;
        Empty.Visibility = ClearButton.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AddPath(string path, bool included, bool contents)
    {
        var row = new DockPanel { Margin = new Thickness(6, 1, 2, 1) };
        string label = contents ? included ? "Contents" : "Skip contents" : included ? "Names" : "Skip names";
        var button = new Button
        {
            Content = included ? "Remove" : "Include", Style = (Style)FindResource("Small"),
            Background = Brushes.Transparent, Foreground = Theme.Accent, Height = 28, TabIndex = 5,
            IsEnabled = !contents || included || _draft.CanSelectContent(path)
        };
        string mode = contents ? "contents" : "names";
        AutomationProperties.SetName(button, $"{button.Content} {mode} for {path}");
        button.ToolTip = !button.IsEnabled ? "Include names for this folder first." : $"{button.Content} {mode} for {path}";
        ToolTipService.SetShowOnDisabled(button, true);
        button.Click += (_, _) =>
        {
            if (!button.IsEnabled || row.Parent != Paths) return;
            try
            {
                _draft = contents ? _draft.SelectContent(path, !included) : _draft.Select(path, !included);
                Refresh();
            }
            catch (InvalidDataException error) { Warn(error.Message); }
        };
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(new TextBlock
        {
            Text = label, Width = 93, FontSize = 12, FontWeight = FontWeights.SemiBold,
            Foreground = included ? Theme.Positive : Theme.Warning, VerticalAlignment = VerticalAlignment.Center
        });
        row.Children.Add(new TextBlock { Text = path, ToolTip = path, TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        Paths.Children.Add(row);
    }

    private void Warn(string message)
    {
        Notice.Text = message;
        Notice.Visibility = Visibility.Visible;
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        Result = _draft;
        DialogResult = true;
    }
}
