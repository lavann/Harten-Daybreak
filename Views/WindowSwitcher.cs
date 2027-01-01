using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed class WindowSwitcher : Window
{
    private readonly record struct Identity(nint Handle, uint Process, string App, string Session);
    private sealed record Row(LiveWindow Window, string App, string State, Button Button, Border Mark);
    private const int RowHeight = 58;
    private readonly bool _privacy;
    private readonly TaskbarPinController? _pins;
    private readonly Func<LiveWindow, ImageSource?> _icon;
    private readonly TextBlock _heading = Label("Open windows", Theme.Ink, 20, true);
    private readonly TextBlock _prompt = Label("", Theme.Muted, 14);
    private readonly TextBlock _empty = Label("", Theme.Muted, 14);
    private readonly TextBlock _count = Label("", Theme.Muted, 13);
    private readonly TextBlock _feedback = Label("", Theme.Muted, 12);
    private readonly TextBox _search = new()
    {
        Background = Brushes.Transparent, Foreground = Theme.Ink, CaretBrush = Theme.Accent, SelectionBrush = Theme.Accent,
        VerticalContentAlignment = VerticalAlignment.Center, FontSize = 15, BorderThickness = new Thickness(0),
        Padding = new Thickness(0), MaxLength = 180, TabIndex = 0
    };
    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        PanningMode = PanningMode.VerticalOnly, Focusable = false
    };
    private readonly Button _all = new();
    private readonly Button _previous, _next, _switch;
    private IReadOnlyList<SwitchGroup> _groups = [];
    private Row[] _rows = [];
    private Row? _selection;
    private nint _foreground;
    private bool _initialised, _closed, _scanFailed;

    internal string? GroupKey { get; private set; }
    internal bool AppMenuOpen => _rows.Any(r => r.Button.ContextMenu?.IsOpen == true);
    internal Action<LiveWindow>? SwitchRequested { get; set; }
    internal Action<LiveWindow>? ArrangeRequested { get; set; }
    private readonly Button _arrange;
    private readonly Button _recoverBar = new() { Content="Restore Windows taskbar", Visibility=Visibility.Collapsed,
        HorizontalAlignment=HorizontalAlignment.Left, Margin=new Thickness(0,0,0,8), Padding=new Thickness(10,5,10,5) };
    internal Action? RecoverBar {get;set;}
    internal void SwitchFailed()
    {
        Notice("Windows couldn’t switch to this window. Try Alt+Tab in Windows. Elevated apps can refuse a restore request.");
        if (RecoverBar!=null) _recoverBar.Visibility=Visibility.Visible;
    }

    internal WindowSwitcher(string? groupKey, bool privacy, Func<LiveWindow, ImageSource?> icon,
        TaskbarPinController? pins = null)
    {
        _pins = pins;
        GroupKey = groupKey;
        _privacy = privacy;
        _icon = icon;
        Title = "Open windows · Harten Daybreak";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = Math.Min(420, SystemParameters.WorkArea.Width);
        Height = Math.Min(490, SystemParameters.WorkArea.Height);
        Background = Theme.Surface;
        Foreground = Theme.Ink;
        BorderThickness = new Thickness(1);
        BorderBrush = Theme.Line;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        UseLayoutRounding = true;

        var root = new DockPanel();
        Content = root;
        var header = new DockPanel { Margin = new Thickness(17, 12, 12, 10) };
        var close = IconButton("\uE711", "Close window switcher (Esc)");
        close.Click += (_, _) => Close();
        Place(header, close, Dock.Right);
        _arrange = IconButton("\uE89F", "Arrange selected window");
        _arrange.Click += (_, _) =>
        {
            if (!_closed && _selection != null) ArrangeRequested?.Invoke(_selection.Window);
        };
        Place(header, _arrange, Dock.Right);
        _all.Style = TryFindResource("Pill") as Style;
        _all.Content = "All apps";
        _all.TabIndex = 2;
        _all.FontSize = 13;
        _all.Padding = new Thickness(11, 5, 11, 5);
        _all.Margin = new Thickness(8, 0, 4, 0);
        _all.Visibility = groupKey == null ? Visibility.Collapsed : Visibility.Visible;
        _all.Click += (_, _) =>
        {
            GroupKey = null;
            _all.Visibility = Visibility.Collapsed;
            if (_search.Text.Length > 0) _search.Clear();
            else Refresh(false);
            _search.Focus();
        };
        Place(header, _all, Dock.Right);
        header.Children.Add(_heading);
        Place(root, header, Dock.Top);

        var field = new DockPanel { Height = 41 };
        var symbol = Symbol("\uE721", Theme.Accent);
        symbol.Margin = new Thickness(0, 0, 10, 0);
        field.Children.Add(symbol);
        var clear = IconButton("\uE10A", "Clear search");
        clear.Visibility = Visibility.Collapsed;
        clear.Click += (_, _) => { _search.Clear(); _search.Focus(); };
        Place(field, clear, Dock.Right);
        _prompt.Text = privacy ? "Search apps and window numbers" : "Search apps and window titles";
        _prompt.IsHitTestVisible = false;
        AutomationProperties.SetName(_search, _prompt.Text);
        field.Children.Add(new Grid { Children = { _prompt, _search } });
        var outline = new Border
        {
            Background = Theme.Card, BorderBrush = Theme.Line, BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 0, 5, 0), CornerRadius = new CornerRadius(9), Child = field,
            Margin = new Thickness(15, 0, 15, 9)
        };
        Place(root, outline, Dock.Top);
        _search.IsKeyboardFocusedChanged += (_, _) => outline.BorderBrush = _search.IsKeyboardFocused ? Theme.Accent : Theme.Line;
        _search.TextChanged += (_, _) =>
        {
            _prompt.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            clear.Visibility = _search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            Refresh(false);
        };

        _previous = FooterButton(Symbol("\uE74A", Theme.Ink), "Select previous window", "Up");
        _next = FooterButton(Symbol("\uE74B", Theme.Ink), "Select next window", "Down");
        _previous.Click += (_, _) => MoveSelection(-1);
        _next.Click += (_, _) => MoveSelection(1);
        var enter = Keycap("Enter", Theme.AccentInk);
        var escape = Keycap("Esc", Theme.Muted);
        _switch = FooterButton(ActionLabel("Switch", Theme.AccentInk, enter), "Switch to selected window", "Enter");
        _switch.Background = Theme.Accent;
        _switch.Click += (_, _) => SwitchSelected();
        var dismiss = FooterButton(ActionLabel("Close", Theme.Ink, escape), "Close window switcher", "Esc");
        dismiss.Click += (_, _) => Close();
        var actions = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { _previous, _next, _switch, dismiss }
        };
        var footer = new DockPanel { Children = { _count, actions } };
        _count.MaxWidth = 98;
        _count.HorizontalAlignment = HorizontalAlignment.Left;
        footer.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 380;
            enter.Visibility = escape.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            bool stack = e.NewSize.Width < 320;
            DockPanel.SetDock(_count, stack ? Dock.Top : Dock.Left);
            _count.Margin = stack ? new Thickness(0, 0, 0, 6) : new Thickness(0);
        };
        _feedback.Margin = new Thickness(0, 0, 0, 6);
        _feedback.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(_feedback, AutomationLiveSetting.Polite);
        _recoverBar.Click+=(_,_)=>RecoverBar?.Invoke();
        Place(root, new Border
        {
            Background = Theme.Card, BorderBrush = Theme.Line, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 8, 14, 8), Child = new StackPanel { Children = { _feedback, _recoverBar, footer } }
        }, Dock.Bottom);
        _empty.TextAlignment = TextAlignment.Center;
        _empty.TextWrapping = TextWrapping.Wrap;
        _empty.Margin = new Thickness(20, 0, 20, 0);
        _empty.IsHitTestVisible = false;
        _scroll.Content = _list;
        AutomationProperties.SetName(_scroll, "Open windows");
        root.Children.Add(new Grid { Margin = new Thickness(9, 0, 9, 8), Children = { _scroll, _empty } });
        PreviewKeyDown += HandleKeys;
        Loaded += (_, _) => _search.Focus();
        Closed += (_, _) =>
        {
            _closed = true;
            foreach (var row in _rows)
                if (row.Button.ContextMenu is { IsOpen: true } menu) menu.IsOpen = false;
            _groups = [];
            _rows = [];
            _selection = null;
            _search.Clear();
            _list.Children.Clear();
        };
        Select(-1, false);
        Hint();
    }

    internal void Update(IReadOnlyList<SwitchGroup> groups, nint foreground, bool unavailable = false)
    {
        if (_closed) return;
        _groups = groups;
        _foreground = foreground;
        Refresh(_initialised);
        if (unavailable) Notice("Couldn’t read open windows. Try again.");
        else if (_scanFailed) Hint();
        _scanFailed = unavailable;
        _initialised = !unavailable;
    }

    internal void Notice(string message)
    {
        if (_closed) return;
        _feedback.Foreground = Theme.Warning;
        _feedback.Text = message;
        _feedback.Visibility = Visibility.Visible;
    }

    private void Hint()
    {
        _recoverBar.Visibility=Visibility.Collapsed;
        _feedback.Foreground = Theme.Muted;
        _feedback.Text = _privacy ? "Private display" : "";
        _feedback.Visibility = _privacy ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Identity Id(LiveWindow w) => new(w.Handle, w.ProcessId, w.Info.AppKey, w.Info.SessionKey);

    private void Refresh(bool retain)
    {
        if (_closed) return;
        _heading.Text = GroupKey == null ? "Open windows" : _groups.FirstOrDefault(g => g.Key == GroupKey)?.Name ?? "App windows";
        var apps = new Dictionary<Identity, string>();
        foreach (var group in _groups)
            foreach (var window in group.Windows) apps[Id(window)] = group.Name;

        var previous = _rows.ToDictionary(r => Id(r.Window));
        var focus = _rows.FirstOrDefault(r => r.Button.IsKeyboardFocused);
        int anchor = (int)(_scroll.VerticalOffset / RowHeight);
        double offset = _scroll.VerticalOffset - anchor * RowHeight;
        var next = new List<Row>();
        foreach (var window in SwitchList.Filter(_groups, GroupKey, _search.Text))
        {
            var id = Id(window);
            if (!apps.Remove(id, out var app)) continue;
            string state = window.Handle == _foreground ? "Active" : window.Info.State switch
            {
                "Minimized" => "Minimised", "Maximized" => "Maximised", _ => ""
            };
            // A button always belongs to the same process, window and session, never a result index.
            if (previous.TryGetValue(id, out var old) && old.App == app && old.State == state && old.Window.Title == window.Title)
                next.Add(old with { Window = window });
            else next.Add(CreateRow(window, app, state));
        }
        int target = retain && _selection != null ? next.FindIndex(r => Id(r.Window) == Id(_selection.Window)) :
            !retain && next.Count > 0 ? 0 : -1;
        bool lost = retain && _selection != null && target < 0;
        var prior = _rows;
        _rows = next.ToArray();
        for (int i = 0; i < _rows.Length; i++)
        {
            var button = _rows[i].Button;
            if (i < _list.Children.Count && _list.Children[i] == button) continue;
            if (button.Parent == _list) _list.Children.Remove(button);
            _list.Children.Insert(i, button);
        }
        if (_list.Children.Count > _rows.Length)
            _list.Children.RemoveRange(_rows.Length, _list.Children.Count - _rows.Length);
        foreach (var old in prior)
            if (old.Button.Parent == null && old.Button.ContextMenu is { IsOpen: true } menu) menu.IsOpen = false;
        Select(target, false);
        if (!retain) { _scroll.ScrollToTop(); Hint(); }
        else if (lost) Notice("Select another window.");
        if (retain && focus != null && IsActive)
        {
            if (_selection == null) _search.Focus();
            else if (!_selection.Button.IsKeyboardFocused) _selection.Button.Focus();
        }
        if (retain && anchor > 0 && anchor < prior.Length)
        {
            int moved = next.FindIndex(r => Id(r.Window) == Id(prior[anchor].Window));
            if (moved >= 0 && moved != anchor) _scroll.ScrollToVerticalOffset(moved * RowHeight + offset);
        }
        _count.Text = next.Count == 1 ? "1 window" : $"{next.Count:N0} windows";
        _empty.Text = !string.IsNullOrWhiteSpace(_search.Text) ? "No matching windows." :
            GroupKey != null ? "No windows left in this app. Choose All apps to see other windows." : "No open windows found.";
        _empty.Visibility = next.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Row CreateRow(LiveWindow window, string app, string state)
    {
        var panel = new DockPanel();
        var mark = new Border { Width = 3, Height = 28, CornerRadius = new CornerRadius(2), Background = Brushes.Transparent };
        panel.Children.Add(mark);
        var picture = _icon(window);
        FrameworkElement icon = picture == null ? Symbol("\uE8A7", Theme.Accent)
            : new Image { Source = picture, Width = 25, Height = 25 };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        panel.Children.Add(new Border
        {
            Child = icon, Width = 36, Height = 36, Background = Theme.Card, CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1), BorderBrush = Theme.Line, Margin = new Thickness(9, 0, 10, 0)
        });
        if (state.Length > 0)
        {
            var badge = Label(state, state == "Active" ? Theme.Positive : Theme.Muted, 12, true);
            badge.Margin = new Thickness(8, 0, 0, 0);
            Place(panel, badge, Dock.Right);
        }
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        string title = window.Title.ReplaceLineEndings(" ").Trim();
        bool showTitle = title.Length > 0 && title != app;
        lines.Children.Add(Label(_privacy || !showTitle ? app : title, Theme.Ink, 14, true));
        if (showTitle) lines.Children.Add(Label(_privacy ? title : app, Theme.Muted, 12.5));
        panel.Children.Add(lines);
        var button = new Button
        {
            Content = panel, Style = TryFindResource("Flat") as Style, TabIndex = 1, Height = RowHeight - 2,
            Margin = new Thickness(0, 1, 0, 1), Padding = new Thickness(5, 0, 11, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Cursor = Cursors.Hand, ClickMode = ClickMode.Release
        };
        string label = showTitle ? $"{app} · {title}" : app;
        button.ToolTip = label;
        AutomationProperties.SetName(button, $"Switch to {label}" + (state.Length > 0 ? $", {state}" : ""));
        button.GotKeyboardFocus += (_, _) => Select(Array.FindIndex(_rows, r => r.Button == button), true);
        button.MouseEnter += (_, _) => { if (_selection?.Button != button) button.Background = Theme.Soft; };
        button.MouseLeave += (_, _) => { if (_selection?.Button != button) button.Background = Brushes.Transparent; };
        button.Click += (_, _) => Request(button);
        _pins?.Attach(button, window.Info.AppKey, window, picture);
        return new Row(window, app, state, button, mark);
    }

    private void Select(int index, bool reveal)
    {
        if (_selection != null)
        {
            _selection.Button.Background = _selection.Button.IsMouseOver ? Theme.Soft : Brushes.Transparent;
            _selection.Mark.Background = Brushes.Transparent;
            AutomationProperties.SetItemStatus(_selection.Button, "");
        }
        _selection = index < 0 || index >= _rows.Length ? null : _rows[index];
        _previous.IsEnabled = _rows.Length > 0 && (_selection == null || index > 0);
        _next.IsEnabled = _rows.Length > 0 && (_selection == null || index < _rows.Length - 1);
        _switch.IsEnabled = _selection != null;
        _arrange.IsEnabled = _selection != null;
        if (_selection == null) return;
        _selection.Button.Background = Theme.Hover;
        _selection.Mark.Background = Theme.Accent;
        AutomationProperties.SetItemStatus(_selection.Button, "Selected");
        if (reveal) { _selection.Button.BringIntoView(); Hint(); }
    }

    private void MoveSelection(int delta)
    {
        if (_closed || _rows.Length == 0) return;
        int index = _selection == null ? -1 : Array.IndexOf(_rows, _selection);
        _search.Focus();
        Select(SwitchList.MoveSelection(_rows.Length, index, delta), true);
    }

    private void SwitchSelected()
    {
        if (_selection != null) Request(_selection.Button);
    }

    private void Request(Button button)
    {
        if (_closed || !button.IsVisible || button.Parent != _list) return;
        var current = _rows.FirstOrDefault(r => r.Button == button);
        if (current != null) SwitchRequested?.Invoke(current.Window);
    }

    private void HandleKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
        { _search.Focus(); _search.SelectAll(); }
        else if (Keyboard.Modifiers != ModifierKeys.None) return;
        else if (e.Key == Key.Enter && (_search.IsKeyboardFocused || _switch.IsKeyboardFocused))
        {
            if (!e.IsRepeat) SwitchSelected();
        }
        else if (e.IsRepeat && e.Key is Key.Enter or Key.Space && _list.IsKeyboardFocusWithin) { }
        else if (_rows.Length > 0 && e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown)
        {
            int step = e.Key is Key.PageUp or Key.PageDown ? Math.Max(1, (int)(_scroll.ViewportHeight / RowHeight)) : 1;
            MoveSelection(e.Key is Key.Up or Key.PageUp ? -step : step);
        }
        else return;
        e.Handled = true;
    }

    private Button FooterButton(UIElement content, string name, string key)
    {
        var button = new Button
        {
            Content = content, Style = TryFindResource("Pill") as Style, TabIndex = 3,
            Height = 40, MinWidth = 40, Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(10, 0, 10, 0), ToolTip = $"{name} ({key})",
            Cursor = Cursors.Hand, HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetAcceleratorKey(button, key);
        return button;
    }

    private static Border Keycap(string key, Brush ink) => new()
    {
        Child = Label(key, ink, 11), BorderBrush = ink, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 1, 4, 1),
        Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = .8
    };

    private static StackPanel ActionLabel(string text, Brush ink, Border key) => new()
    {
        Orientation = Orientation.Horizontal, Children = { Label(text, ink, 13, true), key }
    };

    private Button IconButton(string glyph, string label)
    {
        var button = new Button
        {
            Content = Symbol(glyph, Theme.Muted), Style = TryFindResource("Flat") as Style, TabIndex = 2,
            Width = 32, Height = 32, ToolTip = label, Cursor = Cursors.Hand
        };
        AutomationProperties.SetName(button, label);
        return button;
    }

    private static TextBlock Symbol(string glyph, Brush brush) => new()
    {
        Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16,
        Foreground = brush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    private static TextBlock Label(string text, Brush brush, double size, bool bold = false) => new()
    {
        Text = text, Foreground = brush, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
    };

    private static void Place(DockPanel panel, UIElement child, Dock side)
    {
        DockPanel.SetDock(child, side);
        panel.Children.Add(child);
    }
}
