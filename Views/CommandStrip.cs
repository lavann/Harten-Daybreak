using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Daybreak;

internal sealed class CommandStrip : Grid
{
    private readonly StackPanel _top = new();
    private readonly StackPanel _bottom = new();
    private readonly Grid _body = new();
    internal RunningApps Apps { get; } = new();
    private readonly List<Button> _icons = [];
    private readonly List<Grid> _dividers = [];
    private readonly Button _start, _work, _pulse, _inbox, _codex, _reminders, _notes, _pin, _usage, _clock, _keyboard;
    private readonly TextBlock _startLabel = Text("Start", 11, Theme.BarInk);
    private readonly Button _more;
    internal Button TrayAnchor { get; }
    private readonly TextBlock _unread = Text("", 11, Theme.BarAccent);
    private readonly Path _keyboardGlyph = Icon(
        "M3,5 H21 Q23,5 23,7 V17 Q23,19 21,19 H3 Q1,19 1,17 V7 Q1,5 3,5 Z " +
        "M5,9 h.2 M8.5,9 h.2 M12,9 h.2 M15.5,9 h.2 M19,9 h.2 " +
        "M5,12 h.2 M8.5,12 h.2 M12,12 h.2 M15.5,12 h.2 M19,12 h.2 M8,15 H16", Theme.BarInk, 23);
    private readonly TextBlock _workspace = Text("", 12, Theme.BarInk);
    private readonly TextBlock _profile = Text("", 12, Theme.BarInk);
    private readonly Border _workCard = new();
    private readonly Path _workGlyph = Icon("M3,5 H21 V19 H3 Z M10,5 V19 M10,12 H21", Theme.BarAccent);
    private readonly Path _taskGlyph = Icon("M3,3 H21 V21 H3 Z M5,13 H9 L11,8 14,16 16,12 H19", Theme.BarCool, 21);
    private readonly Viewbox _meters;
    private readonly TextBlock _total = Text("–", 14, Theme.BarInk);
    private readonly TextBlock _active = Text("–", 14, Theme.BarAccent);
    private readonly TextBlock _attention = Text("–", 14, Theme.BarWarm);
    private readonly Path _alert = Icon("M4,17 H20 L18,14 V10 C18,2 6,2 6,10 V14 Z M10,20 Q12,23 14,20 M12,2 V4", Theme.BarWarm, 19);
    private readonly Border _inboxFrame = new() { CornerRadius = new CornerRadius(8), Padding = new Thickness(2, 6, 2, 6) };
    private readonly TextBlock _pending = Text("", 10.5, Theme.Bar);
    private readonly Border _badge = new();
    private readonly Ellipse _written = new() { Width = 6, Height = 6, Fill = Theme.BarWarm };
    private readonly TextBlock _time = Text("", 14, Theme.BarInk);
    private readonly TextBlock _date = Text("", 11.5, Theme.BarMuted);
    private readonly Meter _cpu = new("CPU", Theme.BarAccent);
    private readonly Meter _ram = new("RAM", Theme.BarCool);
    private double _measuredHeight = double.NaN;
    private readonly Path _pinMark = Icon("M7,2 H17 M9,2 V9 L5,13 V15 H19 V13 L15,9 V2 M12,15 V22", Theme.BarAccent);

    internal event Action<string>? InvokeCommand;
    internal bool ShortcutAvailable { get; set; }
    internal string StartShortcut { get; set; } = "";

    public CommandStrip()
    {
        Width = 54;
        Background = Theme.IsDaybreak
            ? new LinearGradientBrush(Color.FromRgb(16, 42, 55), Color.FromRgb(8, 24, 34), 86)
            : Theme.Bar;
        TextElement.SetFontFamily(this, new FontFamily("Segoe UI"));
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Cycle);
        _body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _body.RowDefinitions.Add(new RowDefinition());
        _body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        SetRow(_bottom, 2);
        SetRow(Apps, 1);
        _body.Children.Add(_top);
        _body.Children.Add(Apps);
        _body.Children.Add(_bottom);
        // Below the smallest useful layout even the core controls must scroll.
        Children.Add(new ScrollViewer
        {
            Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false,
            PanningMode = PanningMode.VerticalOnly
        });
        Apps.OccupancyChanged += ResetLayout;

