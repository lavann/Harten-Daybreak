using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Daybreak;

internal sealed class PulseTile : Button
{
    private static readonly Brush Ink = Paint(0x102532);
    private static readonly Brush Muted = Paint(0x344B59);
    private static readonly Brush Teal = Paint(0x005E64);
    private static readonly Brush Green = Paint(0x007258);
    private static readonly Brush Ochre = Paint(0x8A4600);
    private static readonly Brush Red = Paint(0xA42B41);
    private static readonly Brush Line = new SolidColorBrush(Color.FromArgb(39, 15, 52, 70));

    private readonly TextBlock _total = Label("", 16, Teal, true);
    private readonly TextBlock _active = Label("", 13, Ink, true);
    private readonly TextBlock _waiting = Label("", 13, Ink, true);
    private readonly TextBlock _idle = Label("", 13, Ink, true);
    private readonly TextBlock _other = Label("", 13, Muted, true);
    private readonly Ellipse _dot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0) };
    private readonly Grid _body = new();
    private readonly StackPanel _rows = new();
    private readonly TextBlock _notice = Label("", 15, Ink, true);
    private readonly TextBlock _hint = Label("", 13, Muted);
    private readonly AgentRow[] _agents = [new(), new()];
    private bool _hasActivity, _breathing;

    internal event Action? ResizeStarted;
    internal event Action<double, double>? ResizeMoved;
    internal event Action? ResizeEnded;
    internal event Action? ResetSize;

    public PulseTile()
    {
        Width = 316;
        Height = 182;
        Padding = new Thickness(0);
        Tag = "pulse";
        SetResourceReference(StyleProperty, "Tile");
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Continue);
        var root = new StackPanel { Margin = new Thickness(14, 10, 14, 10) };
        Content = new Grid { Children = { root, CreateGrip() } };

        var header = new DockPanel { Height = 34 };
        header.Children.Add(new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 0, 9, 0),
            Background = new LinearGradientBrush(Color.FromRgb(0, 180, 165), Color.FromRgb(0, 98, 117), 75),
            Child = Stroke("M1,11 H5 L8,4 12,18 15,9 17,11 H21", 22, 22, Brushes.White)
        });
        header.Children.Add(Label("Agent Pulse", 17, Ink, true));
        header.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(105, 255, 255, 255)),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(8, 0, 8, 1),
            Height = 24, Margin = new Thickness(8, 0, 0, 0), Child = _total
        });
        var arrow = Stroke("M2,2 L7,7 2,12", 9, 14, Teal);
        arrow.Margin = new Thickness(6, 0, 1, 0);
        header.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { Label("Open", 13, Teal, true), arrow }
        });
        root.Children.Add(header);

        var counts = new StackPanel { Orientation = Orientation.Horizontal, Children = { _dot, _active } };
        foreach (var count in new[] { _waiting, _idle, _other })
        {
            count.Margin = new Thickness(17, 0, 0, 0);
            counts.Children.Add(count);
        }
        root.Children.Add(new Viewbox
        {
            Height = 32, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left, Child = counts
        });
        root.Children.Add(new Border { Height = 1, Background = Line });
        _body.Height = 95;
        _body.Children.Add(_rows);
        _hint.Margin = new Thickness(0, 4, 0, 0);
        _body.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Children = { _notice, _hint }
        });
        root.Children.Add(_body);
        IsVisibleChanged += (_, _) => Animate();
        Update(new PulseSnapshot([], DateTimeOffset.MinValue, null), true);
    }

    internal void Update(PulseSnapshot snapshot, bool privacy)
    {
        var agents = snapshot.Agents;
        bool failed = !string.IsNullOrEmpty(snapshot.Error);
        bool details = !failed && !privacy && agents.Count > 0;
        int active = agents.Count(a => a.Status == "Active");
        int waiting = agents.Count(a => a.Status == "Waiting");
        int idle = agents.Count(a => a.Status == "Idle");
        int other = agents.Count - active - waiting - idle;
        _total.Text = failed ? "–" : agents.Count.ToString();
        _active.Text = failed ? "Status unavailable" : $"{active} active";
        _waiting.Text = failed ? "" : $"{waiting} waiting";
        _idle.Text = failed ? "" : $"{idle} idle";
        _other.Text = failed || other == 0 ? "" : $"{other} other";
        _other.Visibility = _other.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _hasActivity = !failed && active > 0;
        _dot.Fill = failed ? Red : _hasActivity ? Green : Muted;
        Animate();

        // Clear previous content as well as hiding it, including for assistive technologies.
        int visible = details ? Math.Min(_agents.Length, agents.Count) : 0;
        for (int i = 0; i < _agents.Length; i++)
            _agents[i].Show(i < visible ? agents[i] : null);
        while (_rows.Children.Count > visible) _rows.Children.RemoveAt(_rows.Children.Count - 1);
        while (_rows.Children.Count < visible) _rows.Children.Add(_agents[_rows.Children.Count]);
        _notice.Text = _hint.Text = "";
        if (failed)
        {
            _notice.Text = "Couldn’t read agent activity";
            _hint.Text = "Open Agent Pulse to check the source.";
        }
        else if (agents.Count == 0)
        {
            _notice.Text = "No agents yet";
            _hint.Text = "Open Agent Pulse to get started.";
        }
        else if (privacy)
        {
            _notice.Text = "Privacy mode";
            _hint.Text = $"{agents.Count(a => a.Status == "Error")} errors   ·   " +
                         $"{agents.Count(a => a.Status == "Stale")} stale   ·   " +
                         $"{agents.Count(a => a.Status == "Unknown")} unknown";
        }
        AutomationProperties.SetName(this, $"Open Agent Pulse. {_total.Text} total. {_active.Text} {_waiting.Text} {_idle.Text} {_other.Text}. {_notice.Text} {_hint.Text}");
    }

    private void Animate()
    {
        bool run = _hasActivity && IsVisible && SystemParameters.ClientAreaAnimation;
        if (run == _breathing) return;
        _breathing = run;
        _dot.BeginAnimation(OpacityProperty, run ? new DoubleAnimation(1, .52, TimeSpan.FromSeconds(1.2))
        {
            RepeatBehavior = RepeatBehavior.Forever, AutoReverse = true,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        } : null);
    }

    private Thumb CreateGrip()
    {
        var grip = new ResizeGrip();
        Point origin = default;
        grip.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2) return;
            e.Handled = true;
            ResetSize?.Invoke();
        };
        grip.DragStarted += (_, e) =>
        {
            e.Handled = true;
            origin = grip.PointToScreen(Mouse.GetPosition(grip));
            ResizeStarted?.Invoke();
        };
        grip.DragDelta += (_, e) =>
        {
            e.Handled = true;
            // The tile's position and scale change during the drag. Compare both
            // pointer positions in screen pixels rather than accumulating local DIPs.
            var delta = grip.PointToScreen(Mouse.GetPosition(grip)) - origin;
            ResizeMoved?.Invoke(delta.X, delta.Y);
        };
        grip.DragCompleted += (_, e) =>
        {
            e.Handled = true;
            ResizeEnded?.Invoke();
        };
        return grip;
    }

    private sealed class ResizeGrip : Thumb
    {
        internal ResizeGrip()
        {
            Width = Height = 19;
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Top;
            Cursor = Cursors.SizeNWSE;
            ToolTip = "Drag to resize. Double-click to reset.";
            AutomationProperties.SetName(this, "Resize Agent Pulse");
            Template = null;
            MouseEnter += (_, _) => InvalidateVisual();
            MouseLeave += (_, _) => InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            var pen = new Pen(IsMouseOver ? Teal : Muted, IsMouseOver ? 2.2 : 1.6)
            {
                StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
            };
            dc.DrawLine(pen, new Point(5, 10), new Point(10, 5));
            dc.DrawLine(pen, new Point(5, 15), new Point(15, 5));
        }
    }

    private sealed class AgentRow : Button
    {
        private readonly TextBlock _name = Label("", 14, Ink, true);
        private readonly TextBlock _status = Label("", 12, Muted, true);
        private readonly TextBlock _summary = Label("", 12.5, Muted);
        private string? _destination;

        internal AgentRow()
        {
            Height = 47;
            Cursor = Cursors.Hand;
            SetResourceReference(StyleProperty, "Flat");
            Margin = new Thickness(-6, 0, -6, 0);
            Padding = new Thickness(6, 0, 6, 0);
            var panel = new DockPanel();
            Content = panel;
            var title = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
            var launch = Stroke("M2,11 L11,2 M4,2 H11 V9", 13, 13, Teal);
            launch.Margin = new Thickness(7, 1, 0, 0);
            DockPanel.SetDock(launch, Dock.Right);
            title.Children.Add(launch);
            _status.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(_status, Dock.Right);
            title.Children.Add(_status);
            title.Children.Add(_name);
            DockPanel.SetDock(title, Dock.Top);
            panel.Children.Add(title);
            _summary.VerticalAlignment = VerticalAlignment.Top;
            panel.Children.Add(_summary);
            Click += (_, e) =>
            {
                e.Handled = true;
                if (_destination is string id) CodexLink.Open(id);
            };
        }

        internal void Show(AgentEntry? entry)
        {
            // A refresh may reorder the top two agents between press and release.
            // Keep the visible target stable until release, except when hiding it.
            if (entry != null && IsPressed && entry.Id != _destination) return;
            _destination = entry?.Id;
            ToolTip = entry == null ? null : $"Open {entry.Name} in Codex";
            IsEnabled = entry != null;
            Visibility = entry == null ? Visibility.Collapsed : Visibility.Visible;
            _name.Text = SingleLine(entry?.Name);
            _summary.Text = SingleLine(entry?.Summary);
            _status.Text = entry?.Status ?? "";
            AutomationProperties.SetName(this, entry == null ? "" : $"Open {_name.Text} in Codex. {_status.Text}. {_summary.Text}");
            _status.Foreground = entry?.Status switch
            {
                "Active" => Green, "Waiting" or "Stale" => Ochre, "Error" => Red, _ => Muted
            };
        }

        private static string SingleLine(string? text) =>
            text?.ReplaceLineEndings(" ").Replace('\t', ' ').Trim() ?? "";
    }

    private static Brush Paint(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    private static TextBlock Label(string text, double size, Brush ink, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = ink, VerticalAlignment = VerticalAlignment.Center,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static Path Stroke(string path, double width, double height, Brush brush) => new()
    {
        Data = Geometry.Parse(path), Width = width, Height = height, Stroke = brush, StrokeThickness = 2,
        StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
}
