using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class ArrangeWindow : Window
{
    private static readonly (SnapZone Zone, string Name)[] Choices =
    [
        (SnapZone.Left,"Left"), (SnapZone.Right,"Right"), (SnapZone.Top,"Top"), (SnapZone.Bottom,"Bottom"), (SnapZone.Centre,"Centre"),
        (SnapZone.TopLeft,"Top left"), (SnapZone.TopRight,"Top right"), (SnapZone.BottomLeft,"Lower left"), (SnapZone.BottomRight,"Lower right"), (SnapZone.Fill,"Fill"),
        (SnapZone.FirstThird,"First ⅓"), (SnapZone.MiddleThird,"Middle ⅓"), (SnapZone.LastThird,"Last ⅓"), (SnapZone.LeftTwoThirds,"Left ⅔"), (SnapZone.RightTwoThirds,"Right ⅔")
    ];

    private readonly SnapSession _session;
    private readonly DispatcherTimer _refresh = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private ArrangeItem[] _rows = [];
    private WorkspaceScreen[] _screens = [];
    private WorkspaceScreen? _destination;
    private ArrangeItem? _selected;
    private bool _closed;
    internal ArrangeItem? Selected => _selected;
    internal WorkspaceScreen? Destination => _destination;
    internal bool Working => _session.Busy;
    internal void SelectPartner(nint handle) =>
        Partner.SelectedValue = _rows.Single(row => row.Handle == handle).Identity;
    internal Button ZoneButton(SnapZone zone) => Zones.Children.OfType<Button>().Single(b => (SnapZone)b.Tag == zone);

    internal void OpenOn(WorkspaceScreen display)
    {
        if (_closed || !IsVisible) return;
        var handle = new WindowInteropHelper(this).Handle;
        bool Owns() => !_closed && IsVisible && new WindowInteropHelper(this).Handle == handle;
        if (WindowPlacement.Inspect(handle, Owns) is not { State: "Normal" } pose) return;
        var area = display.Area;
        var size = SnapLayout.Fit(pose.Bounds, area);
        var placed = size with
        {
            Left = area.Left + (area.Width - size.Width) / 2,
            Top = area.Top + (area.Height - size.Height) / 2
        };
        _ = WindowPlacement.ApplyAsync(handle, Owns, placed, "Normal");
    }

    internal ArrangeWindow(SnapSession session)
    {
        _session = session;
        InitializeComponent();
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(area.Width, MinWidth);
        MinHeight = Math.Min(area.Height, MinHeight);
        Width = Math.Min(area.Width, Width);
        Height = Math.Min(area.Height, Height);
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + (area.Height - Height) / 2;
        foreach (var (zone, name) in Choices) AddZone(zone, name);
        Drag.IsChecked = _session.EdgeEnabled;
        Sides.IsChecked = _session.PlainSides;
        Partner.SelectionChanged += (_, _) => UpdatePair();
        Status.Text = "Choose a window and display, then select a zone.";
        _refresh.Tick += (_, _) => { if (IsVisible && WindowState != WindowState.Minimized) Refresh(); };
        Loaded += (_, _) => _refresh.Start();
        Closed += (_, _) => { _closed = true; _refresh.Stop(); };
        SizeChanged += (_, _) =>
        {
            Zones.Columns = ActualWidth < 565 ? 3 : ActualWidth < 682 ? 4 : 5;
            Drag.Content = ActualWidth < 510 ? "Snap" : "Edge snapping";
        };
    }

    // A miniature work area uses the exact same partition math as the real move.
    private void AddZone(SnapZone zone, string name)
    {
        var rect = SnapLayout.Target(new WorkspaceBounds(0, 0, 54, 32), zone);
        var picture = new Grid { Width = 54, Height = 32, Background = Theme.Surface };
        picture.Children.Add(new Border
        {
            Width = rect.Width, Height = rect.Height, Background = Theme.Accent, CornerRadius = new CornerRadius(3),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(rect.Left, rect.Top, 0, 0)
        });
        var glyph = new Border
        {
            CornerRadius = new CornerRadius(5), Padding = new Thickness(2), BorderThickness = new Thickness(1),
            BorderBrush = Theme.Line, HorizontalAlignment = HorizontalAlignment.Center, Child = picture
        };
        var button = new Button
        {
            Tag = zone, Style = (Style)FindResource("Flat"), Background = Theme.Card,
            Margin = new Thickness(3), Padding = new Thickness(3, 8, 3, 7), Content = new StackPanel
            {
                Children = { glyph, new TextBlock { Text = name, Margin = new Thickness(0, 4, 0, 0),
                    TextAlignment = TextAlignment.Center, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis } }
            }
        };
        AutomationProperties.SetName(button, "Snap " + name);
        button.Click += (_, _) => Apply("snap", zone);
        button.MouseEnter += (_, _) => { button.Background = Theme.Hover; Describe(zone); };
        button.MouseLeave += (_, _) => { button.Background = Theme.Card; Describe(null); };
        button.GotKeyboardFocus += (_, _) => Describe(zone);
        Zones.Children.Add(button);
    }

    private void Describe(SnapZone? zone)
    {
        if (_destination == null) { Dimensions.Text = ""; return; }
        var rect = zone == null ? _destination.Area : SnapLayout.Target(_destination.Area, zone.Value);
        Dimensions.Text = $"{rect.Width:N0} × {rect.Height:N0} px";
    }

    internal void Refresh(nint preferred = 0, string? device = null, bool initial = false)
    {
        if (_closed || _session.Busy) return;
        var screens = _session.Screens().ToArray();
        var rows = _session.Windows().ToArray();
        bool changed = !_rows.Select(r => (r.Identity, r.Name, r.Detail))
            .SequenceEqual(rows.Select(r => (r.Identity, r.Name, r.Detail)));
        bool topology = !_screens.SequenceEqual(screens);
        var prior = _selected?.Identity;
        _screens = screens;
        _rows = rows;
        if (initial || preferred != 0 || (prior == null && Targets.Children.Count == 0 && rows.Length > 0))
            _selected = rows.FirstOrDefault(row => row.Handle == preferred) ?? (initial || preferred == 0 ? rows.FirstOrDefault() : null);
        else _selected = rows.FirstOrDefault(row => row.Identity == prior);
        if (_selected == null && prior != null) Status.Text = "Window unavailable. Select another window.";
        bool removed = _destination != null && !screens.Any(s => s.Device == _destination.Device);
        if (removed) Status.Text = "Display disconnected. Choose a new destination.";
        if (initial || preferred != 0 || device != null || topology)
        {
            string? requested = device ?? (initial || preferred != 0 ? null : _destination?.Device);
            _destination = screens.FirstOrDefault(s => s.Device == requested)
                ?? (removed ? null : CurrentScreen() ?? screens.FirstOrDefault());
        }
        if (changed || initial) BuildList();
        if (topology || initial) BuildDisplays();
        if (topology && !initial && screens.Length > 0 && IsVisible)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (WindowPlacement.Inspect(hwnd, () => !_closed && IsVisible) is { State: "Normal" } panel &&
                !screens.Any(s => panel.Bounds.Left + 48 < s.Area.Right && panel.Bounds.Right - 48 > s.Area.Left &&
                    panel.Bounds.Top >= s.Area.Top - 10 && panel.Bounds.Top + 30 < s.Area.Bottom))
                OpenOn(screens[0]);
        }
        Paint();
    }

    private WorkspaceScreen? CurrentScreen()
    {
        if (_screens.Length == 0 || _selected?.Inspect() is not { } pose) return null;
        return SnapLayout.Current(pose.Bounds, _screens);
    }

    private void BuildList()
    {
        Count.Text = _rows.Length.ToString();
        Empty.Visibility = _rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Targets.Children.Clear();
        for (int i = 0; i < _rows.Length; i++)
        {
            var row = _rows[i];
            var lines = new StackPanel();
            lines.Children.Add(new TextBlock { Text = row.Name, FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 3) });
            lines.Children.Add(new TextBlock { Text = row.Detail, Style = (Style)FindResource("Quiet") });
            var button = new Button { Content = lines, Tag = row.Identity, Style = (Style)FindResource("Flat"),
                ToolTip = row.Name + "\n" + row.Detail, Padding = new Thickness(10, 8, 7, 8),
                Margin = new Thickness(0, 0, 0, 3), BorderThickness = new Thickness(1) };
            AutomationProperties.SetName(button, row.Name + " · " + row.Detail);
            button.Click += (_, _) =>
            {
                if (_session.Busy || !_rows.Any(w => w.Identity == row.Identity)) return;
                _selected = row;
                _destination = CurrentScreen() ?? _screens.FirstOrDefault();
                Status.Text = "Choose a zone or a window action.";
                Paint();
            };
            Targets.Children.Add(button);
        }
    }

    private void BuildDisplays()
    {
        Displays.Children.Clear();
        DisplayCount.Text = _screens.Length == 1 ? "1 display" : $"{_screens.Length} displays";
        for (int i = 0; i < _screens.Length; i++)
        {
            var screen = _screens[i];
            var box = screen.Area;
            var monitor = new Border
            {
                Width = box.Width >= box.Height ? 42 : 26, Height = box.Width >= box.Height ? 27 : 37,
                BorderThickness = new Thickness(1.6), BorderBrush = Theme.Accent, CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, 9, 0), Child = new TextBlock { Text = (i + 1).ToString(),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    FontWeight = FontWeights.SemiBold }
            };
            var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            string title = screen.Primary ? "Primary" : $"Display {i + 1}";
            details.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13 });
            details.Children.Add(new TextBlock { Text = $"{box.Width} × {box.Height}", Style = (Style)FindResource("Quiet") });
            var card = new Button
            {
                Tag = screen.Device, Height = 60, MinWidth = 157, Margin = new Thickness(3),
                Padding = new Thickness(11, 5, 11, 5), Style = (Style)FindResource("Flat"), BorderThickness = new Thickness(1),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { monitor, details } },
                ToolTip = $"{title} · Usable area {box.Width} × {box.Height} · Position {box.Left}, {box.Top}"
            };
            AutomationProperties.SetName(card, (string)card.ToolTip);
            card.Click += (_, _) => { _destination = screen; Status.Text = "Choose Move here or a snap zone."; Paint(); };
            Displays.Children.Add(card);
        }
    }

    private void Paint()
    {
        static void Mark(Button button, bool active)
        {
            button.Background = active ? Theme.Hover : Theme.Card;
            button.BorderBrush = active ? Theme.Accent : Brushes.Transparent;
            AutomationProperties.SetItemStatus(button, active ? "Selected" : "");
        }
        foreach (var button in Targets.Children.OfType<Button>()) Mark(button, (string)button.Tag == _selected?.Identity);
        foreach (var button in Displays.Children.OfType<Button>()) Mark(button, (string)button.Tag == _destination?.Device);
        WindowPose? pose = _selected?.Inspect();
        int currentDisplay = pose == null || _screens.Length == 0 ? 0 :
            Array.IndexOf(_screens, SnapLayout.Current(pose.Bounds, _screens)) + 1;
        string state = pose?.State switch { "Minimized" => "Minimised", "Maximized" => "Maximised", _ => "Normal" };
        SelectedInfo.Text = currentDisplay == 0 || pose == null ? "" :
            $"Display {currentDisplay}  ·  {state}\n{pose.Bounds.Width:N0} × {pose.Bounds.Height:N0} px";
        bool ready = pose != null && _destination != null && !_session.Busy;
        var choices = _rows.Where(row => row.Handle != _selected?.Handle)
            .Select(row => new PairChoice(row.Identity, row.Name + " · " + row.Detail)).ToArray();
        if (Partner.ItemsSource is not PairChoice[] previous || !previous.SequenceEqual(choices))
        {
            var old = Partner.SelectedValue as string;
            Partner.ItemsSource = choices;
            if (old != null && choices.Any(row => row.Id == old)) Partner.SelectedValue = old;
            else if (old == null && choices.Length == 1) Partner.SelectedIndex = 0;
        }
        UpdatePair();
        UndoButton.IsEnabled = ready && _session.CanUndo(_selected!);
        MinButton.IsEnabled = ready && pose!.State != "Minimized";
        MaxButton.IsEnabled = ready && pose!.Resizable;
        RestoreButton.IsEnabled = ready && pose!.State != "Normal";
        MoveButton.IsEnabled = ready && SnapLayout.Current(pose!.Bounds, _screens) != _destination;
        foreach (var button in Zones.Children.OfType<Button>())
        {
            var zone = (SnapZone)button.Tag;
            button.IsEnabled = ready && (pose!.Resizable || zone == SnapZone.Centre);
            if (_destination == null) continue;
            var area = SnapLayout.Target(_destination.Area, zone);
            button.ToolTip = $"{AutomationProperties.GetName(button)} · {area.Width} × {area.Height}";
        }
        if (pose is { Resizable: false }) Status.Text = "Fixed-size window. Centre it or move it to another display.";
        if (_selected != null && pose == null) Status.Text = "Windows can’t arrange this window. Select another.";
        Describe(null);
    }

    private sealed record PairChoice(string Id, string Label);
    private ArrangeItem? Other => _rows.FirstOrDefault(row => row.Identity == Partner.SelectedValue as string);
    private void UpdatePair() => PairButton.IsEnabled = !_session.Busy && _destination != null &&
        _selected?.Inspect() is { Resizable: true } && Other?.Inspect() is { Resizable: true };

    private void PairClick(object sender, RoutedEventArgs e) => Apply("pair");

    private async void Apply(string action, SnapZone? zone = null)
    {
        if (_closed || _selected == null || _destination == null || _session.Busy) return;
        var source=_selected;var destination=_destination;
        Controls.IsEnabled = Targets.IsEnabled = UndoButton.IsEnabled = false;
        try
        {
            Status.Text = action == "pair" && Other is { } other
                ? await _session.SideBySide(_selected, other, _destination)
                : await _session.Apply(_selected, _destination, action, zone);
            if(!_closed && IsActive && action=="snap" && zone is SnapZone.Left or SnapZone.Right &&
                source.Inspect() is {} placed && WindowPlacement.Matches(placed,SnapLayout.Target(destination.Area,zone.Value),"Normal"))
                OfferPartner(source,destination,zone.Value);
        }
        finally
        {
            if (!_closed)
            {
                Controls.IsEnabled = Targets.IsEnabled = true;
                Refresh();
            }
        }
    }

    private void OfferPartner(ArrangeItem source,WorkspaceScreen display,SnapZone side)
    {
        var menu=new ContextMenu{PlacementTarget=PairButton,Background=Theme.Card,Foreground=Theme.Ink};
        foreach(var candidate in _rows.Where(r=>r.Handle!=source.Handle && r.Inspect()?.Resizable==true))
        {
            var choice=new MenuItem{Header="Pair with "+candidate.Name,ToolTip=candidate.Detail};
            choice.Click+=async (_,_)=>{
                if(_closed || _session.Busy)return;
                Status.Text=side==SnapZone.Left?await _session.SideBySide(source,candidate,display):
                    await _session.SideBySide(candidate,source,display);
                if(!_closed)Refresh();
            };
            menu.Items.Add(choice);
        }
        if(menu.Items.Count!=0)menu.IsOpen=true;
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.F5) Refresh();
        else if (!e.IsRepeat && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Key == Key.Z && UndoButton.IsEnabled) Apply("undo");
            else if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
                Apply("snap", e.Key switch { Key.Left => SnapZone.Left, Key.Right => SnapZone.Right,
                    Key.Up => SnapZone.Top, _ => SnapZone.Bottom });
            else return;
        }
        else return;
        e.Handled = true;
    }

    private void DragClick(object sender, RoutedEventArgs e)
    {
        _session.EnableEdge(Drag.IsChecked == true, save: true, sides: Sides.IsChecked == true);
        Drag.IsChecked = _session.EdgeEnabled;
        Sides.IsChecked = _session.PlainSides;
        Status.Text = !_session.EdgeEnabled ? "Edge snapping is off." : _session.PlainSides
            ? "Drag left or right to snap. Hold Shift for corners, top and bottom."
            : "Hold Shift and drag a title bar to an edge or corner.";
    }
    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    private void UndoClick(object sender, RoutedEventArgs e) => Apply("undo");
    private void MinClick(object sender, RoutedEventArgs e) => Apply("minimise");
    private void RestoreClick(object sender, RoutedEventArgs e) => Apply("restore");
    private void MaxClick(object sender, RoutedEventArgs e) => Apply("maximise");
    private void MoveClick(object sender, RoutedEventArgs e) => Apply("move");
    private void RefreshClick(object sender, RoutedEventArgs e) => Refresh();
}