        using var icon = Application.GetResourceStream(new Uri("Assets/Daybreak.ico", UriKind.Relative)).Stream;
        var frames = new IconBitmapDecoder(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
        var brand = new Image
        {
            Source = frames.MaxBy(frame => frame.PixelWidth),
            Width = 32, Height = 32
        };
        RenderOptions.SetBitmapScalingMode(brand, BitmapScalingMode.HighQuality);
        _start = Add(_top, "search", "Daybreak Start", new StackPanel { Children = { brand, _startLabel } });
        var workRows = new StackPanel();
        workRows.Children.Add(WorkRow("M2,4 H22 V20 H2 Z M10,4 V20 M10,12 H22", Theme.BarAccent, _workspace));
        workRows.Children.Add(new Border { Background = Tint(Theme.BarMuted, .23), Height = 1 });
        workRows.Children.Add(WorkRow("M2,7 H6 M12,7 H22 M2,17 H12 M18,17 H22 " +
            "M6,4 H12 V10 H6 Z M12,14 H18 V20 H12 Z", Theme.BarCool, _profile));
        _workCard.Child = workRows;
        _workCard.Width = 46;
        _workCard.Background = Theme.BarAlt;
        _workCard.BorderBrush = Tint(Theme.BarMuted, .22);
        _workCard.BorderThickness = new Thickness(1);
        _workCard.CornerRadius = new CornerRadius(9);
        _workCard.Padding = new Thickness(2, 1, 2, 1);
        _workGlyph.Visibility = Visibility.Collapsed;
        _work = Add(_top, "switch-work", "Switch workspace or work profile",
            new Grid { Children = { _workCard, _workGlyph } });
        UpdateWork(null, null, false);
        AddIcon(_top, "project-centre", "Project Centre",
            Icon("M3,7 H21 Q22,7 22,9 V19 Q22,21 20,21 H4 Q2,21 2,19 V9 Q2,7 3,7 Z " +
                "M8,7 V4 Q8,3 9,3 H15 Q16,3 16,4 V7 M2,12 Q12,16 22,12 M12,12 V16", Theme.BarAccent, 21));

        var counters = new StackPanel();
        counters.Children.Add(Count(Text("All", 11, Theme.BarMuted), _total));
        counters.Children.Add(Count(Icon("M1,12 H5 L8,4 13,20 16,9 19,12 H23", Theme.BarAccent, 17), _active));
        var card = new Border
        {
            Background = Theme.BarAlt, BorderBrush = Tint(Theme.BarMuted, .2), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9), Padding = new Thickness(2, 4, 2, 4), Child = counters
        };
        _pulse = Add(_top, "pulse", "Open Agent Pulse", Fit(card));
        _inboxFrame.Child = Count(_alert, _attention);
        _inbox = Add(_top, "attention", "My Attention", Fit(_inboxFrame));
        _codex = AddIcon(_top, "codex", "Open the most recently active thread in Codex",
            Icon("M5,3 H19 Q22,3 22,6 V18 Q22,21 19,21 H5 Q2,21 2,18 V6 Q2,3 5,3 Z M7,8 L11,12 7,16 M13,16 H17", Theme.BarInk));

