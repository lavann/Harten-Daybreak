using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

namespace Daybreak;

// Window identity lasts only for this session. Neither the recent selection
// nor the undo list contains document names, desktop handles or file paths.
internal sealed record ArrangeItem(string Identity, string Name, string Detail, nint Handle, Func<bool> Owns,
    Window? Tool = null, Action? Reopen = null)
{
    internal static ArrangeItem Owned(Window window, string title, Func<bool> owns, Action? reopen = null)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        return new($"tool:{hwnd}:{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(window)}",
            title, "Daybreak", hwnd,
            () => owns() && window.IsEnabled && hwnd != 0 && new WindowInteropHelper(window).Handle == hwnd,
            window, reopen);
    }

    internal WindowPose? Inspect()
    {
        if (!Owns()) return null;
        var current = WindowPlacement.Inspect(Handle, Owns);
        if (Tool != null && !Tool.IsVisible && Reopen != null && current != null)
            return current with { State = "Minimized" };
        return current;
    }
}

internal sealed class SnapSession : IDisposable
{
    private sealed record Step(WindowPose Pose, WorkspaceScreen Screen);
    private readonly Dictionary<string, Step> _undo = new(StringComparer.Ordinal);
    private readonly Func<IReadOnlyList<ArrangeItem>> _windows;
    private readonly Func<IReadOnlyList<WorkspaceScreen>> _screens;
    private readonly bool _trial;
    private readonly Action<string> _notice;
    private EdgeSnap? _edge;
    private bool _disposed;
    internal bool Busy { get; private set; }
    internal Action<bool>? SaveEdge { get; set; }
    internal Action? Closed { get; set; }
    internal bool EdgeEnabled => _edge != null;
    internal bool CanUndo(ArrangeItem item) => _undo.ContainsKey(item.Identity);
    internal ArrangeWindow? Panel { get; private set; }
    internal IReadOnlyList<ArrangeItem> Windows() => _disposed ? [] : _windows();
    internal IReadOnlyList<WorkspaceScreen> Screens() => _disposed ? [] : _screens()
        .Where(s => s.Area.Valid).OrderByDescending(s => s.Primary).ThenBy(s => s.Area.Left).ThenBy(s => s.Area.Top).ToArray();

    internal SnapSession(Func<IReadOnlyList<ArrangeItem>> windows, Func<IReadOnlyList<WorkspaceScreen>> screens,
        Action<string> notice, bool trial = false)
    {
        _windows = windows;
        _screens = screens;
        _notice = notice;
        _trial = trial;
    }

    internal void Show(nint preferred = 0, string? device = null)
    {
        if (_disposed) return;
        if (Panel == null)
        {
            var panel = new ArrangeWindow(this);
            Panel = panel;
            panel.Closed += (_, _) =>
            {
                if (Panel != panel) return;
                Panel = null;
                if (!_disposed) Closed?.Invoke();
            };
            panel.Refresh(preferred, device, initial: true);
            panel.Show();
        }
        else
        {
            if (Panel.WindowState == WindowState.Minimized) Panel.WindowState = WindowState.Normal;
            Panel.Refresh(preferred, device);
        }
        if (device != null && Panel?.Destination is { } display)
            Panel.OpenOn(display);
        Panel?.Activate();
    }

    internal void EnableEdge(bool enable, bool save = false)
    {
        if (_disposed || EdgeEnabled == enable) return;
        _edge?.Dispose();
        _edge = null;
        if (enable) _edge = EdgeSnap.TryStart(this);
        if (save && enable == EdgeEnabled) SaveEdge?.Invoke(enable);
        if (enable && _edge == null) _notice("Windows couldn’t enable Shift-drag. Use Arrange windows instead.");
    }

