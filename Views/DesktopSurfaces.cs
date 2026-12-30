using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace Daybreak;

internal sealed class DesktopSurface : Grid, IDisposable
{
    private readonly DesktopIcons? _icons;
    private readonly WidgetBoard? _board;
    private Rect[] _occupied = [];

    internal DesktopSurface(bool shell, string? folder, string device, bool wallpaper, bool icons, bool widgets,
        Action<string,string?> files, Action personalise, Action gallery, Action? toggleIcons = null)
    {
        UseLayoutRounding = true;
        ClipToBounds = true;
        if (icons)
        {
            _icons = new DesktopIcons(shell, folder, device, files, personalise, gallery) { HideIcons = toggleIcons };
            Children.Add(_icons);
        }
        else if (wallpaper)
        {
            Background = System.Windows.Media.Brushes.Transparent;
            ContextMenu = DesktopBackdrop.Menu(this, personalise, gallery, toggleIcons);
        }
        if (widgets)
        {
            _board = new WidgetBoard(shell);
            _board.Arranged += ArrangeIcons;
            Children.Add(_board);
        }
    }

    internal void Avoid(Rect[] occupied)
    {
        _occupied = occupied;
        ArrangeIcons();
    }

    private void ArrangeIcons()
    {
        if (_icons == null) return;
        var tiles = _board?.Children.OfType<Viewbox>().Select(tile =>
            new Rect(Canvas.GetLeft(tile), Canvas.GetTop(tile), tile.Width, tile.Height)) ?? [];
        _icons.SetExclusions(_occupied.Concat(tiles));
    }

    internal bool CancelDrag()
    {
        if (_icons?.CancelDrag() == true) return true;
        if (_board?.IsMouseCaptureWithin != true) return false;
        System.Windows.Input.Mouse.Capture(null);
        return true;
    }
    internal System.Threading.Tasks.Task ExerciseAsync() =>
        _icons?.ExerciseAsync() ?? throw new InvalidOperationException("No desktop icons.");

    public void Dispose()
    {
        _icons?.Dispose();
        _board?.Dispose();
        if (ContextMenu != null) ContextMenu.IsOpen = false;
    }
}

public partial class App
{
    private readonly List<(DesktopSurface Surface, DesktopHost Host, string Device)> _surfaces = [];
    private HwndSource? _customSource;
    private Dictionary<string,string> _customKeys = [];
    private const int CustomBase = 0x5600;
    private bool _desktopDamaged;

    private void LoadPersonalisation()
    {
        try { DesktopPreferences.Current = DesktopPreferences.Load(Profile.Folder); }
        catch (Exception ex) when (FilesWindow.Expected(ex) || ex is JsonException)
        {
            _desktopDamaged = true;
            _notices.Post("personalise", "Desktop settings unavailable",
                "Daybreak kept desktop.json unchanged and used defaults. Check the file in the Daybreak settings folder.", "settings");
        }
        NativeTaskbar.UseNative(DesktopPreferences.Current.DirectTaskbar &&
            Environment.GetEnvironmentVariable("DAYBREAK_TASKBAR")!="wpf");
    }

    internal bool StoreTaskbarRenderer(bool enabled)
    {
        if(_desktopDamaged || _terminating || _dialogOpen)return false;
        if(SavePersonalisation(DesktopPreferences.Current with {DirectTaskbar=enabled}) is not {} error)return true;
        MessageBox.Show(error,"Taskbar rendering",MessageBoxButton.OK,MessageBoxImage.Warning);
        return false;
    }

