using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

internal partial class Board : Canvas
{
    internal Action<string>? Command;
    internal FrameworkElement[] Groups { get; }
    internal const int PulseIndex = 4;
    private readonly List<MeterFace> _meters = [];
    private readonly Button[] _tiles;
    private DateTime _last;
    private bool _desktop;
    private int _attentionCount;
    private Profile _profile = new();
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-GB");

    internal Board(bool shell=false)
    {
        InitializeComponent();
        Groups = [Heading, CalendarTile, WeatherPanel, MeterTile, AgentTile, ReminderTile, NoteTile, Dock];
        _tiles = [CalendarTile, WeatherTile, MeterTile, AgentTile, ReminderTile, NoteTile];
        foreach (var tile in _tiles)
        {
            tile.Foreground = Theme.Ink;
            if (!Theme.IsDaybreak) tile.BorderBrush = Theme.Line;
        }
        if (!Theme.IsDaybreak)
        {
            Month.Foreground = Theme.Accent;
            ReminderEmblem.Background = Theme.Accent;
            ReminderGlyph.Foreground = Theme.AccentInk;
            ReminderTitle.Foreground = More.Foreground = Theme.Accent;
            NoteBand.Background = Theme.Accent;
            NoteTitle.Foreground = NoteGlyph.Foreground = Theme.AccentInk;
            NoteDate.Foreground = Theme.Muted;
            SearchField.Background = Theme.BarAlt;
            Keys.Foreground = Date.Foreground = Theme.BarMuted;
        }
        foreach (var group in Groups)
            group.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
            {
                if (e.OriginalSource is Button {Tag: string action}) Command?.Invoke(action);
            }));

        foreach (var (label, glyph) in new[] { ("CPU", "\uE950"), ("Memory", "\uEEA0"), ("Drive", "\uEDA2"), ("Network", "\uE774") })
        {
            var face = new MeterFace(label, glyph);
            Gauges.Children.Add(face);
            _meters.Add(face);
        }
        if (!shell)
        {
            Folder.Source = SystemLinks.Icon("explorer");
            Paper.Source = SystemLinks.Icon("notepad");
            Calculator.Source = SystemLinks.Icon("calc");
        }
        SizeChanged += (_, _) => ArrangePreview();
        ShowProfile(_profile, false);
        ShowWeather(null);
        Tick(DateTime.Now);
    }

    internal void ShowProfile(Profile profile, bool desktop)
    {
        _profile = profile;
        _desktop = desktop;
        // The bundled preview sky is bright even in dark themes. The desktop
        // heading remains independently configurable for the user's wallpaper.
        SetHeadingInk(desktop && profile.LightHeading);
        Mode.Text = desktop ? "Preview" : "Desktop mode";
        ModeButton.ToolTip = desktop ? "Return to the preview window" : "Place widgets on your desktop";
        Dock.Visibility = desktop && (profile.HideDock || profile.CommandCentre) ? Visibility.Hidden : Visibility.Visible;
        AgentTile.Visibility = profile.ShowAgentTile(_attentionCount) ? Visibility.Visible : Visibility.Hidden;
        Keys.Visibility = desktop ? Visibility.Collapsed : Visibility.Visible;
        foreach (var widget in Groups)
            SetZIndex(widget, profile.Position(widget.Name)?.Layer ?? 0);
        if (desktop)
            foreach (var tile in _tiles) tile.Background = Theme.Glass;
        NoteText.Text = string.IsNullOrWhiteSpace(profile.Note) ? "Click to write a note" : profile.Note;
        NoteDate.Text = profile.Note.Length == 0 ? "" : profile.Edited?.ToLocalTime().ToString("d MMM  ·  HH:mm", English) ?? "";
        var tasks = profile.Tasks;
        ReminderCount.Text = tasks.Count.ToString();
        First.Text = tasks.FirstOrDefault() ?? "All clear";
        Second.Text = tasks.ElementAtOrDefault(1) ?? "";
        More.Text = tasks.Count <= 2 ? "+ Add reminder" : $"+ {tasks.Count - 2} more";
        ArrangePreview();
    }

    internal void ShowAgents(Profile profile, PulseSnapshot pulse, AttentionSnapshot attention)
    {
        _attentionCount = attention.Items.Count;
        bool show = profile.ShowAgentTile(_attentionCount);
        if (profile.CommandCentre)
            AgentTile.UpdateAttention(show ? attention : AttentionSnapshot.Empty, profile.PulsePrivate);
        else AgentTile.Update(pulse, profile.PulsePrivate);
        var visibility = show ? Visibility.Visible : Visibility.Hidden;
        if (visibility == AgentTile.Visibility) return;
        AgentTile.Visibility = visibility;
        if (!_desktop) ArrangePreview();
    }

    internal void ShowWeather(Forecast? data, bool loading = false)
    {
        const string sun = "M10,16 A6,6 0 1 1 22,16 A6,6 0 1 1 10,16 M16,2 V5 M16,27 V30 M2,16 H5 M27,16 H30 M6,6 l2,2 M24,24 l2,2 M6,26 l2,-2 M24,8 l2,-2";
        const string cloud = "M8,21 C0,21 0,10 8,10 C10,0 24,1 24,10 C32,10 32,21 24,21 Z ";
        const string rain = cloud + "M11,24 l-2,4 M17,24 l-2,4 M23,24 l-2,4";
        var (label, icon) = data?.Code switch
        {
            null => (_profile.Weather ? (loading ? "Updating…" : "Unavailable") : "Set location", sun),
            0 => ("Clear", sun),
            1 or 2 => ("Partly cloudy", cloud + "M23,6 A5,5 0 1 1 28,11"),
            3 => ("Overcast", cloud),
            45 or 48 => ("Fog", cloud + "M6,25 H26 M10,29 H22"),
            >= 51 and <= 57 => ("Drizzle", rain),
            >= 61 and <= 67 => ("Rain", rain),
            >= 71 and <= 77 or 85 or 86 => ("Snow", cloud + "M9,24 v1 M16,24 v1 M23,24 v1 M12,28 v1 M20,28 v1"),
            >= 80 and <= 82 => ("Showers", rain),
            >= 95 => ("Thunderstorm", cloud + "M17,17 l-4,8 h6 l-4,6"),
            _ => ("Weather", cloud)
        };
        Location.Text = _profile.Weather ? _profile.City : "Weather";
        Temperature.Text = data == null ? "" : $"{Math.Round(data.Celsius):0}°";
        Symbol.Data = Geometry.Parse(icon);
        bool empty = data == null;
        SkyIcon.Height = SkyIcon.Width = empty ? 44 : 30;
        SkyIcon.Margin = new Thickness(0, empty ? 39 : 67, 0, 0);
        Condition.Text = label;
        Credit.Visibility = data == null ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(WeatherTile, $"{Location.Text} {Temperature.Text} {label}. Weather settings");
    }

    internal void Readings(double?[] values)
    {
        for (int i = 0; i < _meters.Count; i++) _meters[i].Update(values[i]);
    }

    internal void Tick(DateTime now)
    {
        if (now.Date != _last.Date)
        {
            Heading.Day = now.DayOfWeek;
            Date.Text = now.ToString("d MMM yyyy", English);
            Month.Text = now.ToString("MMMM", English).ToUpperInvariant();
            MonthGrid.Children.Clear();
            AutomationProperties.SetName(CalendarTile, now.ToString("D", English));
            var origin = new DateTime(now.Year, now.Month, 1);
            var start = ((int)origin.DayOfWeek + 6) % 7;
            int days = DateTime.DaysInMonth(now.Year, now.Month);
            int weeks = (start + days + 6) / 7;
            MonthGrid.Rows = weeks + 1;
            Brush todayInk = Theme.IsDaybreak ? Brushes.White : Theme.AccentInk;
            Brush todayFill = Theme.IsDaybreak ? new SolidColorBrush(Color.FromRgb(229, 53, 75)) : Theme.Accent;
            Brush weekend = Theme.IsDaybreak ? new SolidColorBrush(Color.FromRgb(71, 88, 96)) : Theme.Muted;
            for (var i = -7; i < weeks * 7; i++)
            {
                int number = i - start + 1;
                bool today = i >= 0 && number == now.Day;
                var text = new TextBlock
                {
                    Text = i < 0 ? "MTWTFSS"[i + 7].ToString() :
                        number >= 1 && number <= days ? number.ToString() : "",
                    FontSize = weeks > 5 ? 10.8 : 11.7,
                    FontWeight = today ? FontWeights.Bold : FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    Foreground = today ? todayInk : (i + 7) % 7 >= 5 ? weekend : Theme.Ink
                };
                MonthGrid.Children.Add(today ?
                   new Border { CornerRadius = new CornerRadius(12), Background = todayFill, Child = text } : text);
            }
        }
        if (_last.Date != now.Date || _last.Minute != now.Minute || _last.Hour != now.Hour)
            Time.Text = now.ToString("HH:mm", English);
        _last = now;
    }

    private static readonly Brush HeadingInk = new SolidColorBrush(Color.FromRgb(7, 17, 30));
    internal void SetHeadingInk(bool light) => Heading.Ink = light ? Brushes.White : HeadingInk;

    // Groups use a common design scale. Their anchors follow the current work area.
    internal static Rect[] Layout(double w, double h, double preference)
    {
        var scale = Math.Min(Math.Clamp(Math.Min(w / 1728, h / 972), .78, 1.4) * preference,
                             Math.Min(w / 844, h / 655));
        var left = Math.Min(.074 * w, (w - 2 * 316 * scale) / 4);
        var right = Math.Min(.061 * w, (w - 2 * 316 * scale) / 4);
        var bottom = h - 64 * scale;
        var y = Math.Min(.575 * h, bottom - 362 * scale);
        var rightX = w - right - 316 * scale;
        return [
            new Rect((w - 720 * scale) / 2, .165 * h, 720 * scale, 62 * scale),
            new Rect(left, y, 316 * scale, 316 * scale),
            new Rect(rightX, y + 179 * scale, 316 * scale, 152 * scale),
            new Rect((w - 790 * scale) / 2, bottom, 790 * scale, 52 * scale),
            new Rect(rightX, y - 15 * scale, 316 * scale, 182 * scale)
        ];
    }

    // Paint a low-resolution copy of the bundled sky behind each preview tile.
    // Desktop mode uses a plain tint and never captures the user's screen.
    private readonly BitmapImage _frost = LoadFrost();
    private static BitmapImage LoadFrost()
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.DecodePixelWidth = 38;
        image.UriSource = new Uri("pack://application:,,,/Assets/Daybreak.png");
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void Frost(Button tile, Rect group)
    {
        double ratio = Math.Max(ActualWidth / _frost.PixelWidth, ActualHeight / _frost.PixelHeight);
        double w = _frost.PixelWidth * ratio, h = _frost.PixelHeight * ratio;
        var backing = new ImageBrush(_frost)
        {
            Viewbox = new Rect(((w - ActualWidth) / 2 + group.X) / w,
                               ((h - ActualHeight) / 2 + group.Y) / h, group.Width / w, group.Height / h),
            Stretch = Stretch.Fill
        };
        Brush tint = Theme.IsDaybreak
            ? new LinearGradientBrush(Color.FromArgb(188, 250, 251, 254), Color.FromArgb(166, 220, 235, 243), 76)
            : Theme.Glass.CloneCurrentValue();
        var panel = new DrawingGroup();
        using (var dc = panel.Open())
        {
            var bounds = new Rect(0, 0, group.Width, group.Height);
            dc.DrawRectangle(backing, null, bounds);
            dc.DrawRectangle(tint, null, bounds);
        }
        panel.Freeze();
        tile.Background = new DrawingBrush(panel);
    }

    internal static PulseLimits Limits(Rect[] layout)
    {
        var basis = layout[PulseIndex];
        var gutter = 12 * basis.Width / 316;
        return new PulseLimits(
            (basis.Right - layout[1].Right - gutter) / basis.Width,
            (basis.Bottom - gutter) / basis.Height,
            (basis.Right - layout[0].Right - gutter) / basis.Width,
            (basis.Bottom - layout[0].Bottom - gutter) / basis.Height);
    }

    internal static Rect PulseBounds(Rect[] layout, PulseSize request)
    {
        var basis = layout[PulseIndex];
        var size = Limits(layout).Fit(request);
        double width = basis.Width * size.Width, height = basis.Height * size.Height;
        return new Rect(basis.Right - width, basis.Bottom - height, width, height);
    }

    internal PulseLimits PulseRoom(Rect[] layout, Size available)
    {
        if (_profile.Position(AgentTile.Name) == null) return Limits(layout);
        var basis = layout[PulseIndex];
        return new PulseLimits(available.Width / basis.Width, available.Height / basis.Height,
            double.PositiveInfinity, double.PositiveInfinity);
    }

    internal Rect[] Placement(double width, double height, PulseSize? pulseSize = null, Size? pulseArea = null)
    {
        var rects = Layout(width, height, _profile.Scale);
        double zoom = rects[PulseIndex].Width / 316;
        // Keep neighbouring widgets still as My Attention appears and disappears.
        if (_profile.PulseThreads.Length != 0)
        {
            // Reflow the tile in design units. Only the common desktop zoom
            // scales its text, so a taller window has room for more agent rows.
            var basis = rects[PulseIndex];
            var limits = PulseRoom(rects, pulseArea ?? new Size(width, height));
            var size = limits.Fit(pulseSize ?? _profile.TileSize);
            var rect = new Rect(0, 0, basis.Width * size.Width, basis.Height * size.Height);
            rect.Location = new Point(basis.Right - rect.Width, basis.Bottom - rect.Height);
            AgentTile.Width = _desktop ? double.NaN : rect.Width / zoom;
            AgentTile.Height = _desktop ? double.NaN : rect.Height / zoom;
            if (_desktop && (AgentTile.LayoutTransform is not ScaleTransform transform ||
                             transform.ScaleX != zoom || transform.ScaleY != zoom))
                AgentTile.LayoutTransform = new ScaleTransform(zoom, zoom);
            rects[PulseIndex] = rect;
        }
        else
            rects[2].Offset(0, -88 * rects[2].Width / 316);
        // Preserve the original design on first use. Each child can then be
        // moved independently, including the weather tile and its credit link.
        Rect Tile(int side, int x, int y) =>
            new(rects[side].X + x * zoom, rects[side].Y + y * zoom, 152 * zoom, 152 * zoom);
        return [
            rects[0], Tile(1, 0, 0), Tile(1, 164, 0),
            new Rect(rects[1].X, rects[1].Y + 164 * zoom, 316 * zoom, 152 * zoom),
            rects[PulseIndex], Tile(2, 0, 0), Tile(2, 164, 0), rects[3]
        ];
    }

    internal void ArrangePreview(PulseSize? pulseSize = null, Point? anchor = null)
    {
        if (_desktop || ActualWidth <= 0 || ActualHeight <= 0) return;
        var rects = Placement(ActualWidth, ActualHeight, pulseSize);
        var area = new Rect(0, 0, ActualWidth, ActualHeight);
        for (var i = 0; i < Groups.Length; i++)
        {
            if (pulseSize.HasValue && i != PulseIndex) continue;
            var group = Groups[i];
            var r = WidgetArea.Restore(area, rects[i], _profile.Position(group.Name),
                i == PulseIndex ? anchor : null);
            if (group.Visibility == Visibility.Visible)
            {
                if (group is Button tile) Frost(tile, r);
                else if (group == WeatherPanel) Frost(WeatherTile, r);
            }
            SetLeft(group, r.X);
            SetTop(group, r.Y);
            group.LayoutTransform = new ScaleTransform(r.Width / group.Width, r.Height / group.Height);
        }
    }

}