    internal async Task<string> Apply(ArrangeItem item, WorkspaceScreen screen, string operation,
        SnapZone? zone = null, WindowPose? dragStart = null)
    {
        if (_disposed || Busy) return "Wait for the previous action to finish.";
        Busy = true;
        try
        {
            var current = Windows().FirstOrDefault(w => w.Identity == item.Identity && w.Handle == item.Handle);
            if (current == null || current.Inspect() is not { } before)
                return "This window is no longer available. Choose another window.";
            var screens = Screens();
            if (screens.Count == 0 || !screens.Contains(screen))
                return "The display layout changed. Select a display again.";
            var oldScreen = SnapLayout.Current(before.Bounds, screens);
            string state = "Normal";
            WorkspaceBounds target = before.Bounds;
            switch (operation)
            {
                case "snap" when zone is SnapZone choice:
                    if (!before.Resizable && choice != SnapZone.Centre) return "This window has a fixed size. Use Centre or Move.";
                    var area = screen.Area;
                    target = before.Resizable ? SnapLayout.Target(area, choice) :
                        new(area.Left + (area.Width - before.Bounds.Width) / 2,
                            area.Top + (area.Height - before.Bounds.Height) / 2, before.Bounds.Width, before.Bounds.Height);
                    break;
                case "move":
                    target = SnapLayout.Move(before.Bounds, oldScreen.Area, screen.Area);
                    if (!before.Resizable)
                        target = SnapLayout.Fit(target with { Width = before.Bounds.Width, Height = before.Bounds.Height }, screen.Area);
                    break;
                case "minimise":
                    if (before.State == "Minimized") return "Already minimised.";
                    state = "Minimized";
                    break;
                case "restore":
                    if (before.State == "Normal") return "Already restored.";
                    target = SnapLayout.Fit(before.Bounds, oldScreen.Area);
                    break;
                case "maximise":
                    if (!before.Resizable) return "This window has a fixed size.";
                    // Shell displays have our own recovery strip and taskbar.
                    if (_trial) target = screen.Area;
                    else
                    {
                        target = SnapLayout.Move(before.Bounds, oldScreen.Area, screen.Area);
                        state = "Maximized";
                    }
                    break;
                case "undo" when _undo.TryGetValue(item.Identity, out var undo):
                    var to = screens.FirstOrDefault(s => s.Device == undo.Screen.Device) ?? screens[0];
                    state = undo.Pose.State;
                    target = to.Area == undo.Screen.Area ? undo.Pose.Bounds :
                        SnapLayout.Move(undo.Pose.Bounds, undo.Screen.Area, to.Area);
                    if (!before.Resizable && to.Area != undo.Screen.Area)
                        target = SnapLayout.Fit(target with { Width = before.Bounds.Width, Height = before.Bounds.Height }, to.Area);
                    break;
                default: return "Choose an available action.";
            }
            if (!target.Valid || (!before.Resizable && (target.Width != before.Bounds.Width || target.Height != before.Bounds.Height)))
                return "The window won’t fit on this display.";
            if (state == "Normal" && operation is "snap" or "move" && current.Tool is Window tool)
            {
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(tool);
                if (target.Width + 1 < tool.MinWidth * dpi.DpiScaleX || target.Height + 1 < tool.MinHeight * dpi.DpiScaleY)
                    return "That zone is smaller than the window’s minimum size.";
            }
            if (_disposed || !current.Owns()) return "Window closed.";
            if (current.Tool is { IsVisible: false } && state != "Minimized") current.Reopen?.Invoke();
            bool success;
            if (current.Tool is { } local && state == "Minimized")
            {
                if (operation == "undo" && before.Bounds != target)
                {
                    if (!await WindowPlacement.ApplyAsync(current.Handle, () => !_disposed && current.Owns(), target, "Normal") ||
                        _disposed || !current.Owns()) return "Couldn’t restore the original window position.";
                }
                local.WindowState = WindowState.Minimized;
                success = current.Inspect() is { } minimised && WindowPlacement.Matches(minimised, target, state);
            }
            else
            {
                success = await WindowPlacement.ApplyAsync(current.Handle,
                    () => !_disposed && current.Owns(), target, state);
            }
            if (_disposed) return "";
            if (success && state == "Normal" && dragStart == null && operation != "undo")
                WindowPlacement.Reveal(current.Handle, current.Owns);
            var after = current.Inspect();
            if (success || (after != null && after != before))
            {
                if (operation == "undo" && success) _undo.Remove(item.Identity);
                else if (operation != "undo" && (after != before || dragStart != null))
                {
                    var original = dragStart ?? before;
                    if (!_undo.ContainsKey(item.Identity) && _undo.Count >= 64) _undo.Remove(_undo.Keys.First());
                    _undo[item.Identity] = new Step(original, SnapLayout.Current(original.Bounds, screens));
                }
            }
            if (!success) return "Windows or the app limited this change. Check the window size and permissions.";
            return operation switch
            {
                "undo" => "Previous placement restored.",
                "minimise" => "Window minimised.",
                "restore" => "Window restored.",
                "maximise" => _trial ? "Filled the usable desktop." : "Window maximised.",
                "move" => "Window moved.",
                _ => $"Snapped to {target.Width:N0} × {target.Height:N0}."
            };
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        { return "Couldn’t arrange this window. Refresh and choose an available window."; }
        finally { Busy = false; }
    }

    internal void Report(string message)
    {
        if (_disposed) return;
        _notice(message);
        Panel?.Refresh();
    }

    public void Dispose()
    {
        _disposed = true;
        _edge?.Dispose();
        Panel?.Close();
        _undo.Clear();
    }
}
