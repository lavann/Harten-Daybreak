using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Daybreak;

internal sealed partial class FilesWindow
{
    private sealed record Transfer(FileItem Item, bool Move);
    private Transfer? _pending;
    private Action<string>? _accept;
    private int _dialog;
    internal event Action<string, string>? OperationFinished;

    private static SearchFile Entry(FileItem item) =>
        new(Path.GetDirectoryName(item.Path)!, item.Path, item.ModifiedUtc, item.Size)
            { FileId = item.FileId, Volume = item.Volume };

    internal async void OpenSelected()
    {
        if (_closed || _writing || Current.Loading || Current.Selected is not { } row) return;
        if (row.IsFolder) { await Current.Navigate(row.Path); return; }
        var file = Entry(row);
        if (_shell || !FileResults.CanOpen(file)) { await PreviewFile(row); return; }
        var pane = Current;
        try
        {
            bool current = await Task.Run(() => FileBrowser.IsCurrent(row));
            if (_closed || pane != Current || pane.Selected != row || pane.Loading || Overlay.IsVisible) return;
            if (!current) { ShowNotice("File changed or unavailable for opening. Refresh and try again."); return; }
            using var process = Process.Start(new ProcessStartInfo(file.FullPath) { UseShellExecute = true, Verb = "open" });
        }
        catch (Exception e) when (Expected(e)) { ShowNotice("Couldn’t open this file with its default application."); }
    }

    private void ShowDialogCard(string title, string description, string? name, string? action, Action<string>? accept)
    {
        _dialog++;
        _accept = accept;
        bool preview = accept == null;
        Dialog.MaxWidth = preview ? 760 : 480;
        Dialog.VerticalAlignment = preview ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        DialogTitle.Text = title;
        Explanation.Text = description;
        Explanation.ToolTip = description;
        Input.IsReadOnly = preview;
        Input.AcceptsReturn = preview;
        Input.TextWrapping = preview ? TextWrapping.Wrap : TextWrapping.NoWrap;
        Input.VerticalScrollBarVisibility = preview ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        Input.MaxLength = preview ? 0 : 255;
        Input.Text = name ?? "";
        Input.Visibility = name == null ? Visibility.Collapsed : Visibility.Visible;
        Input.VerticalContentAlignment = preview ? VerticalAlignment.Top : VerticalAlignment.Center;
        AutomationProperties.SetName(Input, preview ? "File preview" : title);
        Cancel.Content = preview ? "Close" : "Cancel";
        Confirm.Visibility = preview ? Visibility.Collapsed : Visibility.Visible;
        Confirm.Content = action;
        Workspace.IsEnabled = false;
        Overlay.Visibility = Visibility.Visible;
        if (name != null && !preview)
        {
            Input.Focus();
            Input.SelectAll();
        }
        else Cancel.Focus();
    }

    private async Task PreviewFile(FileItem item)
    {
        string detail = $"{item.Type}   ·   {item.SizeLabel}   ·   {item.ModifiedLabel}";
        ShowDialogCard(item.Name, detail, "Reading preview…", null, null);
        int id = _dialog;
        // Explicit one-file preview. Never modify the saved content-search scope or index.
        try
        {
            string? body = await Task.Run(() => FileBrowser.Preview(item, CancellationToken.None));
            if (_closed || id != _dialog) return;
            Input.Text = body ?? "No text preview available. Preview supports small local text files and selected documents.";
            Input.ScrollToHome();
        }
        catch (Exception ex) when (Expected(ex)) { if (id == _dialog) Input.Text = "Preview unavailable."; }
    }

    private void DismissCard()
    {
        _dialog++;
        _accept = null;
        Input.Text = "";
        Overlay.Visibility = Visibility.Collapsed;
        Workspace.IsEnabled = true;
        Current.Items.Focus();
    }

    private void CancelClick(object sender, RoutedEventArgs e) => DismissCard();
    private void ConfirmClick(object sender, RoutedEventArgs e)
    {
        var accept = _accept;
        string value = Input.Text;
        if (accept == null || _writing) return;
        DismissCard();
        accept(value);
    }

    private void CreateClick(object sender, RoutedEventArgs e)
    {
        if (Current.Folder is not string directory || !NewFolder.IsEnabled) return;
        ShowDialogCard("New folder", directory, "New folder", "Create",
            name => Change(() => FileOperations.CreateFolder(directory, name), directory));
    }