    private void ShowPersonalise(Window? owner)
    {
        if (_desktopDamaged)
        {
            MessageBox.Show("Check or rename desktop.json before saving changes in\n" + Profile.Folder,
                "Personalise", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Personalise? dialog = null;
        dialog = new Personalise(false, owner, _activity.Id, _profile.PulsePrivate,
            SavePersonalisation, () => ShowGallery(dialog));
        dialog.ShowDialog();
    }

    private void ShowGallery(Window? owner)
    {
        if (_profile.PulsePrivate)
        {
            MessageBox.Show("Turn off Private display before opening the gallery.", "Widget gallery");
            return;
        }
        WidgetBoard.OpenGallery(owner, false, () => { if (Desktop) RefreshSurfaces(); });
    }

    private void ToggleTaskbarAutoHide()
    {
        if (_desktopDamaged) { ShowPersonalise(DialogOwner); return; }
        var current = DesktopPreferences.Current;
        if (SavePersonalisation(current with { BarAutoHide = !current.BarAutoHide }) is { } error)
            MessageBox.Show(error, "Daybreak taskbar", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private string? SavePersonalisation(DesktopPreferences next)
    {
        bool running = Desktop && _profile.CommandCentre;
        var previous = DesktopPreferences.Current;
        bool keysChanged = running && next.Shortcuts != previous.Shortcuts;
        if (keysChanged && BindCustomKeys(next.Shortcuts) is { } conflict) return conflict;
        try { next.Save(Profile.Folder); }
        catch (Exception ex) when (FilesWindow.Expected(ex))
        {
            if (keysChanged) BindCustomKeys(previous.Shortcuts);
            return "Couldn’t save desktop.json. Check your settings folder.";
        }
        DesktopPreferences.Current = next;
        if (running)
        {
            if (previous.BarTop != next.BarTop || previous.BarSize != next.BarSize || previous.BarAutoHide != next.BarAutoHide)
                _bar?.ApplyTaskbarStyle();
            // A taskbar-only change keeps the wallpaper and widget windows alive.
            if (next with { BarTop = previous.BarTop, BarSize = previous.BarSize, BarAutoHide = previous.BarAutoHide,
                DirectTaskbar=previous.DirectTaskbar } == previous)
                return null;
            if (!next.Hidden.SequenceEqual(previous.Hidden)) ShowDesktop();
            else RefreshSurfaces();
        }
        return null;
    }

    private void ToggleIcons()
    {
        var previous = DesktopPreferences.Current;
        if (_dialogOpen || _terminating || _desktopDamaged || _profile.PulsePrivate || !previous.Enabled) return;
        if (SavePersonalisation(previous with { Icons = !previous.Icons }) is { } error)
            MessageBox.Show(error, "Desktop icons", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void RefreshSurfaces()
    {
        ReleaseSurfaces();
        var p = DesktopPreferences.Current;
        if (_profile.CommandCentre && Desktop && !_terminating)
        {
            bool widgets = !_profile.PulsePrivate && WidgetBoard.HasWidgets(false);
            foreach (var display in _displays)
            {
                bool primary = display.Device == null;
                if (!p.Enabled && !(primary && widgets)) continue;
                string device = display.Device ?? DesktopPreferences.Primary;
                var surface = new DesktopSurface(false, null, device, p.Enabled,
                    primary && p.Enabled && p.Icons && !_profile.PulsePrivate, primary && widgets,
                    ShowFiles, () => Dispatch("personalise"), () => Dispatch("gallery"),
                    primary && p.Enabled && !_profile.PulsePrivate ? ToggleIcons : null);
                if (p.Enabled) DesktopBackdrop.Paint(surface, p.Picture(device, _activity.Id));
                var host = new DesktopHost(surface, display.Bounds);
                _surfaces.Add((surface,host,device));
                host.Show();
            }
            // Windows keeps an owned window above its owner even when the
            // user clicks an icon or dismisses a desktop context menu.
            if (p.Enabled)
                for (int i = 0; i < _hosts.Count; i++)
                {
                    string display = DisplayFor(_board.Groups[i].Name).Device ?? DesktopPreferences.Primary;
                    _hosts[i].Owner = _surfaces.First(s => s.Device == display).Host;
                }
        }
        OrderWidgets();
    }

    private void WorkspaceDesktopChanged()
    {
        UpdateWorkIndicator();
        SyncWorkspaceLibrary();
        RefreshHeading();
        var p = DesktopPreferences.Current;
        if (p.Enabled && !_terminating)
            foreach (var item in _surfaces)
                DesktopBackdrop.Paint(item.Surface, p.Picture(item.Device, _activity.Id));
    }

    private void RefreshHeading()
    {
        if (!Desktop) return;
        var prefs = DesktopPreferences.Current;
        var device = DisplayFor(_board.Heading.Name).Device ?? DesktopPreferences.Primary;
        bool dark = _profile.CommandCentre && prefs.Enabled && prefs.Picture(device, _activity.Id) is "Dusk" or "Forest" or "Ocean";
        _board.SetHeadingInk(_profile.LightHeading || dark);
    }

    private void OrderSurfaces()
    {
        RefreshHeading();
        foreach (var (surface, host, device) in _surfaces)
        {
            if (device == DesktopPreferences.Primary)
                surface.Avoid(_hosts.Where(h => h.IsVisible).Select(h =>
                    new Rect(h.Left - host.Left, h.Top - host.Top, h.Width, h.Height)).ToArray());
            host.SendBack();
        }
    }

    private void ReleaseSurfaces()
    {
        // Closing a WPF owner also closes its owned windows. Detach first
        // so an icon toggle can reuse the live widget and its state.
        foreach (var widget in _hosts)
            if (widget.Owner != null) widget.Owner = null;
        foreach (var item in _surfaces)
        {
            item.Surface.Dispose();
            item.Host.Release();
        }
        _surfaces.Clear();
    }

    private void SyncCustomKeys()
    {
        if (!_profile.CommandCentre || !Desktop) { ReleaseCustomKeys(); return; }
        if (BindCustomKeys(DesktopPreferences.Current.Shortcuts) is { } message)
            _notices.Post("personalise-keys", "Custom shortcuts unavailable", message, "personalise");
    }

    // Reserve new combinations before releasing the old ones. If Windows
    // reports a conflict, discard only the registrations from this attempt.
    private string? BindCustomKeys(Dictionary<string,string> next)
    {
        if (_customSource == null)
        {
            _customSource = HwndSource.FromHwnd(new WindowInteropHelper(_preview).Handle);
            if (_customSource == null) return "Daybreak can't register shortcuts yet.";
            _customSource.AddHook(CustomKeyMessage);
        }
        nint hwnd = _customSource.Handle;
        var added = new List<char>();
        foreach (var value in next.Values.Except(_customKeys.Values))
        {
            if (RegisterHotKey(hwnd, CustomBase + value[0], 0x4003, value[0])) { added.Add(value[0]); continue; }
            foreach (var c in added) UnregisterHotKey(hwnd, CustomBase + c);
            return "Ctrl+Alt+" + value + " is already in use. Choose another shortcut.";
        }
        foreach (var value in _customKeys.Values.Except(next.Values)) UnregisterHotKey(hwnd, CustomBase + value[0]);
        _customKeys = new(next);
        return null;
    }

    private nint CustomKeyMessage(nint hwnd, int message, nint key, nint info, ref bool handled)
    {
        if (message != 0x0312 || _terminating || !_profile.CommandCentre || !Desktop) return 0;
        foreach (var pair in _customKeys)
            if (key == CustomBase + pair.Value[0])
            {
                handled = true;
                if (!_dialogOpen)
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (_shellPreview?.OwnsFocus == true) _shellPreview.UseShortcut(pair.Value[0]);
                        else Dispatch(pair.Key);
                    });
                break;
            }
        return 0;
    }

    private void ReleaseCustomKeys()
    {
        if (_customSource is { IsDisposed: false } source)
        {
            foreach (var value in _customKeys.Values) UnregisterHotKey(source.Handle, CustomBase + value[0]);
            source.RemoveHook(CustomKeyMessage);
        }
        _customKeys.Clear();
        _customSource = null;
    }
}
