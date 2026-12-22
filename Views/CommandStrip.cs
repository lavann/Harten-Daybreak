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
    private static readonly Brush White = Paint(0xF1FAFD);
    private static readonly Brush Soft = Paint(0xABBFCC);
    private static readonly Brush Mint = Paint(0x5BE6CC);
    private static readonly Brush Amber = Paint(0xFFCA71);
    private static readonly Brush Sky = Paint(0x8FCFFF);
    private static readonly Brush Petrol = Paint(0x0B222D);
    private readonly StackPanel _top = new();
    private readonly StackPanel _bottom = new();
    private readonly List<Button> _icons = [];
    private readonly List<Grid> _dividers = [];
    private readonly Button _pulse, _codex, _reminders, _notes, _pin, _usage, _clock;
    private readonly TextBlock _total = Text("–", 14, White);
    private readonly TextBlock _active = Text("–", 14, Mint);
    private readonly TextBlock _attention = Text("–", 14, Amber);
    private readonly Path _alert = Icon("M12,2 L23,21 H1 Z M12,9 V13 M12,17 v.4", Amber, 16);
    private readonly TextBlock _pending = Text("", 10.5, Petrol);
    private readonly Border _badge = new();
    private readonly Ellipse _written = new() { Width = 6, Height = 6, Fill = Amber };
    private readonly TextBlock _time = Text("", 14, White);
    private readonly TextBlock _date = Text("", 11.5, Soft);
    private readonly Meter _cpu = new("CPU", Mint);
    private readonly Meter _ram = new("RAM", Sky);
    private double _measuredHeight = double.NaN;
    private readonly Path _pinMark = Icon("M7,2 H17 M9,2 V9 L5,13 V15 H19 V13 L15,9 V2 M12,15 V22", Mint);

    internal event Action<string>? InvokeCommand;
    internal bool ShortcutAvailable { get; set; }

    public CommandStrip()
    {
        Width = 54;
        Background = new LinearGradientBrush(Color.FromRgb(16, 42, 55), Color.FromRgb(8, 24, 34), 86);
        TextElement.SetFontFamily(this, new FontFamily("Segoe UI"));
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Cycle);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        SetRow(_bottom, 2);
        Children.Add(_top);
        Children.Add(_bottom);

        using var icon = Application.GetResourceStream(new Uri("Assets/Daybreak.ico", UriKind.Relative)).Stream;
        var frames = new IconBitmapDecoder(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
        var brand = new Image
        {
            Source = frames.MaxBy(frame => frame.PixelWidth),
            Width = 32, Height = 32, Margin = new Thickness(0, 0, 0, 7)
        };
        RenderOptions.SetBitmapScalingMode(brand, BitmapScalingMode.HighQuality);
        var counters = new StackPanel();
        counters.Children.Add(Count(Text("All", 11, Soft), _total));
        counters.Children.Add(Count(Icon("M1,12 H5 L8,4 13,20 16,9 19,12 H23", Mint, 17), _active));
        counters.Children.Add(Count(_alert, _attention));
        var card = new Border
        {
            Background = Paint(0x193D4A), BorderBrush = Paint(0x2A5360), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9), Padding = new Thickness(2, 4, 2, 4), Child = counters
        };
        _pulse = Add(_top, "pulse", "Open Agent Pulse", Fit(new StackPanel { Children = { brand, card } }));
        _codex = AddIcon(_top, "codex", "Open the most recently active thread in Codex",
            Icon("M5,3 H19 Q22,3 22,6 V18 Q22,21 19,21 H5 Q2,21 2,18 V6 Q2,3 5,3 Z M7,8 L11,12 7,16 M13,16 H17", White));

        _written.HorizontalAlignment = HorizontalAlignment.Right;
        _written.VerticalAlignment = VerticalAlignment.Top;
        _written.Margin = new Thickness(0, 1, 3, 0);
        _notes = AddIcon(_top, "note", "Edit note", new Grid
        {
            Width = 40, Height = 28, Children =
            {
                Icon("M5,3 H19 Q21,3 21,5 V14 L14,21 H5 Q3,21 3,19 V5 Q3,3 5,3 Z M14,21 V14 H21 M7,8 H16 M7,12 H10", Amber),
                _written
            }
        });
        _badge.Child = _pending;
        _badge.Background = Sky;
        _badge.CornerRadius = new CornerRadius(8);
        _badge.MinWidth = _badge.Height = 16;
        _badge.Padding = new Thickness(3, 0, 3, 0);
        _badge.HorizontalAlignment = HorizontalAlignment.Right;
        _badge.VerticalAlignment = VerticalAlignment.Top;
        _reminders = AddIcon(_top, "reminders", "Edit reminders", new Grid
        {
            Width = 44, Height = 30, Children =
            {
                Icon("M2,6 L4,8 8,3 M11,6 H21 M2,13 L4,15 8,10 M11,13 H21 M3,20 H6 M11,20 H21", Sky),
                _badge
            }
        });
        Divide(_top);
        AddIcon(_top, "search", "Search apps", Icon("M18,10.5 A7.5,7.5 0 1 1 3,10.5 A7.5,7.5 0 1 1 18,10.5 M16,16 L22,22", White));
        AddIcon(_top, "explorer", "Open File Explorer",
            Icon("M4,4 H10 L13,7 H20 Q22,7 22,9 V18 Q22,20 20,20 H4 Q2,20 2,18 V6 Q2,4 4,4 Z M2,10 H22", Amber));

        _usage = Add(_bottom, "taskmgr", "Open Task Manager", Fit(new StackPanel { Children = { _cpu, _ram } }));
        Divide(_bottom);
        AddIcon(_bottom, "network", "Network settings",
            Icon("M1,8 Q12,-1 23,8 M5,12 Q12,6 19,12 M8,16 Q12,12 16,16 M12,19 v1", White));
        AddIcon(_bottom, "sound", "Sound settings",
            Icon("M2,9 H6 L12,4 V20 L6,15 H2 Z M16,8 Q20,12 16,16 M19,5 Q26,12 19,19", White));
        var gear = Text("\uE713", 21, White);
        gear.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        gear.FontWeight = FontWeights.Normal;
        AddIcon(_bottom, "settings", "Daybreak settings", gear);
        _pinMark.RenderTransformOrigin = new Point(.5, .5);
        _pin = AddIcon(_bottom, "pin", "Pin the command bar", _pinMark);
        Divide(_bottom);
        _clock = Add(_bottom, "date", "Date and time settings", new StackPanel { Children = { _time, _date } });
    }

    internal void Update(Profile profile, PulseSnapshot snapshot, double?[] readings, DateTime now)
    {
        bool failed = !string.IsNullOrEmpty(snapshot.Error);
        bool ready = !failed && profile.PulseThreads.Length > 0 && snapshot.Agents.Count > 0;
        int active = snapshot.Agents.Count(a => a.Status == "Active");
        int attention = snapshot.Agents.Count(a => a.Status is "Waiting" or "Error");
        _total.Text = ready ? snapshot.Agents.Count.ToString() : failed ? "!" : "–";
        _active.Text = ready ? active.ToString() : "–";
        _attention.Text = ready ? attention.ToString() : "–";
        _total.Foreground = failed ? Amber : White;
        _alert.Stroke = _attention.Foreground = ready && attention > 0 ? Amber : Soft;
        string summary = ready
            ? $"Agent Pulse · {_total.Text} total, {active} active, {attention} waiting or failed"
            : failed ? "Agent Pulse · Local activity unavailable" : profile.PulseThreads.Length == 0
                ? "Agent Pulse · Choose Codex threads" : "Agent Pulse · Checking activity";
        Describe(_pulse, ShortcutAvailable ? summary + "  ·  Ctrl+Alt+P" : summary);
        _codex.IsEnabled = ready && !profile.PulsePrivate;
        Describe(_codex, profile.PulsePrivate ? "Thread shortcuts are hidden in privacy mode" :
            ready ? "Open the most recently active thread in Codex" : "No recent Codex thread available");

        bool written = !string.IsNullOrWhiteSpace(profile.Note);
        _written.Visibility = written ? Visibility.Visible : Visibility.Collapsed;
        Describe(_notes, written ? "Edit note" : "Write a note");
        _pending.Text = profile.Tasks.Count.ToString();
        _badge.Visibility = profile.Tasks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Describe(_reminders, $"Edit reminders · {_pending.Text} pending");

        _cpu.Update(readings.ElementAtOrDefault(0));
        _ram.Update(readings.ElementAtOrDefault(1));
        Describe(_usage, $"Open Task Manager · CPU {_cpu.Value}, RAM {_ram.Value}");
        _time.Text = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        _date.Text = now.ToString("d MMM", CultureInfo.InvariantCulture);
        Describe(_clock, $"{now:D} · Date and time settings");
        _pinMark.Stroke = profile.BarAutoHide ? Soft : Mint;
        _pinMark.Fill = profile.BarAutoHide ? Brushes.Transparent : Mint;
        _pinMark.RenderTransform = profile.BarAutoHide ? LoosePin : Transform.Identity;
        Describe(_pin, profile.BarAutoHide ? "Pin the command bar" : "Unpin and auto-hide the command bar");
    }

    private static readonly RotateTransform LoosePin = new(38);

    protected override Size MeasureOverride(Size availableSize)
    {
        double height = availableSize.Height;
        if (_measuredHeight == height) return base.MeasureOverride(availableSize);
        _measuredHeight = height;
        double scale = Math.Clamp((height - 480) / 240, 0, 1);
        _pulse.Height = 100 + Math.Round(24 * scale);
        _usage.Height = 70 + Math.Round(20 * scale);
        _clock.Height = 36 + Math.Round(10 * scale);
        double gap = 6 + Math.Round(8 * scale);
        _top.Margin = new Thickness(0, gap / 2, 0, 0);
        _bottom.Margin = new Thickness(0, 0, 0, gap / 2);
        foreach (var line in _dividers) line.Height = gap;
        _codex.Visibility = height >= 530 ? Visibility.Visible : Visibility.Collapsed;
        double space = height - _pulse.Height - _usage.Height - _clock.Height - gap * (_dividers.Count + 1) - 4;
        int visible = _icons.Count(b => b.Visibility == Visibility.Visible);
        foreach (var icon in _icons) icon.Height = Math.Clamp(Math.Floor(space / visible), 26, 48);
        _top.InvalidateMeasure();
        _bottom.InvalidateMeasure();
        return base.MeasureOverride(availableSize);
    }

    private Button AddIcon(Panel panel, string command, string hint, UIElement art)
    {
        var button = Add(panel, command, hint, art);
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
        button.Click += (_, _) => InvokeCommand?.Invoke(command);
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
        var divider = new Grid { Children = { new Border { Width = 30, Height = 1, Background = Paint(0x32505D) } } };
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
        private readonly TextBlock _number = Text("–", 14, White);
        private readonly Border _fill;
        internal string Value => _number.Text;

        internal Meter(string name, Brush color)
        {
            Height = 41;
            Children.Add(Text(name, 10, Soft));
            Children.Add(_number);
            _fill = new Border { Background = color, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            Children.Add(new Border
            {
                Margin = new Thickness(0, 2, 0, 0), Background = Paint(0x345463), Width = 32, Height = 3, Child = _fill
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

    private static Brush Paint(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }
}