    private void RenameClick(object sender, RoutedEventArgs e)
    {
        if (Current.Selected is not { } item || Current.Folder is not string directory || !Rename.IsEnabled) return;
        ShowDialogCard("Rename", item.Path, item.Name, "Rename", name =>
            Change(() => FileOperations.Rename(item, name), directory, original: item));
        int dot = item.Name.LastIndexOf('.');
        if (!item.IsFolder && dot > 0) Input.Select(0, dot);
    }

    private void CopyClick(object sender, RoutedEventArgs e) => Prepare(false);
    private void MoveClick(object sender, RoutedEventArgs e) => Prepare(true);
    private void PreviewClick(object sender, RoutedEventArgs e)
    {
        if (Current.Selected is { IsFolder: false } file && Preview.IsEnabled) _ = PreviewFile(file);
    }

    private void Prepare(bool move)
    {
        if (Current.Selected is not { } item || Current.Loading || (!move && item.IsFolder)) return;
        _pending = new Transfer(item, move);
        Changed(Current);
    }

    private void PasteClick(object sender, RoutedEventArgs e)
    {
        if (_pending != null && Paste.IsEnabled) TransferTo(_pending, Current);
    }

    private void TransferTo(Transfer pending, FilePane destination)
    {
        if (destination.Folder is not string directory || destination.Loading) return;
        var item = pending.Item;
        string action = pending.Move ? "Move" : "Copy";
        ShowDialogCard($"{action} {item.Name}?", "To " + directory + "\nFrom " + Path.GetDirectoryName(item.Path), null, action,
            _ => Change(() => pending.Move ? FileOperations.Move(item, directory) : FileOperations.Copy(item, directory),
                directory, pending.Move ? item : null, pending));
    }

    private async void Change(Func<string> operation, string destination, FileItem? original = null, Transfer? transfer = null)
    {
        if (_writing || _closed) return;
        _writing = true;
        Workspace.IsEnabled = false;
        NoticeBar.Visibility = Visibility.Collapsed;
        Changed(Current);
        try
        {
            string result = await Task.Run(operation);
            if (_closed) return;
            if (_pending == transfer || _pending?.Item == original) _pending = null;
            // Update all open views of the source and destination, including inactive tabs.
            var updates = new List<Task>();
            foreach (var pane in _pages.SelectMany(t => t.Panes()))
            {
                if (pane.Folder is not string folder) continue;
                if (original?.IsFolder == true) pane.Relocate(original.Path, result);
                if (Same(folder, destination)) updates.Add(pane.Navigate(destination, result));
                else if (original != null && Same(folder, Path.GetDirectoryName(original.Path))) updates.Add(pane.Navigate(folder));
                else if (original?.IsFolder == true && (Same(folder, original.Path) ||
                    folder.StartsWith(original.Path + "\\", StringComparison.OrdinalIgnoreCase)))
                    updates.Add(pane.Navigate(result + folder[original.Path.Length..]));
            }
            await Task.WhenAll(updates);
            string action = transfer?.Move == true ? "moved" : transfer != null ? "copied" :
                original != null ? "renamed" : "created";
            OperationFinished?.Invoke("file-" + action, action == "created" ? "New folder created." : $"Item {action} successfully.");
        }
        catch (Exception ex) when (Expected(ex))
        {
            if (!_closed)
            {
                ShowNotice(ex.Message);
                OperationFinished?.Invoke("file-error", "A file operation failed. Check Daybreak Files for details.");
            }
        }
        finally
        {
            _writing = false;
            if (!_closed) { Workspace.IsEnabled = true; Changed(Current); Current.Items.Focus(); }
        }
    }

    private static void AddAction(ContextMenu menu, string name, Action action, bool enabled = true, string shortcut = "")
    {
        var entry = new MenuItem { Header = name, InputGestureText = shortcut, IsEnabled = enabled, MinHeight = 32 };
        entry.Click += (_, _) => action();
        menu.Items.Add(entry);
    }

    private void CopyPath()
    {
        string? path = Current.Selected?.Path ?? Current.Folder;
        if (path == null) return;
        try { Clipboard.SetText(path); Status.Text = "Path copied"; }
        catch (Exception e) when (Expected(e)) { ShowNotice("Clipboard unavailable. Please try again."); }
    }

