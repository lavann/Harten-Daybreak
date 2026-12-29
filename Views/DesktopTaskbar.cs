using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

// Reuse Command Centre's window scan for the strip and its hover previews.
internal sealed class DesktopTaskbar : Window
{
    internal const int HeightDip = 52;
    private const int Slot = 48;
    private readonly ShellBar _shell;
    private readonly TaskbarReveal _reveal;
    private readonly Border _frame;
    private TaskbarStyle _style;
    private bool _startVisible;
    private readonly WindowPreviewHover _previews;
    private readonly TaskbarReorder _reorder;
    private readonly Dictionary<string, RunningApps.AppButton> _buttons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Button> _launchers = new(StringComparer.Ordinal);
    private TaskbarPinController? _buttonOwner;
    private readonly StackPanel _items = Row();
    private readonly Grid _lane = new() { ClipToBounds = true };
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        HorizontalAlignment = HorizontalAlignment.Left, PanningMode = PanningMode.HorizontalOnly, Focusable = false
    };
    private readonly TextBlock _brand = Label("Start"), _files = Label("Files"), _count = Label("0");
    private readonly TextBlock _time = Label("", 14), _date = Label("", 11, Theme.BarMuted);
    private readonly TextBlock _number = Label("", 10, Theme.Bar);
    private readonly Border _badge;
    private readonly Button _picker, _back, _forward, _tray, _bell, _clock, _keyboard;
    private bool _showKeyboard;
    private readonly StackPanel _sensors = Row();
    private string? _active;
    private bool _released;
    private nint _lastForeground, _activatingFrom, _pressedFrom;

    // Windows activates the bar before WPF raises Click. Only associate
    // the previous foreground with this particular left-button gesture.
    internal nint ClickForeground
    {
        get
        {
            nint current = WorkspaceWindows.Foreground;
            return _pressedFrom != 0 && (current == 0 || current == new WindowInteropHelper(this).Handle)
                ? _pressedFrom : current;
        }
    }

    internal event Action<string, Button?>? Command;
    internal event Action<SwitchGroup?>? Selected;
    internal event Action? Failed;
    internal event Action? PlacementChanged;
    internal bool Reserved => _shell.IsRegistered;
    internal bool AtTop => _style.Top;
    internal Func<bool>? HoldOpen { get; init; }
    internal Func<bool>? IsDaybreakOnly { get; init; }
    internal ShellBar Placement => _shell;
    internal event Action? VisualPositionChanged;
    internal string? Device { get; }
    internal Button StartButton { get; }
    private Button FilesButton { get; }

    internal void ShowDesktopKeys(bool windowsKey, bool altTab, bool files = false)
    {
        StartButton.ToolTip = windowsKey ? "Daybreak Start · Win" : "Daybreak Start";
        AutomationProperties.SetAcceleratorKey(StartButton, windowsKey ? "Win" : "");
        FilesButton.ToolTip = files ? "Daybreak Files · Win+E" : "Daybreak Files";
        AutomationProperties.SetAcceleratorKey(FilesButton, files ? "Win+E" : "");
        AutomationProperties.SetHelpText(_picker, altTab ? "Hold Alt and tap Tab to switch windows." : "");
    }
    internal Action<LiveWindow>? PreviewSelected { get; set; }
    internal bool PreviewsEnabled
    {
        get => _previews.Enabled;
        set
        {
            if (_previews.Enabled == value) return;
            HidePreview();
            _previews.Enabled = value;
            foreach (var button in _buttons.Values) ToolTipService.SetIsEnabled(button.Control, !value);
        }
    }
    internal void HidePreview() => _previews.Hide();

    internal DesktopTaskbar() : this(null) { }

    internal DesktopTaskbar(string? device)
    {
        _previews = new WindowPreviewHover(this);
        _reorder = new TaskbarReorder(_items,b => b.CommandParameter as string,MoveApp,HidePreview,_scroll);
        Device = device;
        Title = "Taskbar · Harten Daybreak";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowActivated = ShowInTaskbar = false;
        Topmost = true;
        Height = HeightDip;
        FontFamily = new FontFamily("Segoe UI");
        Background = Theme.Bar;
        Foreground = Theme.BarInk;
        UseLayoutRounding = true;
        var root = new DockPanel { Margin = new Thickness(7, 0, 7, 0) };
        Content = _frame = new Border
        {
            BorderBrush = Theme.BarAlt, BorderThickness = new Thickness(0, 1, 0, 0), Child = root
        };
        var left = Row();
        var right = Row();
        DockPanel.SetDock(right, Dock.Right);
        root.Children.Add(left);
        root.Children.Add(right);
        root.Children.Add(_lane);

        using var asset = Application.GetResourceStream(new Uri("Assets/Daybreak.ico", UriKind.Relative)).Stream;
        var logo = new Image
        {
            Width = 28, Height = 28, Source = new IconBitmapDecoder(asset, BitmapCreateOptions.None,
                BitmapCacheOption.OnLoad).Frames.MaxBy(image => image.PixelWidth)
        };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        _brand.Margin = _files.Margin = new Thickness(8, 0, 1, 0);
        StartButton = ActionButton(Row(logo, _brand), "Daybreak Start", "search");
        left.Children.Add(StartButton);
        FilesButton = ActionButton(Row(Glyph("\uE8B7", Theme.BarWarm), _files), "Daybreak Files", "daybreak-files");
        left.Children.Add(FilesButton);
        var arrange = ActionButton(Glyph("\uE89F", Theme.BarCool), "Arrange windows", "arrange");
        left.Children.Add(arrange);
        _count.Margin = new Thickness(6, 0, 0, 0);
        _picker = ActionButton(Row(Glyph("\uE7C4", Theme.BarAccent), _count), "Open windows");
        _picker.Click += (_, _) => Selected?.Invoke(null);
        _picker.Background = Theme.BarAlt;
        left.Children.Add(_picker);

        _scroll.Content = _items;
        AutomationProperties.SetName(_scroll, "Pinned and running applications");
        _back = ActionButton(Glyph("\uE76B", Theme.BarMuted, 15), "Previous applications");
        _forward = ActionButton(Glyph("\uE76C", Theme.BarMuted, 15), "Next applications");
        _back.HorizontalAlignment = HorizontalAlignment.Left;
        _forward.HorizontalAlignment = HorizontalAlignment.Right;
        _back.Click += (_, _) => _scroll.ScrollToHorizontalOffset(_scroll.HorizontalOffset - Slot);
        _forward.Click += (_, _) => _scroll.ScrollToHorizontalOffset(_scroll.HorizontalOffset + Slot);
        _scroll.PreviewMouseWheel += (_, e) =>
        {
            if (_scroll.ScrollableWidth <= 0) return;
            _scroll.ScrollToHorizontalOffset(_scroll.HorizontalOffset - Math.Sign(e.Delta) * Slot);
            e.Handled = true;
        };
        _scroll.ScrollChanged += (_, e) =>
        {
            if (e.HorizontalChange != 0) HidePreview();
            _back.IsEnabled = _scroll.HorizontalOffset > .5;
            _forward.IsEnabled = _scroll.ScrollableWidth - _scroll.HorizontalOffset > .5;
        };
        _lane.Children.Add(_scroll);
        _lane.Children.Add(_back);
        _lane.Children.Add(_forward);
        _lane.SizeChanged += (_, _) => ArrangeLane();

        _keyboard = ActionButton(Glyph("\uE765", Theme.BarInk, 19), "Show Windows On-Screen Keyboard", "osk");
        _keyboard.Visibility = Visibility.Collapsed;
        right.Children.Add(_keyboard);
        _sensors.Children.Add(Glyph("\uE774", Theme.BarInk, 17));
        _sensors.Children.Add(Glyph("\uE767", Theme.BarInk, 17));
        _tray = ActionButton(Row(Glyph("\uE70E", Theme.BarInk, 14), _sensors), "Daybreak tray", "daybreak-tray");
        right.Children.Add(_tray);
        _badge = new Border
        {
            Child = _number, Background = Theme.BarAccent, CornerRadius = new CornerRadius(8),
            MinWidth = 16, Height = 16, Padding = new Thickness(3, 0, 3, 0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top
        };
        _bell = ActionButton(new Grid
        {
            Width = 36, Height = 34, Children = { Glyph("\uEA8F", Theme.BarInk), _badge }
        }, "Notifications", "notifications");
        _bell.Padding = new Thickness(2, 0, 2, 0);
        right.Children.Add(_bell);
        _clock = ActionButton(new StackPanel { Children = { _time, _date } }, "Date and time settings", "date");
        right.Children.Add(_clock);
        SetUnread(0);
        SetClock(DateTime.Now);
        var arrangeItem = new MenuItem { Header = "Arrange windows" };
        arrangeItem.Click += (_, _) => Command?.Invoke("arrange", arrange);
        var personalise = new MenuItem { Header = "Personalise desktop…" };
        personalise.Click += (_, _) => Command?.Invoke("personalise", null);
        var hide = new MenuItem { Header = device == null ? "Hide Daybreak taskbar" : "Hide secondary taskbars" };
        hide.Click += (_, _) => HideRequested();
        ContextMenu = new ContextMenu { Background = Theme.Card, Foreground = Theme.Ink, Items = { personalise, arrangeItem, hide } };
        TaskbarReveal.AddToggle(ContextMenu, () => DesktopPreferences.Current.BarAutoHide,
            () => Command?.Invoke("toggle-taskbar-auto-hide", null));
        if (device == null)
        {
            var mode = new MenuItem();
            mode.Click += (_, _) => Command?.Invoke("toggle-daybreak-only", null);
            ContextMenu.Items.Insert(1, mode);
            ContextMenu.Opened += (_, _) =>
            {
                bool guarded = IsDaybreakOnly?.Invoke() == true;
                mode.Header = guarded ? "Restore Windows taskbar" : "Use Daybreak taskbar only";
                mode.InputGestureText = guarded ? "Ctrl+Alt+Shift+F11" : "";
            };
        }
        root.SizeChanged += (_, e) =>
        {
            _brand.Visibility = _files.Visibility = e.NewSize.Width >= 630 ? Visibility.Visible : Visibility.Collapsed;
            arrange.Visibility = e.NewSize.Width >= 480 ? Visibility.Visible : Visibility.Collapsed;
            _sensors.Visibility = e.NewSize.Width >= 530 ? Visibility.Visible : Visibility.Collapsed;
            _keyboard.Visibility = _showKeyboard && e.NewSize.Width >= 560 ? Visibility.Visible : Visibility.Collapsed;
            _date.Visibility = e.NewSize.Width >= 400 ? Visibility.Visible : Visibility.Collapsed;
        };
        _shell = new ShellBar(this, false, false, HeightDip, horizontal: true, device: device);
        _shell.Failed += () => Failed?.Invoke();
        _shell.PlacementChanged += () => PlacementChanged?.Invoke();
        _shell.VisualPositionChanged += () => VisualPositionChanged?.Invoke();
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(TaskbarMouse);
        _reveal = new TaskbarReveal(this, () => _startVisible || _previews.Open || _reorder.Busy ||
            HoldOpen?.Invoke() == true || ContextMenu?.IsOpen == true ||
            _items.Children.OfType<Button>().Any(b => b.ContextMenu?.IsOpen == true), ShowBar);
        Closed += (_, _) => { _reorder.Dispose(); _reveal.Dispose(); _shell.Dispose(); };
        ApplyTaskbarStyle();
    }

    internal void ApplyTaskbarStyle()
    {
        var p = DesktopPreferences.Current;
        var style = new TaskbarStyle(p.BarTop, p.BarSize, p.BarAutoHide);
        if (_released || _style == style) return;
        _reorder.Cancel();
        _style = style;
        HidePreview();
        double scale = style.Height(false) / (double)HeightDip;
        _frame.LayoutTransform = new ScaleTransform(scale, scale);
        _frame.BorderThickness = style.Top ? new Thickness(0, 0, 0, 1) : new Thickness(0, 1, 0, 0);
        _shell.ConfigureTaskbar(style);
        _reveal.Apply(style.AutoHide);
    }

    internal void HoldStart(bool open)
    {
        _startVisible = open;
        if (open) _reveal.Reveal();
    }

    internal void ExerciseReveal(bool show)
    {
        if (!ShellTrial.Hosted || !_style.AutoHide || !Reserved)
            throw new InvalidOperationException("A hosted auto-hide taskbar is required.");
        _reveal.Set(show);
    }

    private void ShowBar(bool show)
    {
        if (_released) return;
        _frame.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Background = show ? Theme.Bar : Theme.BarAccent;
        _shell.SetRevealed(show);
        if (show) UpdateLayout();
    }

    internal void KeyboardStatus(bool enabled, bool visible)
    {
        _showKeyboard = enabled;
        _keyboard.Visibility = enabled && _frame.ActualWidth >= 574 ? Visibility.Visible : Visibility.Collapsed;
        _keyboard.Background = visible ? Theme.BarAlt : Brushes.Transparent;
        Describe(_keyboard, visible ? "Windows On-Screen Keyboard is visible" : "Show Windows On-Screen Keyboard");
    }

    private nint TaskbarMouse(nint hwnd, int message, nint w, nint l, ref bool handled)
    {
        const int activate = 0x21, down = 0x201, up = 0x202, twice = 0x203;
        // GetForegroundWindow can briefly return NULL while Windows
        // deactivates another input queue, even in WM_MOUSEACTIVATE.
        // Keep the last real foreground seen during hit testing as backup.
        if (message == 0x84) // WM_NCHITTEST
        {
            nint current = WorkspaceWindows.Foreground;
            if (current != 0) _lastForeground = current;
        }
        else if (message == activate)
        {
            _activatingFrom = WorkspaceWindows.Foreground;
            if (_activatingFrom == 0) _activatingFrom = _lastForeground;
            if (_keyboard.IsMouseOver || _items.IsMouseOver || FilesButton.IsMouseOver)
            {
                handled = true;
                return 3; // MA_NOACTIVATE. Leave foreground with the app until Click.
            }
        }
        else if (message is down or twice)
        {
            _pressedFrom = _activatingFrom != 0 ? _activatingFrom : WorkspaceWindows.Foreground;
            _activatingFrom = 0;
        }
        else if (message is up or 0x215 or 0x1f or 0x204 or 0x207) // release, cancel or other button
        {
            _activatingFrom = 0;
            // ButtonBase releases capture before invoking Click on this same message.
            if (_pressedFrom != 0) Dispatcher.InvokeAsync(() => _pressedFrom = 0);
        }
        return 0;
    }

    internal void Start()
    {
        var area = Device == null ? SystemParameters.WorkArea : _shell.WorkArea(this);
        Left = area.Left;
        Height = _style.Height(false);
        Top = AtTop ? area.Top : area.Bottom - Height;
        Width = area.Width;
        Show();
        _shell.Attach();
    }

    internal void RefreshPlacement() => _shell.RequestRefresh();
    internal Rect TrayArea(Visual reference) => _shell.WorkArea(reference);

    internal void Release()
    {
        if (_released) return;
        _released = true;
        _reorder.Dispose();
        _reveal.Dispose();
        HidePreview();
        if (ContextMenu != null) ContextMenu.IsOpen = false;
        _shell.Dispose();
        foreach (string key in _buttons.Keys.ToArray()) Retire(key);
        foreach (var button in _launchers.Values) Disable(button);
        _launchers.Clear();
        _items.Children.Clear();
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_released) return;
        e.Cancel = true;
        HideRequested();
    }

    private void HideRequested() =>
        Command?.Invoke(Device == null ? "toggle-taskbar" : "toggle-extra-taskbars", null);

    internal void SetClock(DateTime now)
    {
        string time = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        string date = now.ToString("d MMM", CultureInfo.InvariantCulture);
        if (_time.Text == time && _date.Text == date) return;
        _time.Text = time;
        _date.Text = date;
        Describe(_clock, $"{now:D} · {time} · Date and time settings");
    }

    internal void SetSystemStatus(string audio, string network, string power) =>
        Describe(_tray, $"Daybreak tray\nAudio · {audio}\nNetwork · {network}\nPower · {power}");

    internal void SetUnread(int count)
    {
        count = Math.Max(0, count);
        _badge.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _number.Text = count > 99 ? "99+" : count.ToString();
        Describe(_bell, $"Notifications · {count} unread");
    }

    private bool MoveApp(string source,string target,bool after)
    {
        if (_released || !IsEnabled || !Reserved || _buttonOwner==null) return false;
        return _buttonOwner.Move(source,target,after);
    }

    internal void UpdateApps(bool enabled, IReadOnlyList<SwitchGroup> groups, Func<LiveWindow, ImageSource?> icon,
        bool shortcut, bool unavailable, TaskbarPinController? pins = null)
    {
        if (_released) return;
        nint foreground = WorkspaceWindows.Foreground;
        if (foreground != 0) _lastForeground = foreground;
        // Menus, pending icon reads and launch callbacks capture the old
        // controller. Retire those controls even if the new store has the
        // same keys, so a delayed click can't affect the previous workspace.
        if (!ReferenceEquals(_buttonOwner, pins))
        {
            _reorder.Cancel();
            foreach (string key in _buttons.Keys.ToArray()) Retire(key);
            foreach (var button in _launchers.Values)
            {
                Disable(button);
                _items.Children.Remove(button);
            }
            _launchers.Clear();
            _buttonOwner = pins;
            _active = null;
        }
        _picker.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (!enabled || unavailable) groups = [];
        int total = groups.Sum(group => group.Windows.Count);
        _count.Text = unavailable ? "!" : total.ToString();
        string hint = unavailable ? "Open windows · Check again" : $"Open windows · {total}";
        Describe(_picker, shortcut ? hint + " · Ctrl+Alt+W" : hint);
        AutomationProperties.SetAcceleratorKey(_picker, shortcut ? "Ctrl+Alt+W" : "");

        var local = groups.ToDictionary(group => group.Key, StringComparer.Ordinal);
        var pinned = enabled && pins != null ? pins.Store.Items : [];
        foreach (var key in _buttons.Keys.Where(key => !local.ContainsKey(key)).ToArray()) Retire(key);
        foreach (var key in _launchers.Keys.Where(k => local.ContainsKey(k) || !pinned.Any(p => p.Key == k)).ToArray())
        {
            Disable(_launchers[key]);
            _items.Children.Remove(_launchers[key]);
            _launchers.Remove(key);
        }
        string? active = null;
        int i = 0;
        var order = enabled && pins != null ? pins.Store.Arrange(groups) : TaskbarPins.Order(pinned, groups);
        foreach (string key in order)
        {
            var pin = pins?.Store.Find(key);
            if (!local.TryGetValue(key, out var group))
            {
                if (!_launchers.TryGetValue(key, out var launch))
                    _launchers.Add(key, launch = Launcher(pins!, pin!));
                launch.IsEnabled = !unavailable;
                Place(i++, launch);
                continue;
            }
            if (_buttons.TryGetValue(key, out var prior) && !prior.SameTargets(group)) Retire(key);
            var image = icon(group.Windows[0]);
            if (!_buttons.TryGetValue(key, out var button))
            {
                button = new RunningApps.AppButton(g => Selected?.Invoke(g));
                button.Control.Margin = new Thickness(1, 0, 1, 0);
                button.Control.CommandParameter = key;
                pins?.Attach(button.Control, key, group.Windows[0], image, _reorder);
                _previews.Watch(key, button.Control);
                _buttons.Add(key, button);
            }
            Place(i++, button.Control);
            button.Show(group, image, false, horizontal: true);
            ShowPin(button.Control, pin != null);
            if (group.Active) active = group.Key;
        }
        ArrangeLane();
        if (active != null && _active != active && !_reorder.Busy && !IsMouseOver && !IsKeyboardFocusWithin)
            _buttons[active].Control.BringIntoView();
        _active = active;
        _previews.Update(groups);
    }

    private void Retire(string key)
    {
        var button = _buttons[key];
        _previews.Retire(button.Control);
        Disable(button.Control);
        button.Retire();
        _items.Children.Remove(button.Control);
        _buttons.Remove(key);
    }

    private static void Disable(Button button)
    {
        if (button.ContextMenu != null) button.ContextMenu.IsOpen = false;
        button.IsEnabled = false;
    }

    private void Place(int index, Button button)
    {
        if (index < _items.Children.Count && _items.Children[index] == button) return;
        _items.Children.Remove(button);
        _items.Children.Insert(index, button);
    }

    private Button Launcher(TaskbarPinController pins, TaskbarPin pin)
    {
        var icon = new Image { Width = 24, Height = 24 };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var fallback = Label(StringInfo.GetNextTextElement(pin.Name).ToUpperInvariant(), 17);
        var holder = new Grid { Width = 46, Height = 38, Children = { icon, fallback } };
        var button = ActionButton(holder, $"{pin.Name} · Pinned · Open or switch");
        button.Padding = new Thickness(0);
        button.Margin = new Thickness(1, 0, 1, 0);
        button.Click += (_, _) => pins.Open(button, pin);
        button.CommandParameter = pin.Key;
        pins.Attach(button, pin.Key, null, null, _reorder);
        pins.SetIcon(button, pin, icon, fallback);
        ShowPin(button, true);
        return button;
    }

    private static void ShowPin(Button button, bool pinned)
    {
        if (button.Content is not Grid grid) return;
        if (button.Tag is not TextBlock mark)
        {
            if (!pinned) return;
            mark = Glyph("\uE718", Theme.BarCool, 10);
            mark.HorizontalAlignment = HorizontalAlignment.Left;
            mark.VerticalAlignment = VerticalAlignment.Top;
            mark.IsHitTestVisible = false;
            grid.Children.Add(mark);
            button.Tag = mark;
        }
        mark.Visibility = pinned ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(button, pinned ? "Pinned" : "");
    }

    private void ArrangeLane()
    {
        int slots = (int)(_lane.ActualWidth / Slot);
        bool arrows = slots >= 3 && _items.Children.Count > slots;
        _back.Visibility = _forward.Visibility = arrows ? Visibility.Visible : Visibility.Collapsed;
        _scroll.Margin = new Thickness(arrows ? Slot : 0, 0, 0, 0);
        _scroll.Width = Slot * (arrows ? slots - 2 : slots);
    }

    private Button ActionButton(UIElement content, string name, string? command = null)
    {
        var button = new Button
        {
            Content = content, Height = 40, MinWidth = 40, Padding = new Thickness(9, 0, 9, 0),
            Margin = new Thickness(2, 0, 2, 0), Cursor = Cursors.Hand,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        button.SetResourceReference(StyleProperty, "Flat");
        Describe(button, name);
        if (command != null) button.Click += (_, _) => Command?.Invoke(command, button);
        return button;
    }

    private static void Describe(Button button, string name)
    {
        if (button.ToolTip as string == name) return;
        button.ToolTip = name;
        AutomationProperties.SetName(button, name);
    }

    private static StackPanel Row(params UIElement[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    private static TextBlock Label(string text, double size = 13, Brush? color = null) => new()
    {
        Text = text, Foreground = color ?? Theme.BarInk, FontWeight = FontWeights.SemiBold,
        FontSize = size, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
    };

    private static TextBlock Glyph(string symbol, Brush color, double size = 20) => new()
    {
        Text = symbol, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        FontSize = size, Foreground = color, Width = size + 4, TextAlignment = TextAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
    };
}