        _written.HorizontalAlignment = HorizontalAlignment.Right;
        _written.VerticalAlignment = VerticalAlignment.Top;
        _written.Margin = new Thickness(0, 1, 3, 0);
        _notes = AddIcon(_top, "note", "Edit note", new Grid
        {
            Width = 40, Height = 28, Children =
            {
                Icon("M5,3 H19 Q21,3 21,5 V14 L14,21 H5 Q3,21 3,19 V5 Q3,3 5,3 Z M14,21 V14 H21 M7,8 H16 M7,12 H10", Theme.BarWarm),
                _written
            }
        });
        _badge.Child = _pending;
        _badge.Background = Theme.BarCool;
        _badge.CornerRadius = new CornerRadius(8);
        _badge.MinWidth = _badge.Height = 16;
        _badge.Padding = new Thickness(3, 0, 3, 0);
        _badge.HorizontalAlignment = HorizontalAlignment.Right;
        _badge.VerticalAlignment = VerticalAlignment.Top;
        _reminders = AddIcon(_top, "reminders", "Edit reminders", new Grid
        {
            Width = 44, Height = 30, Children =
            {
                Icon("M2,6 L4,8 8,3 M11,6 H21 M2,13 L4,15 8,10 M11,13 H21 M3,20 H6 M11,20 H21", Theme.BarCool),
                _badge
            }
        });
        AddIcon(_top, "explorer", "Open Daybreak Files",
            Icon("M4,4 H10 L13,7 H20 Q22,7 22,9 V18 Q22,20 20,20 H4 Q2,20 2,18 V6 Q2,4 4,4 Z M2,10 H22", Theme.BarWarm));
        Divide(_top);