    private void MenuClick(object sender, RoutedEventArgs e) => ShowMenu(MenuButton, false);
    internal void ShowMenu(FrameworkElement target, bool pointer)
    {
        if (_closed || _writing || Current.Loading) return;
        var menu = new ContextMenu
        {
            PlacementTarget = target, Background = Theme.Card, Foreground = Theme.Ink,
            Placement = pointer ? PlacementMode.MousePoint : PlacementMode.Bottom
        };
        var row = Current.Selected;
        if (row != null)
        {
            AddAction(menu, _shell && !row.IsFolder ? "Preview" : "Open", OpenSelected, shortcut: "Enter");
            if (row.IsFolder) AddAction(menu, "Open in new tab", () => NewPage(row.Path));
            else if (!_shell) AddAction(menu, "Quick preview", () => _ = PreviewFile(row), shortcut: "Space");
            AddAction(menu, "Rename…", () => RenameClick(this, new()), Rename.IsEnabled, "F2");
            if (Other is { Folder: not null } other && !Same(other.Folder, Current.Folder))
            {
                if (!row.IsFolder) AddAction(menu, "Copy to other pane…", () => TransferTo(new(row, false), other));
                AddAction(menu, "Move to other pane…", () => TransferTo(new(row, true), other));
            }
            AddAction(menu, "Copy file", () => Prepare(false), !row.IsFolder, "Ctrl+C");
            AddAction(menu, "Move item", () => Prepare(true), shortcut: "Ctrl+X");
        }
        if (_pending != null)
        {
            AddAction(menu, "Paste here…", () => PasteClick(this, new()), Paste.IsEnabled, "Ctrl+V");
            AddAction(menu, "Cancel transfer", () => { _pending = null; Changed(Current); }, shortcut: "Esc");
        }
        AddAction(menu, "Copy path", CopyPath, Current.Folder != null, "Ctrl+Shift+C");
        AddAction(menu, "New folder…", () => CreateClick(this, new()), NewFolder.IsEnabled, "Ctrl+Shift+N");
        AddAction(menu, "Edit address", Current.EditAddress, shortcut: "Ctrl+L");
        AddAction(menu, "Refresh", Current.Reload, Current.Folder != null, "F5");
        menu.IsOpen = true;
    }

    private void Keys(object sender, KeyEventArgs e)
    {
        if (e.Handled || _current == null || _closed || _writing) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Overlay.Visibility == Visibility.Visible)
        {
            if (key == Key.Escape) { DismissCard(); e.Handled = true; }
            else if (key == Key.Enter && !Cancel.IsKeyboardFocused && _accept != null && !e.IsRepeat)
            { ConfirmClick(this, new()); e.Handled = true; }
            return;
        }

        bool text = Keyboard.FocusedElement is TextBox;
        var modifiers = Keyboard.Modifiers;
        if (modifiers == ModifierKeys.Control && key == Key.L) Current.EditAddress();
        else if (modifiers == ModifierKeys.Control && key == Key.F) Current.Search();
        else if (modifiers == ModifierKeys.Control && key == Key.T) NewPage(Current.Folder ?? _home);
        else if (modifiers == ModifierKeys.Control && key == Key.W) ClosePage(_current);
        else if ((modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) && key == Key.Tab)
        {
            int step = modifiers == ModifierKeys.Control ? 1 : -1;
            SelectPage(_pages[(_pages.IndexOf(_current) + _pages.Count + step) % _pages.Count]);
        }
        else if (modifiers == ModifierKeys.Alt && key == Key.Left) Current.Travel(-1);
        else if (modifiers == ModifierKeys.Alt && key == Key.Right) Current.Travel(1);
        else if (modifiers == ModifierKeys.Alt && key == Key.Up) Current.Travel(0);
        else if (modifiers == ModifierKeys.None && key == Key.F5) Current.Reload();
        else if (modifiers == ModifierKeys.None && key == Key.F6) ToggleSplit();
        else if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.N) CreateClick(this, new());
        else if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.C) CopyPath();
        else if (text) return;
        else if (modifiers == ModifierKeys.Control && key == Key.C) Prepare(false);
        else if (modifiers == ModifierKeys.Control && key == Key.X) Prepare(true);
        else if (modifiers == ModifierKeys.Control && key == Key.V) PasteClick(this, new());
        else if (modifiers != ModifierKeys.None) return;
        else if (key == Key.F2) RenameClick(this, new());
        else if (key == Key.Escape)
        {
            _drawer = false;
            _pending = null;
            NoticeBar.Visibility = Visibility.Collapsed;
            Adapt();
            Changed(Current);
        }
        else if (!Current.Items.IsKeyboardFocusWithin) return;
        else if (key == Key.Enter && !e.IsRepeat) OpenSelected();
        else if (key == Key.Space) PreviewClick(this, new());
        else if (key == Key.Back) Current.Travel(0);
        else return;
        e.Handled = true;
    }
}