internal sealed class MeterFace : StackPanel
{
    private double? _displayed;
    private readonly TextBlock _percent;
    private readonly MeterRing _ring = new() { Width = 56, Height = 56 };

    internal MeterFace(string label, string glyph)
    {
        var dial = new Grid();
        Children.Add(dial);
        dial.Children.Add(_ring);
        dial.Children.Add(new TextBlock
        {
            Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 19,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        _percent = new TextBlock { Text = "–", FontSize = 20, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, Margin = new Thickness(0,5,0,0) };
        Children.Add(_percent);
        Children.Add(new TextBlock { Text = label, TextAlignment = TextAlignment.Center, FontSize = 12, Foreground = Theme.Ink });
    }

    internal void Update(double? value)
    {
        double? display = value.HasValue ? Math.Round(value.Value, MidpointRounding.AwayFromZero) : null;
        if (_displayed == display) return;
        _displayed = display;
        _percent.Text = display.HasValue ? $"{display:0}%" : "–";
        _ring.Usage = display ?? 0;
        _ring.InvalidateVisual();
    }
}

internal sealed class MeterRing : FrameworkElement
{
    internal double Usage;
    private readonly Pen _track = new(Theme.IsDaybreak
        ? new SolidColorBrush(Color.FromArgb(44, 240, 254, 255)) : Theme.Line, 5);
    private readonly Pen _value = new(Theme.IsDaybreak
        ? new SolidColorBrush(Color.FromRgb(13, 177, 143)) : Theme.Accent, 5)
        { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

    protected override void OnRender(DrawingContext dc)
    {
        var centre = new Point(28, 28);
        dc.DrawEllipse(null, _track, centre, 25, 25);
        if (Usage <= 0) return;
        if (Usage >= 99.99) { dc.DrawEllipse(null, _value, centre, 25, 25); return; }
        var a = Math.PI * Usage / 50;
        var arc = new StreamGeometry();
        using (var ctx = arc.Open())
        {
            ctx.BeginFigure(new Point(28, 3), false, false);
            ctx.ArcTo(new Point(28 + 25 * Math.Sin(a), 28 - 25 * Math.Cos(a)), new Size(25, 25), 0, Usage > 50, SweepDirection.Clockwise, true, false);
        }
        dc.DrawGeometry(null, _value, arc);
    }
}
