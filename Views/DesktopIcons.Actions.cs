using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class DesktopIcons
{
    private static readonly ResourceDictionary MenuStyles = new()
    {
        Source = new Uri("pack://application:,,,/Views/JumpStyles.xaml")
    };

    private bool Restricted => _shell && Window.GetWindow(this) is not ShellHome { ReplacementActive: true };

    private string OpenLabel(FileItem row) => DesktopItems.ActionFor(row, Restricted) switch
    {
        DesktopAction.Folder => "Open in Daybreak Files",
        DesktopAction.Document => "Open",
        DesktopAction.ConfirmShortcut => "Open shortcut…",
        _ => "Show in Daybreak Files"
    };

    private void OpenDesktop()
    {
        if (!_disposed && _listing != null) _openFiles(_listing.Path, null);
    }

    private async Task OpenAsync(FileItem row, bool reveal = false)
    {
        if (_opening || _disposed || _listing == null) return;
        _opening = true;
        try
        {
            var action = reveal ? DesktopAction.Select : DesktopItems.ActionFor(row, Restricted);
            if (action == DesktopAction.ConfirmShortcut &&
                MessageBox.Show($"Open the Windows shortcut “{row.Name}”?\n\nShortcuts can run programs with arguments or connect to a network location. Only open shortcuts you trust.",
                    "Daybreak desktop", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (_disposed) return;
            // Check after confirmation, including ID, size, attributes and
            // last write time. Never infer a target from a saved icon layout.
            bool current = await Task.Run(() => FileBrowser.IsCurrent(row)).WaitAsync(TimeSpan.FromSeconds(8));
            if (_disposed) return;
            if (!current)
            {
                _refresh.Start();
                Notify("This item changed or is unavailable. Check the refreshed desktop and try again.");
                return;
            }
            if (action == DesktopAction.Folder) _openFiles(row.Path, null);
            else if (action == DesktopAction.Select) _openFiles(Path.GetDirectoryName(row.Path)!, row.Path);
            else if (!Restricted && action == DesktopAction.ConfirmShortcut) FileOperations.WithDesktopShortcut(row, Launch);
            else if (!Restricted && action == DesktopAction.Document) Launch(row.Path);

            static void Launch(string path)
            {
                using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "" });
            }
        }
        catch (Exception ex) when (FilesWindow.Expected(ex)) { Notify("Couldn’t open this item. Try opening its folder in Daybreak Files."); }
        finally { _opening = false; }
    }

    private void Notify(string message)
    {
        if (!_disposed) MessageBox.Show(message, "Daybreak desktop", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Keys(object sender, KeyEventArgs e)
    {
        if (_disposed || e.Handled) return;
        var icon = FindIcon(Keyboard.FocusedElement as DependencyObject);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        if ((key == Key.Apps && mods == ModifierKeys.None) || (key == Key.F10 && mods == ModifierKeys.Shift))
            ShowMenu(icon, pointer: false);
        else if (!Restricted && mods==ModifierKeys.Control && key==Key.V && !e.IsRepeat)DesktopPaste();
        else if (!Restricted && icon?.Tag is FileItem selected && !e.IsRepeat &&
            ((mods==ModifierKeys.Control && key is Key.C or Key.X) || (mods==ModifierKeys.None && key is Key.F2 or Key.Delete)))
            IconCommand(selected,key);
        else if (key == Key.F5 && mods == ModifierKeys.None) _ = RefreshAsync();
        else if (key == Key.N && mods == (ModifierKeys.Control | ModifierKeys.Shift)) NewFolder();
        else if (key == Key.Escape && _pressed != null) EndDrag();
        else if (icon?.Tag is FileItem item && mods == ModifierKeys.Control &&
            key is Key.Up or Key.Down or Key.Left or Key.Right && _placed.TryGetValue(item.Name, out var start))
        {
            var candidates = _cells.Where(c => key switch
            {
                Key.Up => c.Column == start.Column && c.Row < start.Row,
                Key.Down => c.Column == start.Column && c.Row > start.Row,
                Key.Left => c.Row == start.Row && c.Column < start.Column,
                _ => c.Row == start.Row && c.Column > start.Column
            });
            Move(item, candidates.DefaultIfEmpty(start).MinBy(start.Distance));
        }
        else return;
        e.Handled = true;
    }

    private void ShowMenu(Button? icon, bool pointer)
    {
        if (_disposed || _opening) return;
        if (_menu != null) _menu.IsOpen = false;
        var menu = _menu = BuildMenu(icon?.Tag as FileItem);
        menu.PlacementTarget = (FrameworkElement?)icon ?? this;
        menu.Placement = pointer ? PlacementMode.MousePoint : icon != null ? PlacementMode.Right : PlacementMode.Center;
        menu.Closed += (_, _) => { if (_menu == menu) _menu = null; };
        menu.IsOpen = true;
    }

    private ContextMenu BuildMenu(FileItem? row)
    {
        var menu = new ContextMenu
        {
            Style = (Style)MenuStyles["JumpMenu"], MaxHeight = Math.Max(160, SystemParameters.WorkArea.Height - 42)
        };
        void Add(string text, string glyph, Action action, bool enabled = true)
        {
            var item = new MenuItem
            {
                Style = (Style)MenuStyles["JumpCommand"], Header = text, IsEnabled = enabled,
                Icon = new TextBlock { Text = glyph, Foreground = Theme.Accent, FontSize = 16,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") }
            };
            AutomationProperties.SetName(item, text);
            item.Click += (_, _) => Dispatcher.InvokeAsync(() => { if (!_disposed) action(); });
            menu.Items.Add(item);
        }
        if (row != null)
        {
            if(!Restricted)
            {
                Add("Copy","\uE8C8",()=>IconCommand(row,Key.C));
                if(Personal(row))
                {
                    Add("Cut","\uE8C6",()=>IconCommand(row,Key.X));
                    Add("Rename…","\uE8AC",()=>IconCommand(row,Key.F2));
                    Add("Move to Recycle Bin…","\uE74D",()=>IconCommand(row,Key.Delete));
                }
                Add("Properties…","\uE946",()=>FilesWindow.ShowProperties(Window.GetWindow(this),row.Path));
            }
            Add(OpenLabel(row), "\uE8A7", () => _ = OpenAsync(row));
            if (DesktopItems.ActionFor(row, Restricted) != DesktopAction.Select)
                Add("Show in Daybreak Files", "\uE8B7", () => _ = OpenAsync(row, reveal: true));
        }
        else
        {
            if(!Restricted && _listing?.Personal!=null && FileClipboard.IsClipboardFormatAvailable(15))
                Add("Paste here…","\uE77F",DesktopPaste);
            Add("Open desktop in Files", "\uE8B7", OpenDesktop, _listing != null);
            if (_listing is { Personal: not null, Common: string shared })
                Add("Open public desktop in Files", "\uE8B7", () => _openFiles(shared, null));
        }
        Add("New folder…", "\uE8F4", NewFolder, _listing?.Personal != null);
        Add("Refresh", "\uE72C", () => _ = RefreshAsync());
        if(_listing!=null)
        {
            void Sort(Func<FileItem,IComparable> key,bool reverse=false)
            {
                if(_listing==null)return;
                var sorted=reverse?_listing.Items.OrderByDescending(key):_listing.Items.OrderBy(key);
                if(!_layout.Sort(sorted.ThenBy(i=>i.Name).Select(i=>i.Name),_cells))Notify("Order will last for this session only.");
                Reflow();
            }
            Add("Sort by name","\uE8CB",()=>Sort(i=>i.Name));
            Add("Sort by type","\uE8CB",()=>Sort(i=>i.Type));
            Add("Newest first","\uE8CB",()=>Sort(i=>i.ModifiedUtc,true));
            Add("Largest first","\uE8CB",()=>Sort(i=>i.Size,true));
        }
        Add("Reset icon positions", "\uE80A", () =>
        {
            if (!_layout.Reset()) Notify("Icon positions will reset for this session only.");
            Reflow();
        }, _layout.Custom);
        if (HideIcons != null) Add("Hide desktop icons", "\uE7B3", HideIcons);
        if (_gallery != null) Add("Widget gallery…", "\uECAA", _gallery);
        Add("Personalise desktop…", "\uE790", _personalise);
        return menu;
    }

    private async void NewFolder()
    {
        if (_disposed || _opening || _listing?.Personal is not string directory) return;
        _opening = true;
        try
        {
            string? name = FolderName(directory);
            if (name == null || _disposed) return;
            await Task.Run(() => FileOperations.CreateFolder(directory, name));
            if (!_disposed) _refresh.Start();
        }
        catch (Exception e) when (FilesWindow.Expected(e)) { Notify("Couldn’t create the folder. " + e.Message); }
        finally { _opening = false; }
    }

    private string? FolderName(string directory,string? original=null)
    {
        var panel = new StackPanel { Margin = new Thickness(22) };
        var dialog = new Window
        {
            Title = original==null?"New folder · Daybreak":"Rename · Daybreak", Background = Theme.Surface, Foreground = Theme.Ink, Content = panel,
            Width = Math.Min(432, SystemParameters.WorkArea.Width), SizeToContent = SizeToContent.Height,
            WindowStartupLocation = _shell ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            FontFamily = new FontFamily("Segoe UI"), FontSize = 14, ResizeMode = ResizeMode.NoResize
        };
        if (_shell) dialog.Owner = Window.GetWindow(this);
        panel.Children.Add(new TextBlock { Text = original==null?"New folder":"Rename", FontSize = 21, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = directory, Foreground = Theme.Muted,
            TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = directory, Margin = new Thickness(0, 5, 0, 14) });
        var field = new TextBox
        {
            Text = original??"New folder", MaxLength = 255, Background = Theme.Card, Foreground = Theme.Ink,
            BorderBrush = Theme.Accent, Padding = new Thickness(9, 8, 9, 8), CaretBrush = Theme.Ink
        };
        AutomationProperties.SetName(field, "Folder name");
        panel.Children.Add(field);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0) };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("Pill"), IsCancel = true };
        var create = new Button { Content = original==null?"Create":"Rename", Style = (Style)FindResource("Pill"), IsDefault = true,
            Background = Theme.Accent, Foreground = Theme.AccentInk, Margin = new Thickness(8, 0, 0, 0) };
        create.Click += (_, _) => dialog.DialogResult = true;
        field.TextChanged += (_, _) => create.IsEnabled = !string.IsNullOrWhiteSpace(field.Text);
        buttons.Children.Add(cancel);
        buttons.Children.Add(create);
        panel.Children.Add(buttons);
        dialog.Loaded += (_, _) => { field.Focus(); field.SelectAll(); };
        return dialog.ShowDialog() == true ? field.Text : null;
    }
}
