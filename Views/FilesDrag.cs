using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Daybreak;

internal sealed partial class FilePane
{
    private Point _origin;
    private FileItem? _pressed;
    private bool _defer;
    private ListBoxItem? _dropRow;

    private void BeginPointer(object sender, MouseButtonEventArgs e)
    {
        _pressed = Hit((DependencyObject)e.OriginalSource);
        _origin = e.GetPosition(Items);
        _defer = _pressed != null && Items.SelectedItems.Contains(_pressed) &&
            SelectedCount > 1 && Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1;
        // Defer collapsing a selection until we know this is a click, not a drag.
        if (_defer) e.Handled = true;
    }

    private void EndPointer(object sender, MouseButtonEventArgs e)
    {
        if (_defer && _pressed != null && Hit((DependencyObject)e.OriginalSource) == _pressed)
        {
            Items.UnselectAll();
            Items.SelectedItem = _pressed;
            Items.Focus();
            e.Handled = true;
        }
        _pressed = null;
        _defer = false;
    }

    private void DragPointer(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) { _pressed = null; _defer = false; return; }
        if (_pressed == null || Loading || _host.Writing || !Items.SelectedItems.Contains(_pressed)) return;
        var distance = e.GetPosition(Items) - _origin;
        if (Math.Abs(distance.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(distance.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pressed = null;
        _defer = false;
        e.Handled = true;
        _host.DragSelection(this);
    }

    private string? DropFolder(DragEventArgs e)
    {
        var target = Hit((DependencyObject)e.OriginalSource);
        return target?.IsFolder == true ? target.Path : Folder;
    }

    private void ClearHighlight()
    {
        if (_dropRow != null) _dropRow.Tag = null;
        _dropRow = null;
    }

    private void LeaveList(object sender, DragEventArgs e) => ClearHighlight();

    private void OverList(object sender, DragEventArgs e)
    {
        ClearHighlight();
        var destination = Loading ? null : DropFolder(e);
        _host.DragEffect(e, destination);
        if (e.Effects != DragDropEffects.None &&
            ItemsControl.ContainerFromElement(Items, (DependencyObject)e.OriginalSource) is ListBoxItem row &&
            row.DataContext is FileItem { IsFolder: true })
        {
            _dropRow = row;
            row.Tag = "Drop";
        }
    }

    private void DropOnList(object sender, DragEventArgs e)
    {
        ClearHighlight();
        if (!Loading) _host.AcceptDrop(e, DropFolder(e));
    }
}

internal sealed partial class FilesWindow
{
    private FileItem[]? _drag;
    private const string InternalDrop = "Daybreak.Files.Selection";

    internal void DragSelection(FilePane pane)
    {
        var rows = pane.Selection();
        if (rows.Length == 0 || _writing || _closed || Overlay.IsVisible || FileShares.IsServer(pane.Folder)) return;
        if (rows.Any(item => item.ViewOnly)) { ShowNotice("Hidden, system and cloud entries are view only."); return; }
        try
        {
            _drag = rows;
            var data = new DataObject();
            data.SetData(InternalDrop, "Daybreak", false);
            // The VM shell never exports file paths to another program.
            if (!_shell && rows.All(f => !f.OnShare))
                data.SetData(DataFormats.FileDrop, rows.Select(r => r.Path).ToArray(), false);
            Status.Text = "Drop to copy · Hold Shift to move within Daybreak";
            // External apps may copy. Only a confirmed in-app action can move an original.
            DragDrop.DoDragDrop(pane.Items, data, DragDropEffects.Copy);
        }
        catch (Exception ex) when (Expected(ex)) { ShowNotice("Couldn’t start the drag. Use Copy and Paste instead."); }
        finally
        {
            _drag = null;
            if (!_closed) Changed(Current);
        }
    }

    internal void DragEffect(DragEventArgs e, string? destination)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (_closed || _writing || Overlay.IsVisible || destination == null || FileShares.IsServer(destination) ||
            !e.AllowedEffects.HasFlag(DragDropEffects.Copy)) return;
        try
        {
            if (_drag != null && e.Data.GetDataPresent(InternalDrop, false) ||
                !_shell && e.Data.GetDataPresent(DataFormats.FileDrop, false))
                e.Effects = DragDropEffects.Copy;
        }
        catch (Exception ex) when (Expected(ex)) { }
    }

    internal void AcceptDrop(DragEventArgs e, string? destination)
    {
        DragEffect(e, destination);
        if (destination == null || e.Effects == DragDropEffects.None) return;
        try
        {
            if (_drag is { } rows && e.Data.GetDataPresent(InternalDrop, false))
            {
                bool move = e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey) &&
                    rows.All(i => !i.OnShare);
                TransferTo(new(rows, move), destination);
                return;
            }
            // No deserialisation of custom data. The drop itself never authorises
            // a move or a network connection to a path supplied by another app.
            if (_shell || e.Data.GetData(DataFormats.FileDrop, false) is not string[] paths ||
                paths.Length is 0 or > 10000 || paths.Any(p => !Path.IsPathFullyQualified(p) ||
                    FileShares.IsShare(p) || !char.IsAsciiLetter(p[0]) || FileShares.IsMapped(p)))
            {
                ShowNotice("Drop local items only. To copy from a share, open it in Daybreak Files.");
                return;
            }
            string[] snapshot = paths.ToArray();
            string detail = "To " + destination + (FileShares.IsShare(destination) ? "\nHidden items are skipped. Network copies have no Undo." : CreationWarning(destination));
            ShowDialogCard($"Copy {CountLabel(paths.Length)}?", detail, null, "Copy",
                _ => Change("Copy", (token, progress) =>
                {
                    var items = snapshot.Select(p => { token.ThrowIfCancellationRequested(); return FileBatch.Pick(p); }).ToArray();
                    return _history.Transfer(items, destination, false, token, progress);
                }, destination), snapshot);
        }
        catch (Exception ex) when (Expected(ex)) { ShowNotice("This selection cannot be dropped here."); }
    }

    private void DropTarget(FrameworkElement element, Func<string?> folder)
    {
        element.AllowDrop = true;
        element.DragOver += (_, e) => DragEffect(e, folder());
        element.Drop += (_, e) => AcceptDrop(e, folder());
    }
}