        _meters = Fit(new StackPanel { Children = { _cpu, _ram } });
        _usage = Add(_bottom, "tasks", "Open Daybreak Task Manager", new Grid { Children = { _meters, _taskGlyph } });
        Divide(_bottom);
        _keyboard = AddIcon(_bottom, "osk", "Show Windows On-Screen Keyboard", _keyboardGlyph);
        var tray = new StackPanel { Orientation = Orientation.Horizontal };
        tray.Children.Add(Icon("M5,15 L12,8 19,15", Theme.BarInk, 20));
        tray.Children.Add(_unread);
        TrayAnchor = AddIcon(_bottom, "system-tray", "Daybreak tray and notifications", tray);
        AddIcon(_bottom, "controls", "Control Centre · Audio, brightness, network and power",
            Icon("M6,3 V7 M6,13 V21 M18,3 V12 M18,18 V21 M3,10 A3,3 0 1 0 9,10 A3,3 0 1 0 3,10 M15,15 A3,3 0 1 0 21,15 A3,3 0 1 0 15,15", Theme.BarAccent));
        AddIcon(_bottom, "network", "Network settings",
            Icon("M1,8 Q12,-1 23,8 M5,12 Q12,6 19,12 M8,16 Q12,12 16,16 M12,19 v1", Theme.BarInk));
        AddIcon(_bottom, "sound", "Sound settings",
            Icon("M2,9 H6 L12,4 V20 L6,15 H2 Z M16,8 Q20,12 16,16 M19,5 Q26,12 19,19", Theme.BarInk));
        var gear = Text("\uE713", 21, Theme.BarInk);
        gear.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        gear.FontWeight = FontWeights.Normal;
        AddIcon(_bottom, "settings", "Daybreak settings", gear);
        _pinMark.RenderTransformOrigin = new Point(.5, .5);
        _pin = AddIcon(_bottom, "pin", "Pin the command bar", _pinMark);
        var dots = Icon("M5,12 h.2 M12,12 h.2 M19,12 h.2", Theme.BarInk, 24);
        dots.StrokeThickness = 3.5;
        _more = AddIcon(_bottom, "more", "More sidebar commands", dots);
        AutomationProperties.SetHelpText(_more, "Show commands that do not fit on the sidebar");
        Divide(_bottom);
        _clock = Add(_bottom, "date", "Date and time settings", new StackPanel { Children = { _time, _date } });
    }

    private static DockPanel WorkRow(string geometry, Brush color, TextBlock label)
    {
        var glyph = Icon(geometry, color, 13);
        glyph.StrokeThickness = 2.5;
        glyph.Margin = new Thickness(0, 0, 1, 0);
        return new DockPanel { Height = 20, Children = { glyph, Fit(label) } };
    }

    internal void UpdateWork(string? workspace, string? profile, bool privateDisplay)
    {
        string Set(TextBlock label, string? name, string category, string fallback)
        {
            bool active = !string.IsNullOrWhiteSpace(name);
            label.Text = !active ? "—" : privateDisplay ? "On" : WorkspaceActivity.Compact(name!);
            // Four wide initials can shrink below a legible size in this column.
            if (StringInfo.ParseCombiningCharacters(label.Text) is [_, _, _, var fourth])
            {
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (label.DesiredSize.Width > 34) label.Text = label.Text[..fourth];
            }
            label.Foreground = active ? Theme.BarInk : Theme.BarMuted;
            string description = category + " · " + (!active ? fallback : privateDisplay ? "Active" : name);
            AutomationProperties.SetName(label, description);
            return description;
        }

        string layout = Set(_workspace, workspace, "Workspace", "None");
        string settings = Set(_profile, profile, "Work profile", "Default");
        _workGlyph.Stroke = string.IsNullOrWhiteSpace(workspace) && string.IsNullOrWhiteSpace(profile)
            ? Theme.BarMuted : Theme.BarAccent;
        Describe(_work, $"Switch workspace or work profile\n{layout}\n{settings}");
    }

    internal void UpdateAttention(AttentionSnapshot data)
    {
        int count = data.Items.Count;
        bool issue = data.Error != null || data.Unavailable != 0;
        _attention.Text = count > 0 ? count.ToString() : issue ? "!" : "0";
        _inboxFrame.Background = count > 0 ? Theme.BarWarm : Theme.BarAlt;
        _alert.Stroke = _attention.Foreground = count > 0 ? Theme.Bar : issue ? Theme.BarWarm : Theme.BarMuted;
        var details = data.Error ?? (data.Unavailable == 0 ? "" : $"{data.Unavailable} unavailable");
        string decisions = data.Decisions == 1 ? "1 decision" : $"{data.Decisions} decisions";
        string errors = data.Errors == 1 ? "1 error" : $"{data.Errors} errors";
        Describe(_inbox, $"My Attention · {count} total across all selected agents · " +
            $"{decisions}, {errors}, {data.Reviews} to review" +
            (details.Length == 0 ? "" : " · " + details));
    }

    internal void Update(Profile profile, PulseSnapshot snapshot, double?[] readings, DateTime now)
    {
        var visibility = profile.ShowRunningApps ? Visibility.Visible : Visibility.Collapsed;
        if (Apps.Visibility != visibility)
        {
            Apps.Visibility = visibility;
            ResetLayout();
        }
        bool failed = !string.IsNullOrEmpty(snapshot.Error);
        bool ready = !failed && profile.PulseThreads.Length > 0 && snapshot.Agents.Count > 0;
        int active = snapshot.Agents.Count(a => a.Status == "Active");
        _total.Text = ready ? snapshot.Agents.Count.ToString() : failed ? "!" : "–";
        _active.Text = ready ? active.ToString() : "–";
        _total.Foreground = failed ? Theme.BarWarm : Theme.BarInk;
        string summary = ready
            ? $"Agent Pulse · {_total.Text} total, {active} active"
            : failed ? "Agent Pulse · Local activity unavailable" : profile.PulseThreads.Length == 0
                ? "Agent Pulse · Choose agents" : "Agent Pulse · Checking activity";
        if (snapshot.Scope != null) summary += " · " + (profile.PulsePrivate ? "Workspace" : snapshot.Scope);
        Describe(_start, string.IsNullOrWhiteSpace(StartShortcut) ? "Daybreak Start" : $"Daybreak Start  ·  {StartShortcut}");
        AutomationProperties.SetAcceleratorKey(_start, StartShortcut);
        AutomationProperties.SetAcceleratorKey(_pulse, ShortcutAvailable ? "Ctrl+Alt+P" : "");
        Describe(_pulse, ShortcutAvailable ? summary + "  ·  Ctrl+Alt+P" : summary);
        _codex.IsEnabled = ready && !profile.PulsePrivate && snapshot.Agents.Any(a => a.CanOpen && a.Updated != null);
        Describe(_codex, profile.PulsePrivate ? "Thread shortcuts are hidden in privacy mode" :
            _codex.IsEnabled ? "Open the most recently active thread in Codex" : "No recent Codex thread available");

        bool written = !string.IsNullOrWhiteSpace(profile.Note);
        _written.Visibility = written ? Visibility.Visible : Visibility.Collapsed;
        Describe(_notes, written ? "Edit note" : "Write a note");
        _pending.Text = profile.Tasks.Count.ToString();
        _badge.Visibility = profile.Tasks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Describe(_reminders, $"Edit reminders · {_pending.Text} pending");

        _cpu.Update(readings.ElementAtOrDefault(0));
        _ram.Update(readings.ElementAtOrDefault(1));
        Describe(_usage, $"Open Daybreak Task Manager · CPU {_cpu.Value}, RAM {_ram.Value}");
        _time.Text = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        _date.Text = now.ToString("d MMM", CultureInfo.InvariantCulture);
        Describe(_clock, $"{now:D} · Date and time settings");
        _pinMark.Stroke = profile.BarAutoHide ? Theme.BarMuted : Theme.BarAccent;
        _pinMark.Fill = profile.BarAutoHide ? Brushes.Transparent : Theme.BarAccent;
        _pinMark.RenderTransform = profile.BarAutoHide ? LoosePin : Transform.Identity;
        Describe(_pin, profile.BarAutoHide ? "Pin the command bar" : "Unpin and auto-hide the command bar");
    }

    private static readonly RotateTransform LoosePin = new(38);

    internal bool OverKeyboard => _keyboard.IsMouseOver;

    internal void SetUnread(int count)
    {
        _unread.Text = count == 0 ? "" : count.ToString(CultureInfo.InvariantCulture);
        Describe(TrayAnchor, $"Daybreak tray and notifications · {count} unread");
    }

    internal void KeyboardStatus(bool visible)
    {
        _keyboardGlyph.Stroke = visible ? Theme.BarAccent : Theme.BarInk;
        _keyboard.Background = visible ? Theme.BarAlt : Brushes.Transparent;
        Describe(_keyboard, visible ? "Windows On-Screen Keyboard is visible" : "Show Windows On-Screen Keyboard");
    }

    internal ContextMenu MoreMenu(bool right)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = _more, Background = Theme.Card, Foreground = Theme.Ink,
            Placement = right ? System.Windows.Controls.Primitives.PlacementMode.Left :
                System.Windows.Controls.Primitives.PlacementMode.Right
        };
        foreach (var button in _top.Children.OfType<Button>().Concat(_bottom.Children.OfType<Button>()))
        {
            if (button == _more || button.Visibility != Visibility.Collapsed) continue;
            string command = (string)button.Tag;
            var item = new MenuItem
            {
                Header = command switch
                {
                    "date" => "Date and time settings",
                    "tasks" => "Daybreak Task Manager",
                    "controls" => "Control Centre",
                    _ => button.ToolTip
                },
                IsEnabled = button.IsEnabled,
                MinHeight = SidebarLayout.Minimum
            };
            item.Click += (_, _) => InvokeCommand?.Invoke(command == "system-tray" ? "daybreak-tray" : command);
            menu.Items.Add(item);
        }
        return menu;
    }

    private void ResetLayout()
    {
        _measuredHeight = double.NaN;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double height = availableSize.Height;
        if (_measuredHeight == height) return base.MeasureOverride(availableSize);
        _measuredHeight = height;
        var layout = SidebarLayout.Fit(height, Apps.Visibility == Visibility.Visible, Apps.GroupCount);
        _body.Height = layout.Height;
        Apps.SetRows(layout.AppRows);
        _startLabel.Visibility = layout.Start > SidebarLayout.Minimum ? Visibility.Visible : Visibility.Collapsed;
        _start.Height = layout.Start;
        _work.Height = layout.Work;
        bool compact = layout.Work == SidebarLayout.Minimum;
        _workGlyph.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        _workCard.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        _pulse.Height = layout.Pulse;
        _inbox.Height = layout.Inbox;
        bool meters = layout.Usage > SidebarLayout.Minimum;
        _meters.Visibility = meters ? Visibility.Visible : Visibility.Collapsed;
        _taskGlyph.Visibility = meters ? Visibility.Collapsed : Visibility.Visible;
        _usage.Visibility = layout.Usage > 0 ? Visibility.Visible : Visibility.Collapsed;
        _usage.Height = layout.Usage;
        _clock.Visibility = layout.Clock > 0 ? Visibility.Visible : Visibility.Collapsed;
        _clock.Height = layout.Clock;
        _top.Margin = new Thickness(0, layout.Gap / 2, 0, 0);
        _bottom.Margin = new Thickness(0, 0, 0, layout.Gap / 2);
        foreach (var line in _dividers) line.Height = layout.Gap;
        foreach (var icon in _icons)
        {
            icon.Visibility = layout.Shows((string)icon.Tag) ? Visibility.Visible : Visibility.Collapsed;
            icon.Height = layout.ButtonHeight;
        }
        // Restack immediately when changing child heights during a parent
        // measure pass. Otherwise a cached row can overlap the next button.
        _top.InvalidateMeasure();
        _bottom.InvalidateMeasure();
        _body.InvalidateMeasure();
        return base.MeasureOverride(availableSize);
    }

    private Button AddIcon(Panel panel, string command, string hint, UIElement art)
    {
        var button = Add(panel, command, hint, Fit(art));
        _icons.Add(button);
        return button;
    }

    private Button Add(Panel panel, string command, string hint, UIElement art)
    {
        var button = new Button
        {
            Width = 46, Tag = command, Content = art, Cursor = Cursors.Hand, Padding = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center
        };
        button.SetResourceReference(StyleProperty, "Flat");
        ToolTipService.SetInitialShowDelay(button, 350);
        ToolTipService.SetShowOnDisabled(button, true);
        Describe(button, hint);
        button.Click += (_, _) => InvokeCommand?.Invoke(command == "system-tray" ? "daybreak-tray" : command);
        panel.Children.Add(button);
        return button;
    }

    private static void Describe(Button button, string text)
    {
        if (button.ToolTip as string == text) return;
        button.ToolTip = text;
        AutomationProperties.SetName(button, text);
    }

    private void Divide(Panel panel)
    {
        var divider = new Grid { Children = { new Border { Width = 30, Height = 1, Background = Tint(Theme.BarMuted, .25) } } };
        _dividers.Add(divider);
        panel.Children.Add(divider);
    }

    private static Grid Count(FrameworkElement symbol, TextBlock number)
    {
        symbol.HorizontalAlignment = HorizontalAlignment.Left;
        number.HorizontalAlignment = HorizontalAlignment.Right;
        return new Grid { Width = 39, Height = 21, Children = { symbol, number } };
    }

    private sealed class Meter : StackPanel
    {
        private readonly TextBlock _number = Text("–", 14, Theme.BarInk);
        private readonly Border _fill;
        internal string Value => _number.Text;

        internal Meter(string name, Brush color)
        {
            Height = 41;
            Children.Add(Text(name, 10, Theme.BarMuted));
            Children.Add(_number);
            _fill = new Border { Background = color, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            Children.Add(new Border
            {
                Margin = new Thickness(0, 2, 0, 0), Background = Tint(Theme.BarMuted, .25), Width = 32, Height = 3, Child = _fill
            });
        }

        internal void Update(double? reading)
        {
            double? percent = reading is double d && double.IsFinite(d) ? Math.Clamp(Math.Round(d), 0, 100) : null;
            _number.Text = percent.HasValue ? $"{percent:0}%" : "–";
            _fill.Width = (percent ?? 0) * 32 / 100;
        }
    }

    private static Viewbox Fit(UIElement child) => new() { StretchDirection = StretchDirection.DownOnly, Child = child };

    private static TextBlock Text(string text, double size, Brush ink) => new()
    {
        Text = text, FontSize = size, Foreground = ink, FontWeight = FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
    };

    private static Path Icon(string data, Brush ink, double size = 22) => new()
    {
        Data = Geometry.Parse(data), Width = 24, Height = 24, Stroke = ink, StrokeThickness = 1.8,
        StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        LayoutTransform = new ScaleTransform(size / 24, size / 24)
    };

    private static Brush Tint(Brush color, double opacity)
    {
        var brush = color.CloneCurrentValue();
        brush.Opacity *= opacity;
        brush.Freeze();
        return brush;
    }
}
