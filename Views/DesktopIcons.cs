using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

// The wallpaper and widgets belong to the host. This transparent hit surface
// owns only its icon positions. Dragging never performs a filesystem move.
internal sealed partial class DesktopIcons : Grid, IDisposable
{
    private const double PitchX = 100, PitchY = 92, Inset = 8;
    private readonly bool _shell;
    private readonly string _folder;
    private readonly string? _common;
    private readonly Action<string, string?> _openFiles;
    private readonly Action _personalise;
    private readonly Action? _gallery;
    internal Action? HideIcons { get; init; }
    // Changing a wallpaper or hiding icons can recreate the surface.
    // Keep temporary shell positions only for the lifetime of that window.
    private static readonly ConditionalWeakTable<Window, Dictionary<(string, string), DesktopIconsLayout>> ShellLayouts = new();
    private DesktopIconsLayout _layout;
    private readonly Canvas _canvas = new();
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(320) };
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, Button> _buttons = [];
    private Dictionary<string, IconCell> _placed = [];
    private List<IconCell> _cells = [];
    private Rect[] _exclusions = [];
    private FileSystemWatcher? _personalWatcher, _commonWatcher;
    private DesktopListing? _listing;
    private ContextMenu? _menu;
    private int _queued;
    private bool _reading, _disposed, _opening, _unavailable;
    private Button? _pressed;
    private Point _origin, _offset;
    private bool _dragging;

    internal DesktopIcons(bool shell, string? folder, string device,
        Action<string, string?> openFiles, Action personalise, Action? gallery = null)
    {
        _shell = shell;
        _folder = folder ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolderOption.DoNotVerify);
        if (folder == null) _common = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory,
            Environment.SpecialFolderOption.DoNotVerify);
        _openFiles = openFiles;
        _personalise = personalise;
        _gallery = gallery;
        _layout = new(shell ? null : Profile.Folder, device, _folder);
        Background = Brushes.Transparent;
        Focusable = ClipToBounds = UseLayoutRounding = true;
        AutomationProperties.SetName(this, "Desktop");
        AutomationProperties.SetHelpText(this, "Right-click or press Shift+F10 for desktop actions.");
        KeyboardNavigation.SetIsTabStop(this, true);
        Children.Add(_canvas);
        Loaded += (_, _) =>
        {
            if (_shell && Window.GetWindow(this) is { } owner)
            {
                var layouts = ShellLayouts.GetOrCreateValue(owner);
                if (layouts.TryGetValue((device, _folder), out var existing)) _layout = existing;
                else layouts[(device, _folder)] = _layout;
            }
            _ = RefreshAsync();
        };
        SizeChanged += (_, _) => Reflow();
        PreviewKeyDown += Keys;
        PreviewMouseMove += Drag;
        MouseLeftButtonDown += (_, _) => { if (Window.GetWindow(this)?.IsActive == true) Focus(); };
        MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var icon = FindIcon(e.OriginalSource as DependencyObject);
            ShowMenu(icon, pointer: true);
        };
        _refresh.Tick += (_, _) =>
        {
            if (_pressed != null || _menu?.IsOpen == true || _opening || _reading) return;
            _refresh.Stop();
            _ = RefreshAsync();
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _refresh.Stop();
        _personalWatcher?.Dispose();
        _commonWatcher?.Dispose();
        _lifetime.Cancel();
        _lifetime.Dispose();
        if (_menu != null) _menu.IsOpen = false;
        EndDrag();
    }

    private void Watch(ref FileSystemWatcher? watcher, string? path)
    {
        if (watcher?.Path == path) return;
        watcher?.Dispose();
        watcher = null;
        if (path == null) return;
        // Coalesce bursts (folder copies, saves via temporary files, etc.)
        // before dispatching. Manual refresh remains available without a watcher.
        void Schedule(object sender, EventArgs args)
        {
            if (Interlocked.Exchange(ref _queued, 1) != 0) return;
            Dispatcher.InvokeAsync(() =>
            {
                Interlocked.Exchange(ref _queued, 0);
                if (!_disposed) _refresh.Start();
            }, DispatcherPriority.Background);
        }
        try
        {
            watcher = new FileSystemWatcher(path)
            {
                NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName |
                    NotifyFilters.Attributes | NotifyFilters.LastWrite
            };
            watcher.Changed += Schedule;
            watcher.Renamed += Schedule;
            watcher.Created += Schedule;
            watcher.Deleted += Schedule;
            watcher.Error += Schedule;
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (FilesWindow.Expected(ex)) { watcher?.Dispose(); watcher = null; }
    }

    private async Task RefreshAsync()
    {
        if (_disposed || _reading) return;
        _reading = true;
        var token = _lifetime.Token;
        try
        {
            DesktopListing? listing;
            try { listing = await Task.Run(() => DesktopItems.Read(_folder, token, _common), token); }
            catch (Exception ex) when (FilesWindow.Expected(ex)) { listing = null; }
            if (_disposed) return;
            if (_pressed != null || _opening || _menu?.IsOpen == true) { _refresh.Start(); return; }
            _listing = listing;
            _unavailable = listing == null;
            Watch(ref _personalWatcher, listing?.Personal);
            Watch(ref _commonWatcher, listing?.Common);
            var current = listing?.Items.ToHashSet();
            foreach (var (name, button) in _buttons.ToArray())
                if (current == null || !current.Contains((FileItem)button.Tag)) _buttons.Remove(name);
            Reflow();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { _reading = false; }
    }

    internal void SetExclusions(IEnumerable<Rect> rectangles)
    {
        Rect[] next = rectangles.Where(r => !r.IsEmpty).ToArray();
        if (_exclusions.SequenceEqual(next)) return;
        _exclusions = next;
        Reflow();
    }

    private static Point At(IconCell cell) => new(Inset + cell.Column * PitchX, Inset + cell.Row * PitchY);

    private void Reflow()
    {
        if (_disposed) return;
        EndDrag();
        int columns = Math.Clamp((int)((ActualWidth - Inset * 2) / PitchX), 0, 1024);
        int rows = Math.Clamp((int)((ActualHeight - Inset * 2) / PitchY), 0, 1024);
        var available = new List<IconCell>();
        for (int x = 0; x < columns; x++)
            for (int y = 0; y < rows; y++)
            {
                var cell = new IconCell(x, y);
                var bounds = new Rect(At(cell), new Size(PitchX, PitchY));
                if (!_exclusions.Any(r => r.IntersectsWith(bounds))) available.Add(cell);
            }
        var items = _listing?.Items ?? [];
        bool more = available.Count != 0 && (_listing?.Truncated == true || items.Length > available.Count);
        var overflow = more ? available[^1] : default;
        if (more) available.RemoveAt(available.Count - 1);
        _cells = available;
        _placed = _layout.Arrange(items.Select(row => row.Name), _cells);

        var previous = Keyboard.FocusedElement as Button;
        _canvas.Children.Clear();
        foreach (var row in items)
        {
            if (!_placed.TryGetValue(row.Name, out var position)) continue;
            if (!_buttons.TryGetValue(row.Name, out var icon)) _buttons[row.Name] = icon = MakeButton(row);
            Place(icon, position);
        }
        if (more)
        {
            var all = Tile(null, "More files", "Open the full desktop folder in Daybreak Files");
            all.Click += (_, _) => OpenDesktop();
            Place(all, overflow);
        }
        else if (_unavailable && available.Count > 0)
        {
            var retry = Tile(null, "Retry", "Desktop folder unavailable. Click to retry.");
            retry.Click += (_, _) => _ = RefreshAsync();
            Place(retry, available[0]);
        }
        if (previous?.IsLoaded == true && _canvas.Children.Contains(previous)) previous.Focus();
    }

    private void Place(Button button, IconCell cell)
    {
        var point = At(cell);
        Canvas.SetLeft(button, point.X);
        Canvas.SetTop(button, point.Y);
        _canvas.Children.Add(button);
    }

    private static Button? FindIcon(DependencyObject? element)
    {
        while (element is Visual && element is not Button) element = VisualTreeHelper.GetParent(element);
        return element is Button { Tag: FileItem } icon ? icon : null;
    }

    private Button MakeButton(FileItem row)
    {
        var icon = Tile(row, row.Name, row.Name + "\n" + OpenLabel(row));
        icon.Click += (_, _) => _ = OpenAsync(row);
        icon.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (Window.GetWindow(this)?.IsActive == true) icon.Focus();
            if (e.ClickCount == 2) { _ = OpenAsync(row); return; }
            _origin = e.GetPosition(this);
            _offset = e.GetPosition(icon);
            if (icon.CaptureMouse()) _pressed = icon;
        };
        icon.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_pressed != icon) return;
            e.Handled = true;
            bool dropped = _dragging;
            var topLeft = DragOrigin(e);
            EndDrag();
            if (!dropped || _cells.Count == 0) return;
            var slot = _cells.MinBy(c => (At(c) - topLeft).LengthSquared);
            Move(row, slot);
        };
        icon.LostMouseCapture += (_, _) => { if (_pressed == icon) EndDrag(); };
        return icon;
    }

    private Point DragOrigin(MouseEventArgs e) => e.GetPosition(this) - (Vector)_offset;

    private void Drag(object sender, MouseEventArgs e)
    {
        if (_pressed == null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
        var distance = e.GetPosition(this) - _origin;
        if (!_dragging && Math.Abs(distance.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(distance.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragging = true;
        var point = DragOrigin(e);
        SetZIndex(_pressed, 1);
        _pressed.Opacity = .85;
        _pressed.RenderTransform = new TranslateTransform(
            Math.Clamp(point.X, 0, Math.Max(0, ActualWidth - PitchX)) - Canvas.GetLeft(_pressed),
            Math.Clamp(point.Y, 0, Math.Max(0, ActualHeight - PitchY)) - Canvas.GetTop(_pressed));
    }

    internal bool CancelDrag()
    {
        if (_pressed == null) return false;
        EndDrag();
        return true;
    }

    private void EndDrag()
    {
        if (_pressed == null) return;
        var button = _pressed;
        _pressed = null;
        _dragging = false;
        SetZIndex(button, 0);
        button.Opacity = 1;
        button.RenderTransform = Transform.Identity;
        if (button.IsMouseCaptured) button.ReleaseMouseCapture();
    }

    private void Move(FileItem item, IconCell slot)
    {
        bool saved = _layout.Move(_placed, item.Name, slot);
        Reflow();
        if (!saved) Notify("Daybreak couldn’t save this layout. Icon positions will last for this session.");
    }
}
