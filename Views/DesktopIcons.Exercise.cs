using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace Daybreak;

internal sealed partial class DesktopIcons
{
    // Hosted VM only. Exercise the live surface on fictional fixture data,
    // without launching a shortcut, changing a user's files or injecting input.
    internal async Task ExerciseAsync()
    {
        if (!_shell || !ShellTrial.Hosted) throw new InvalidOperationException();
        for (int i = 0; i < 80 && (_reading || _placed.Count == 0); i++) await Task.Delay(50);
        if (_disposed || !IsVisible || _listing == null || _placed.Count == 0 || _cells.Count < 2)
            throw new InvalidOperationException("Desktop fixture did not appear.");
        var (name, start) = _placed.First();
        var row = (FileItem)_buttons[name].Tag;
        if (DesktopItems.ActionFor(row, true) is not (DesktopAction.Select or DesktopAction.Folder) ||
            !BuildMenu(null).Items.OfType<MenuItem>().Any(i => i.IsEnabled && (string)i.Header == "New folder…"))
            throw new InvalidOperationException("Desktop menu unavailable.");
        var target = _cells.First(c => c != start);
        Move(row, target);
        await RefreshAsync();
        if (!_placed.TryGetValue(name, out var moved) || moved != target ||
            _placed.Values.Distinct().Count() != _placed.Count)
            throw new InvalidOperationException("Desktop icon placement changed on refresh.");
        _layout.Reset();
        Reflow();
        if (!_placed.TryGetValue(name, out var reset) || reset != start)
            throw new InvalidOperationException("Desktop icon reset failed.");
    }
}
