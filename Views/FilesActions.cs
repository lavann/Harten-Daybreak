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
    private sealed record Transfer(FileItem[] Rows, bool Move)
    {
        internal string Label => Rows.Length == 1 ? Rows[0].Name : CountLabel(Rows.Length);
    }

    private readonly FileBatch _history = new();
    private Transfer? _pending;
    internal event Action<string, string>? OperationFinished;
    internal Func<bool>? DesktopActive { get; set; }
    private bool PreviewOnly => _shell && DesktopActive?.Invoke()!=true;

    private bool CanExtract(FileItem row) =>
        !row.ViewOnly && FileArchive.CanExtract(row) && (!_shell || !FileArchive.RequiresHelper(row));

    private static string CountLabel(int count) => count == 1 ? "1 item" : $"{count:N0} items";
    private static SearchFile Entry(FileItem item) =>
        new(Path.GetDirectoryName(item.Path)!, item.Path, item.ModifiedUtc, item.Size)
            { FileId = item.FileId, Volume = item.Volume };

    internal void OpenSelected()=>OpenUsing("");
    private async void OpenUsing(string verb)
    {
        if (_closed || _writing || Current.Loading || Current.SelectedCount != 1 || Current.Selected is not { } row) return;
        if (row.IsFolder) { await Current.Navigate(row.Path); return; }
        var file = Entry(row);
        if (PreviewOnly || !FileResults.CanOpen(file, fromFiles:true)) { await PreviewFile(row); return; }
        var pane = Current;
        try
        {
            bool current = await Task.Run(() => row.ViewOnly && !row.OnShare
                ? FileInventory.CheckVisibleFile(row, default, default)
                : FileBrowser.IsCurrent(row)).WaitAsync(TimeSpan.FromSeconds(15));
            if (_closed || _writing || pane != Current || pane.SelectedCount != 1 || pane.Selected != row || pane.Loading || Overlay.IsVisible) return;
            if (!current) { ShowNotice("File changed or unavailable for opening. Refresh and try again."); return; }
            if (PreviewOnly) return;
            if(verb=="choose"){ChooseHandler(row.Path);return;}
            var launch = new ProcessStartInfo(file.FullPath) { UseShellExecute = true, Verb = verb };
            if (Path.GetExtension(row.Name).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                launch.WorkingDirectory = Path.GetDirectoryName(file.FullPath)!;
            using var process = Process.Start(launch);
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { ShowNotice("Opening cancelled."); }
        catch (System.ComponentModel.Win32Exception e) { ShowNotice($"Windows couldn’t open {row.Name}. {e.Message}"); }
        catch (Exception e) when (Expected(e)) { ShowNotice("Couldn’t open this file with its default application."); }
    }

    // Use the drive information already returned by the listing. Never probe
    // removable media synchronously on the UI thread.
    private bool KnownFatDrive(string directory) =>
        _pages.SelectMany(page => page.Panes()).Any(pane => pane.LegacyIds &&
            pane.Folder is { } folder && Same(Path.GetPathRoot(folder), Path.GetPathRoot(directory)));

    private string CreationWarning(string directory) =>
        KnownFatDrive(directory) ? "\nThis operation cannot be undone on FAT or exFAT." : "";

    private void CreateClick(object sender, RoutedEventArgs e)
    {
        if (Current.Folder is not string directory || !NewFolder.IsEnabled) return;
        if(FileShares.IsShare(directory))
        {
            ShowDialogCard("New network folder",directory+" · No Daybreak Undo","New folder","Create",
                name=>Change("Create network folder",(token,_)=>FileShares.MakeDirectory(directory,name,token),directory));
            return;
        }
        ShowDialogCard("New folder", directory + CreationWarning(directory), "New folder", "Create",
            name => Change("New folder", (token, progress) => _history.CreateFolder(directory, name, token, progress), directory));
    }

    private void RenameClick(object sender, RoutedEventArgs e)
    {
        if (!Rename.IsEnabled || Current.Folder is not string directory || Current.Selected is not { } first) return;
        var rows = Current.Selection();
        if(first.OnShare)
        {
            ShowDialogCard("Rename network item",first.Path+" · No Daybreak Undo",first.Name,"Rename",
                name=>Change("Rename network item",(token,_)=>FileShares.RenameOne(first,name,token),directory,rows));
            return;
        }
        bool batch = rows.Length > 1;
        ShowDialogCard(batch ? $"Rename {CountLabel(rows.Length)}" : "Rename", batch ?
            "Enter a base name. Numbers follow the order shown. File extensions stay the same." : first.Path,
            batch ? "Project" : first.Name, "Rename",
            name => Change("Rename", (token, progress) => _history.Rename(rows, FileBatch.RenameSeries(rows, name), token, progress),
                directory, rows));
        if (batch)
        {
            _nameChanged = name =>
            {
                Confirm.IsEnabled = !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
                Plan.ItemsSource = Confirm.IsEnabled ? FileBatch.RenameSeries(rows, name)
                    .Select((leaf, index) => $"{rows[index].Name}   →   {leaf}").ToArray() : null;
                SizePlan();
            };
            _nameChanged(Input.Text);
        }
        else if (!first.IsFolder && first.Name.LastIndexOf('.') is int dot && dot > 0) Input.Select(0, dot);
    }

    private void DeleteClick(object sender, RoutedEventArgs e)
    {
        if (!Recycle.IsEnabled || Current.Folder is not string folder) return;
        var rows = Current.Selection();
        ShowDialogCard($"Move {CountLabel(rows.Length)} to the Recycle Bin?",
            "Restore these from the Recycle Bin if needed. Daybreak stops if Windows cannot recycle an item.",
            null, "Move to Recycle Bin", _ => Change("Recycle", (token, progress) => _history.Delete(rows, token, progress),
                folder, rows), rows.Select(item => item.Path).ToArray());
    }

    private const string PermanentAction="Delete permanently";
    private bool CanDeletePermanently()=>!_closed && !_writing && !Current.Loading &&
        Current.Folder!=null && !FileShares.IsServer(Current.Folder) && Current.SelectedCount>0 &&
        Current.Items.SelectedItems.Cast<FileItem>().All(FileBatch.CanPermanentlyDelete);

    private void PermanentClick()
    {
        if(!CanDeletePermanently() || Current.Folder is not string folder)
        {
            if(Current.SelectedCount>0)ShowNotice("Cannot permanently delete this selection. Check for share roots, links or cloud placeholders.");
            return;
        }
        var rows=Current.Selection();
        string what=rows.Length==1 ? $"“{rows[0].Name}”" : CountLabel(rows.Length);
        string detail=rows.Any(r=>r.IsFolder) ? "All contents, including hidden and read-only items, will be deleted." :
            "Read-only files are included.";
        ShowDialogCard($"Permanently delete {what}?",
            "No Recycle Bin or Undo. Deletion starts immediately. "+detail+(FileShares.IsShare(folder)?" This affects the network share.":""),
            null,PermanentAction,_=>Change(PermanentAction,(token,progress)=>_history.PermanentDelete(rows,token,progress),folder,rows),
            rows.Select(item=>item.Path).ToArray());
        Cancel.Focus();
    }

    private void ArchiveClick(object sender, RoutedEventArgs e)
    {
        if (!ArchiveButton.IsEnabled) return;
        if (Current.SelectedCount == 1 && Current.Selected is { } item && CanExtract(item)) Extract(item);
        else Compress();
    }

    private void Compress()
    {
        if (!ArchiveButton.IsEnabled || Current.Folder is not string folder) return;
        var rows = Current.Selection();
        string name = rows.Length > 1 ? "Archive" : rows[0].IsFolder ? rows[0].Name : Path.GetFileNameWithoutExtension(rows[0].Name);
        ShowDialogCard("Compress to ZIP", $"Save {CountLabel(rows.Length)} in a new ZIP in {folder}" + CreationWarning(folder), name + ".zip", "Create ZIP",
            leaf => Change("Compress", (token, progress) => _history.RegisterCreated(
                new[] { FileArchive.Create(rows, folder, leaf, token, progress) }), folder),
            rows.Select(i => i.Name).ToArray());
        Input.Select(0, name.Length);
    }

    private void Extract(FileItem item)
    {
        if (!CanExtract(item) || Current.Folder is not string folder || Current.Selected != item) return;
        ShowDialogCard("Extract archive", $"Extract {item.Name} into a new folder in {folder}" + CreationWarning(folder), FileArchive.FolderName(item), "Extract",
            leaf => Change("Extract", (token, progress) => _history.RegisterCreated(
                new[] { FileArchive.Extract(item, folder, leaf, token, progress) }), folder));
    }

    private void UndoClick(object sender, RoutedEventArgs e) => Replay(false);
    private void RedoClick(object sender, RoutedEventArgs e) => Replay(true);
    private void Replay(bool redo)
    {
        if (Writing || (redo ? !_history.CanRedo : !_history.CanUndo)) return;
        string action = redo ? "Redo" : "Undo";
        string label = redo ? _history.RedoLabel : _history.UndoLabel;
        string detail = label == "Move" ? "Across drives, Daybreak restores one copy and recycles the other after verification." :
            (redo && label == "Recycle") || (!redo && label is "Copy" or "New folder" or "Archive" or "Restore")
            ? "This sends the affected items to the Recycle Bin. Existing files are never overwritten."
            : "This applies to the last operation in this Files window. Existing files are never overwritten.";
        ShowDialogCard($"{action} {label.ToLowerInvariant()}?", detail, null, action, _ =>
            Change(action, redo ? _history.Redo : _history.Undo, null), _history.HistoryPreview(redo));
    }

    private void CopyClick(object sender, RoutedEventArgs e) => Prepare(false);
    private void MoveClick(object sender, RoutedEventArgs e) => Prepare(true);
    private void PreviewClick(object sender, RoutedEventArgs e)
    {
        if (Current.Selected is { IsFolder: false } file && Preview.IsEnabled) _ = PreviewFile(file);
    }

    private void Prepare(bool move)
    {
        if (Writing || Current.Loading || !(move ? Move.IsEnabled : Copy.IsEnabled)) return;
        _pending = new Transfer(Current.Selection(), move);
        try{PublishFiles(_pending);}
        catch(Exception ex) when(Expected(ex)){_clipboardNumber=0;ShowNotice("Clipboard busy. The selection is available in this window.");}
        Changed(Current);
    }

    private void PasteClick(object sender, RoutedEventArgs e)
    {
        if(Writing||Current.Folder==null||Current.Loading||FileShares.IsServer(Current.Folder))return;
        if(DesktopFiles && (_clipboardNumber!=0 || _pending==null))PasteWindows(Current.Folder);
        else if(_pending!=null)TransferTo(_pending,Current.Folder);
    }

    private void TransferTo(Transfer transfer, string directory,bool verified=false)
    {
        if(DesktopFiles && !verified)
        {
            ReviewWindows(new(transfer.Rows.Select(row=>row.Path).ToArray(),directory,transfer.Move));
            return;
        }
        string action = transfer.Move ? "Move" : "Copy";
        if (FileShares.IsServer(directory)) { ShowNotice("Open a shared folder before pasting."); return; }
        string detail = "To " + directory;
        if (FileShares.IsShare(directory))
            detail += transfer.Move
                ? "\nDaybreak verifies uploaded files before permanently removing local originals. Hidden items stay local by default. No Undo or Recycle Bin."
                : "\nHidden items are skipped. Copies to network shares cannot be undone.";
        else if (!transfer.Move) detail += CreationWarning(directory);
        else if (transfer.Rows.Any(r => char.ToUpperInvariant(r.Path[0]) != char.ToUpperInvariant(directory[0])))
        {
            if (transfer.Rows.Any(r => r.LegacyId) || KnownFatDrive(directory))
            {
                ShowNotice("Use Copy between drives when one is FAT or exFAT. Your originals will stay in place.");
                return;
            }
            detail += "\nDaybreak verifies each copy before recycling the original.";
        }
        if(transfer.Move){PreviewMove(transfer,directory,detail);return;}
        ShowDialogCard($"{action} {transfer.Label}?", detail, null, action, _ =>
            Change(action, (token, progress) => _history.Transfer(transfer.Rows, directory, false, token, progress),
                directory, transfer:transfer), transfer.Rows.Select(i => i.Path).ToArray());
    }

    private static readonly ResourceDictionary MenuStyles = new()
    {
        Source = new Uri("pack://application:,,,/Views/JumpStyles.xaml")
    };

    internal static ContextMenu FileMenu() => new()
    {
        Style = (Style)MenuStyles["JumpMenu"],
        MaxHeight = Math.Max(140, SystemParameters.WorkArea.Height - 48)
    };

    private static MenuItem AddAction(ContextMenu menu, string name, Action action, bool enabled = true, string shortcut = "")
    {
        string icon = name switch
        {
            "Copy" or "Copy path" or "Copy to other pane…" => "\uE8C8",
            "Move" or "Move to other pane…" => "\uE8DE",
            "Paste here…" => "\uE77F",
            "Properties" => "\uE946",
            "Reconcile…" => "\uE8C8",
            "Move to Recycle Bin…" or "Recycle Bin" or "Delete permanently…" => "\uE74D",
            "Open network share…" => "\uE968",
            "Compress to ZIP…" or "Extract archive…" => "\uF012",
            "Select all" => "\uE8B3",
            "New folder…" => "\uE8F4",
            "Rename…" or "Rename selection…" => "\uE8AC",
            "Quick preview" or "Preview" => "\uE890",
            "Refresh" => "\uE72C",
            "Explore disk usage" => "\uECA5",
            "Refresh free space" => "\uE72C",
            "Open" or "Open in new tab" => "\uE8A7",
            _ when name.StartsWith("Undo ", StringComparison.Ordinal) => "\uE7A7",
            _ when name.StartsWith("Redo ", StringComparison.Ordinal) => "\uE7A6",
            _ => ""
        };
        var header = new DockPanel { MinWidth = 212 };
        var keys = new TextBlock { Text = shortcut, FontSize = 12, Foreground = Theme.Muted,
            Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(keys, Dock.Right);
        header.Children.Add(keys);
        header.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        var entry = new MenuItem
        {
            Header = header, Style = (Style)MenuStyles["JumpCommand"], IsEnabled = enabled,
            MinHeight = 32, Padding = new Thickness(7, 4, 10, 4),
            Icon = new TextBlock { Text = icon, Foreground = Theme.Accent, FontSize = 15,
                FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") }
        };
        AutomationProperties.SetName(entry, name);
        AutomationProperties.SetAcceleratorKey(entry, shortcut);
        entry.Click += (_, _) => action();
        menu.Items.Add(entry);
        return entry;
    }

    private void CopyPath()
    {
        if (Current.Folder == null) return;
        string paths = Current.SelectedCount == 0 ? Current.Folder :
            string.Join(Environment.NewLine, Current.Selection().Select(i => i.Path));
        try { Clipboard.SetText(paths); Status.Text = Current.SelectedCount > 1 ? "Paths copied" : "Path copied"; }
        catch (Exception e) when (Expected(e)) { ShowNotice("Clipboard unavailable. Please try again."); }
    }

    private void MenuClick(object sender, RoutedEventArgs e) => ShowMenu(MenuButton, false);
    internal void ShowMenu(FrameworkElement anchor, bool pointer, FileItem? targetRow = null)
    {
        if (_closed || _writing || Current.Loading) return;
        var menu = FileActionsMenu(targetRow);
        menu.PlacementTarget = anchor;
        menu.Placement = pointer ? PlacementMode.MousePoint : PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private ContextMenu FileActionsMenu(FileItem? targetRow)
    {
        var menu = FileMenu();
        var row = Current.Selected;
        int count = Current.SelectedCount;
        if (count == 0) AddSpaceAction(menu, Current.Folder);
        if (row != null)
        {
            if (count == 1)
            {
                AddAction(menu, PreviewOnly && !row.IsFolder ? "Preview" : "Open", OpenSelected, shortcut: "Enter");
                if(DesktopFiles)
                {
                    if(row.IsFolder)AddAction(menu,"Open in new window",()=>NewFiles(row.Path));
                    else
                    {
                        AddAction(menu,"Open with…",()=>OpenUsing("choose"));
                        if(Path.GetExtension(row.Name).Equals(".exe",StringComparison.OrdinalIgnoreCase))
                            AddAction(menu,"Run as administrator…",()=>OpenUsing("runas"));
                    }
                    if(row.Cloud && !row.OnShare && !row.IsFolder)
                    {
                        AddAction(menu,"Always keep on this device…",()=>CloudPin(row,true));
                        AddAction(menu,"Make online-only…",()=>CloudPin(row,false));
                    }
                    AddAction(menu,"Windows properties…",()=>WindowsProperties(row.Path));
                    AddAction(menu,"Windows context menu…",()=>NativeMenu(row.Path));
                }
                if (row.IsFolder)
                {
                    AddAction(menu, "Open in new tab", () => NewPage(row.Path));
                    AddSpaceAction(menu, row.Path);
                }
                else if (!PreviewOnly) AddAction(menu, "Quick preview", () => _ = PreviewFile(row), shortcut: "Space");
            }
            else if (targetRow is { IsFolder: true } && Current.Items.SelectedItems.Contains(targetRow))
                AddSpaceAction(menu, targetRow.Path);
            AddAction(menu, count > 1 ? "Rename selection…" : "Rename…", () => RenameClick(this, new()), Rename.IsEnabled, "F2");
            if (Copy.IsEnabled && Other is { Folder: string target, Loading: false } &&
                !Same(target, Current.Folder) && !FileShares.IsServer(target))
            {
                AddAction(menu, "Copy to other pane…", () => TransferTo(new(Current.Selection(), false), target));
                if (Move.IsEnabled)
                    AddAction(menu, "Move to other pane…", () => TransferTo(new(Current.Selection(), true), target));
            }
            AddAction(menu, "Copy", () => Prepare(false), Copy.IsEnabled, "Ctrl+C");
            AddAction(menu, "Move", () => Prepare(true), Move.IsEnabled, "Ctrl+X");
            AddReconcile(menu);
            if (count == 1 && CanExtract(row)) AddAction(menu, "Extract archive…", () => Extract(row));
            if (ArchiveButton.IsEnabled) AddAction(menu, "Compress to ZIP…", Compress);
            if (Recycle.IsEnabled) AddAction(menu, "Move to Recycle Bin…", () => DeleteClick(this, new()), shortcut: "Delete");
            if(CanDeletePermanently()) AddAction(menu,"Delete permanently…",PermanentClick,shortcut:"Shift+Delete");
            AddAction(menu, "Properties", () => PropertiesClick(this, new()), InfoButton.IsEnabled, "Alt+Enter");
        }
        if(DesktopFiles)
        {
            if(Current.Folder is {} directory && !FileShares.IsShare(directory))
            {
                AddAction(menu,"New text document…",()=>CreateLocal(directory,null));
                if(count==1 && row!=null && !row.OnShare)AddAction(menu,"Create shortcut…",()=>CreateLocal(directory,row));
            }
            AddAction(menu,"New window",()=>NewFiles(Current.Folder),shortcut:"Ctrl+N");
            foreach(var other in Application.Current.Windows.OfType<FilesWindow>().Where(w=>w!=this && w._shell==_shell && w._current!=null))
                AddAction(menu,"Switch to "+(other.Current.Folder??"Files"),()=>{
                    if(other._closed)return;
                    other.Show();
                    if(other.WindowState==WindowState.Minimized)other.WindowState=WindowState.Normal;
                    other.Activate();
                });
            if(Current.Folder is {} here && !FileShares.IsShare(here))
                AddAction(menu,"Open PowerShell here",()=>Terminal(here));
        }
        AddHiddenChoice(menu);
        AddSizeChoice(menu);
        AddRecovery(menu);
        if (HasPaste)
        {
            AddAction(menu, "Paste here…", () => PasteClick(this, new()), Paste.IsEnabled, "Ctrl+V");
            if(_pending!=null)
            {
                if(DesktopFiles)AddAction(menu,"Daybreak verified transfer…",()=>{
                    if(_pending!=null && Current.Folder!=null)TransferTo(_pending,Current.Folder,true);
                },Paste.IsEnabled);
                AddAction(menu, "Cancel transfer", () => { CancelPending(); Changed(Current); }, shortcut: "Esc");
            }
        }
        AddAction(menu, "Copy path", CopyPath, Current.Folder != null, "Ctrl+Shift+C");
        AddAction(menu, "New folder…", () => CreateClick(this, new()), NewFolder.IsEnabled, "Ctrl+Shift+N");
        if (_history.CanUndo) AddAction(menu, "Undo " + _history.UndoLabel, () => Replay(false), shortcut: "Ctrl+Z");
        if (_history.CanRedo) AddAction(menu, "Redo " + _history.RedoLabel, () => Replay(true), shortcut: "Ctrl+Y");
        AddAction(menu, "Select all", Current.Items.SelectAll, Current.Items.HasItems, "Ctrl+A");
        AddAction(menu, "Recycle Bin", () => BinClick(this, new()));
        AddAction(menu, "Open network share…", () => ShareClick(this, new()));
        AddAction(menu, "Edit address", Current.EditAddress, shortcut: "Ctrl+L");
        if (!PrivateSearch) AddAction(menu, "Find in subfolders…", SearchSubfolders, Current.DeepSearch.IsEnabled, "Ctrl+Shift+F");
        AddAction(menu, "Refresh", Current.Reload, Current.RefreshButton.IsEnabled, "F5");
        return menu;
    }

    private void Keys(object sender, KeyEventArgs e)
    {
        if (e.Handled || _current == null || _closed) return;
        if (_writing)
        {
            if (e.Key == Key.Escape) { CancelWork(this, new()); e.Handled = true; }
            return;
        }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Overlay.Visibility == Visibility.Visible)
        {
            if (key == Key.Escape) { DismissCard(); e.Handled = true; }
            else if (key == Key.Enter && ReviewVersions.IsKeyboardFocused) return;
            else if (key == Key.Enter && Confirm.IsEnabled && !Cancel.IsKeyboardFocused && _accept != null && !e.IsRepeat &&
                (!Equals(Confirm.Content,PermanentAction) || Confirm.IsKeyboardFocused))
            { ConfirmClick(this, new()); e.Handled = true; }
            return;
        }

        bool text = Keyboard.FocusedElement is TextBox;
        var modifiers = Keyboard.Modifiers;
        if(modifiers==ModifierKeys.Control && key is >= Key.D1 and <=Key.D9)
        {
            int index=key==Key.D9?_pages.Count-1:key-Key.D1;
            if(index<_pages.Count)SelectPage(_pages[index]);
        }
        else if(modifiers==(ModifierKeys.Control|ModifierKeys.Shift) && key==Key.T && !e.IsRepeat)ReopenTab();
        else if((modifiers==ModifierKeys.Alt && key==Key.D) || (modifiers==ModifierKeys.None && key==Key.F4))Current.EditAddress();
        else if((modifiers==ModifierKeys.Control && key==Key.E) || (modifiers==ModifierKeys.None && key==Key.F3))Current.Search();
        else if(modifiers==ModifierKeys.None && key==Key.F11 && !e.IsRepeat)FullView();
        else if (modifiers == ModifierKeys.Control && key == Key.L) Current.EditAddress();
        else if (modifiers == ModifierKeys.Control && key == Key.F) Current.Search();
        else if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.F && !e.IsRepeat) SearchSubfolders();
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
        else if (modifiers == ModifierKeys.None && key == Key.F5) { RefreshSpace(); Current.Reload(); }
        else if(modifiers==ModifierKeys.Control && key==Key.F6)ToggleSplit();
        else if(key==Key.F6 && modifiers is ModifierKeys.None or ModifierKeys.Shift)FocusRegion(modifiers==ModifierKeys.Shift);
        else if(modifiers==ModifierKeys.Control && key==Key.Add)Current.ResetColumns();
        else if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.N) CreateClick(this, new());
        else if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.C) CopyPath();
        else if(modifiers==ModifierKeys.Control && key==Key.N && DesktopFiles && !e.IsRepeat)NewFiles(Current.Folder);
        else if(modifiers==ModifierKeys.Alt && key==Key.P && !e.IsRepeat)ToggleInspector(false);
        else if(modifiers==(ModifierKeys.Alt|ModifierKeys.Shift) && key==Key.P && !e.IsRepeat)ToggleInspector(true);
        else if (text) return;
        else if (modifiers==(ModifierKeys.Control|ModifierKeys.Shift) && key is Key.D1 or Key.D2 or Key.D3 or Key.D4 or Key.D6)
            SetView(key switch{Key.D6=>0,Key.D1 or Key.D2=>2,_=>1});
        else if(modifiers==ModifierKeys.Control && key==Key.D && !e.IsRepeat && Current.Items.IsKeyboardFocusWithin)DeleteClick(this,new());
        else if (modifiers == ModifierKeys.Control && key == Key.A) Current.Items.SelectAll();
        else if (modifiers == ModifierKeys.Control && key == Key.Z && !e.IsRepeat) Replay(false);
        else if (modifiers == ModifierKeys.Control && key == Key.Y && !e.IsRepeat) Replay(true);
        else if (modifiers == ModifierKeys.Alt && key == Key.Enter && !e.IsRepeat) PropertiesClick(this, new());
        else if (modifiers == ModifierKeys.Shift && key == Key.Delete && !e.IsRepeat && Current.Items.IsKeyboardFocusWithin)
            PermanentClick();
        else if (modifiers == ModifierKeys.None && key == Key.Delete && !e.IsRepeat && Current.Items.IsKeyboardFocusWithin)
            DeleteClick(this, new());
        else if (modifiers == ModifierKeys.Control && key == Key.C) Prepare(false);
        else if (modifiers == ModifierKeys.Control && key == Key.X) Prepare(true);
        else if (modifiers == ModifierKeys.Control && key == Key.V) PasteClick(this, new());
        else if (modifiers != ModifierKeys.None) return;
        else if (key == Key.F2) RenameClick(this, new());
        else if (key == Key.Escape)
        {
            _drawer = false;
            CancelPending();
            NoticeBar.Visibility = Visibility.Collapsed;
            Adapt();
            Changed(Current);
        }
        else if (!Current.Items.IsKeyboardFocusWithin) return;
        else if (key == Key.Enter && !e.IsRepeat) OpenSelected();
        else if (key == Key.Space) PreviewClick(this, new());
        else if (key == Key.Back) Current.Travel(-1);
        else return;
        e.Handled = true;
    }
}
