using System;
using System.Collections.Generic;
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
    private static readonly Brush OriginalInk = Paint(0x102532);
    private static readonly Brush OriginalMuted = Paint(0x344B59);
    private static readonly Brush OriginalAccent = Paint(0x005E64);
    private static readonly Brush OriginalLine = new SolidColorBrush(Color.FromArgb(39, 15, 52, 70));

    private static Brush Ink => Theme.IsDaybreak ? OriginalInk : Theme.Ink;
    private static Brush Muted => Theme.IsDaybreak ? OriginalMuted : Theme.Muted;
    private static Brush Accent => Theme.IsDaybreak ? OriginalAccent : Theme.Accent;
    private static Brush Line => Theme.IsDaybreak ? OriginalLine : Theme.Line;

    private readonly TextBlock _total = Label("", 16, Accent, true);
    private readonly TextBlock _heading = Label("Agent Pulse", 17, Ink, true);
    private static readonly Geometry Wave = Geometry.Parse("M1,11 H5 L8,4 12,18 15,9 17,11 H21");
    private static readonly Geometry Bell = Geometry.Parse("M3,16 H19 L17,13 V9 C17,1 5,1 5,9 V13 Z M9,19 Q11,22 13,19 M11,1 V3");
    private readonly Path _symbol = Stroke("", 22, 22, Theme.IsDaybreak ? Brushes.White : Theme.AccentInk);
    private readonly TextBlock _active = Label("", 13, Ink, true);
    private readonly TextBlock _waiting = Label("", 13, Ink, true);
    private readonly TextBlock _idle = Label("", 13, Ink, true);
    private readonly TextBlock _other = Label("", 13, Muted, true);
    private readonly Ellipse _dot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0) };
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        PanningMode = PanningMode.VerticalOnly, Focusable = false,
        Margin = new Thickness(-6, 0, -6, 0)
    };
    private readonly StackPanel _rows = new();
    private readonly StackPanel _message = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _notice = Label("", 15, Ink, true);
    private readonly TextBlock _hint = Label("", 13, Muted);
    private readonly DockPanel _body = new();
    private readonly DockPanel _header = new();
    private readonly Viewbox _counts = new() { StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly BriefingLink _briefing;
    private bool _hasActivity, _breathing;

    internal event Action? ResizeStarted;
    internal event Action<double, double>? ResizeMoved;
    internal event Action? ResizeEnded;
    internal event Action? ResetSize;
    internal event Action<string, string>? AnswerRequested;
    internal event Action? BriefingRequested;

    public PulseTile()
    {
        Width = 316;
        Height = 182;
        Padding = new Thickness(0);
        Tag = "pulse";
        SetResourceReference(StyleProperty, "Tile");
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Continue);
        Content = new Grid
        {
            Children = { _body, CreateGrip(Edge.Left), CreateGrip(Edge.Top), CreateGrip(Edge.Corner) }
        };

        var fixedHeader = new StackPanel();
        DockPanel.SetDock(fixedHeader, Dock.Top);
        _body.Children.Add(fixedHeader);
        _header.Children.Add(new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 0, 9, 0),
            Background = Theme.IsDaybreak
                ? new LinearGradientBrush(Color.FromRgb(0, 180, 165), Color.FromRgb(0, 98, 117), 75)
                : Accent,
            Child = _symbol
        });
        _heading.MaxWidth = 118;
        _header.Children.Add(_heading);
        _header.Children.Add(new Border
        {
            Background = Theme.IsDaybreak ? new SolidColorBrush(Color.FromArgb(105, 255, 255, 255)) : Theme.Soft,
            CornerRadius = new CornerRadius(12), Padding = new Thickness(8, 0, 8, 1),
            Height = 24, Margin = new Thickness(8, 0, 0, 0), Child = _total
        });
        var arrow = Stroke("M2,2 L7,7 2,12", 9, 14, Accent);
        arrow.Margin = new Thickness(6, 0, 1, 0);
        var open = Label("Open", 13, Accent, true);
        SizeChanged += (_, e) =>
        {
            open.Visibility = e.NewSize.Width < 284 ? Visibility.Collapsed : Visibility.Visible;
            FitBriefing();
        };
        _header.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { open, arrow }
        });
        fixedHeader.Children.Add(_header);

        var counts = new StackPanel { Orientation = Orientation.Horizontal, Children = { _dot, _active } };
        foreach (var count in new[] { _waiting, _idle, _other })
        {
            count.Margin = new Thickness(17, 0, 0, 0);
            counts.Children.Add(count);
        }
        _counts.Child = counts;
        fixedHeader.Children.Add(_counts);
        fixedHeader.Children.Add(new Border { Height = 1, Background = Line });
        _briefing = new BriefingLink(Accent, Muted, Line, () => BriefingRequested?.Invoke());
        DockPanel.SetDock(_briefing, Dock.Bottom);
        _body.Children.Add(_briefing);
        FitBriefing();
        _scroll.Content = _rows;
        _hint.Margin = new Thickness(0, 4, 0, 0);
        _message.Children.Add(_notice);
        _message.Children.Add(_hint);
        _body.Children.Add(new Grid { Children = { _scroll, _message } });
        IsVisibleChanged += (_, _) => Animate();
        Update(new PulseSnapshot([], DateTimeOffset.MinValue, null), true);
    }

    internal void UpdateBriefing(string? summary)
    {
        _briefing.Update(summary);
        FitBriefing();
    }

    private void FitBriefing()
    {
        // Keep a full 47-DIP agent row at minimum height and two at the
        // default height. The link stays reachable when the list scrolls.
        bool compact = _briefing.Visibility == Visibility.Visible && ActualHeight < 211;
        _body.Margin = compact ? new Thickness(14, 7, 14, 2) : new Thickness(14, 10, 14, 10);
        _header.Height = compact ? 32 : 34;
        _counts.Height = compact ? 20 : 32;
        _briefing.Height = compact ? 26 : 30;
    }

    private void SetMode(bool attention)
    {
        string key = attention ? "attention" : "pulse";
        if (Tag as string == key && _symbol.Data == (attention ? Bell : Wave)) return;
        Tag = key;
        _symbol.Data = attention ? Bell : Wave;
        _scroll.ScrollToTop();
        foreach (var grip in ((Grid)Content).Children.OfType<ResizeGrip>())
            AutomationProperties.SetName(grip, $"Resize {(attention ? "My Attention" : "Agent Pulse")}. {grip.ToolTip}");
    }

    internal void UpdateAttention(AttentionSnapshot data, bool privacy)
    {
        SetMode(true);
        _heading.Text = "My Attention";
        _heading.ToolTip = "My Attention · All selected agents";
        _total.Text = data.Items.Count.ToString();
        _active.Text = data.Decisions == 1 ? "1 decision" : $"{data.Decisions} decisions";
        _waiting.Text = data.Errors == 1 ? "1 error" : $"{data.Errors} errors";
        _idle.Text = $"{data.Reviews} to review";
        _other.Text = "";
        _other.Visibility = Visibility.Collapsed;
        _hasActivity = false;
        _dot.Fill = data.Decisions > 0 ? Theme.Warning : data.Errors > 0 ? Theme.Danger :
            data.Error != null || data.Unavailable > 0 ? Muted : Theme.Positive;
        Animate();
        var entries = privacy ? [] : data.Items.Select(i => i.Agent with
        {
            Summary = i.QuestionKey == null ? i.Agent.Summary : TurnSample.Clean(i.Agent.Summary, 240),
            Status = i.PermissionId!=null ? "Review" : i.Delivery == ReplyState.Queued ? "Queued" : i.Delivery == ReplyState.Unconfirmed ? "Check" :
                i.CanAnswer ? "Answer" : i.QuestionKey != null ? "Question" :
                i is { Kind: "Decision", Agent.Status: "Stale" } ? "Check" : i.Kind
        }).ToArray();
        ShowRows(entries, privacy ? null : data.Items);
        _notice.Text = _hint.Text = "";
        if (privacy)
        {
            _notice.Text = "Private display";
            _hint.Text = "Only counts are shown.";
        }
        else if (entries.Length == 0)
        {
            bool unavailable = data.Error != null || data.Unavailable > 0;
            _notice.Text = unavailable ? "Check agent activity" : "All clear";
            _hint.Text = unavailable ? "Open My Attention for details." : "Nothing needs your attention.";
        }
        AutomationProperties.SetName(this, $"Open My Attention. {_total.Text} total. {_active.Text}, {_waiting.Text}, {_idle.Text}. {_notice.Text} {_hint.Text}");
    }

    internal void Update(PulseSnapshot snapshot, bool privacy)
    {
        SetMode(false);
        var agents = snapshot.Agents;
        _heading.Text = snapshot.Scope == null ? "Agent Pulse" : privacy ? "Workspace" : snapshot.Scope;
        _heading.ToolTip = snapshot.Scope == null ? "Agent Pulse" : privacy ? "Workspace" : $"Agent Pulse · {snapshot.Scope}";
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
        _dot.Fill = failed ? Theme.Danger : _hasActivity ? Theme.Positive : Muted;
        Animate();

        ShowRows(details ? agents : Array.Empty<AgentEntry>());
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

    // Pulse has one row per agent. Attention can have several distinct events for that agent.
    private readonly record struct RowKey(string? Id, string? Kind = null, DateTimeOffset? Updated = null,
        string? Question = null);

    private void ShowRows(IReadOnlyList<AgentEntry> entries, IReadOnlyList<AttentionItem>? attention = null)
    {
        var rows = _rows.Children;
        RowKey Key(int index) => attention == null ? new(entries[index].Id) :
            new(entries[index].Id, attention[index].Kind, entries[index].Updated,
                attention[index].PermissionId is {} id ? "permission:"+id.ToString("N") : attention[index].QuestionKey);
        var focused = rows.OfType<AgentRow>().FirstOrDefault(row => row.IsKeyboardFocused)?.Key;
        double Top(AgentRow row) => row.TranslatePoint(default, _rows).Y;
        var anchor = _scroll.VerticalOffset > 0
            ? rows.OfType<AgentRow>().FirstOrDefault(row => Top(row) + row.ActualHeight > _scroll.VerticalOffset) : null;
        RowKey? anchorKey = anchor?.Key;
        double offset = anchor == null ? 0 : Top(anchor) - _scroll.VerticalOffset;
        _scroll.Visibility = entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _message.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // Never retarget a button while a click may be in progress. A removed
        // button loses its launch destination and all accessible text immediately.
        for (int i = rows.Count - 1; i >= 0; i--)
        {
            var row = (AgentRow)rows[i];
            if (i < entries.Count && row.Key == Key(i)) continue;
            row.Show(null);
            rows.RemoveAt(i);
        }
        for (int i = 0; i < entries.Count; i++)
        {
            var key = Key(i);
            if (i == rows.Count || ((AgentRow)rows[i]).Key != key)
                rows.Insert(i, new AgentRow((id, question) => AnswerRequested?.Invoke(id, question)));
            ((AgentRow)rows[i]).Show(entries[i], key, attention?[i].CanAnswer == true || attention?[i].PermissionId!=null);
        }
        if (anchorKey != null && rows.OfType<AgentRow>().FirstOrDefault(row => row.Key == anchorKey) is { } replacement &&
            replacement != anchor)
        {
            _scroll.UpdateLayout();
            _scroll.ScrollToVerticalOffset(Top(replacement) - offset);
        }
        if (focused != null && Window.GetWindow(this)?.IsActive == true)
        {
            var target = rows.OfType<AgentRow>().FirstOrDefault(row => row.Key == focused);
            if (target == null) Focus();
            else if (!target.IsKeyboardFocused) target.Focus();
        }
    }

    private void Animate()
    {
        bool run = _hasActivity && IsVisible && SystemParameters.ClientAreaAnimation;
        if (run == _breathing) return;
        _breathing = run;
        _dot.BeginAnimation(OpacityProperty, run ? new DoubleAnimation(1, .52, TimeSpan.FromSeconds(1.2))
        {
            RepeatBehavior = new RepeatBehavior(2), AutoReverse = true, FillBehavior = FillBehavior.Stop,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        } : null);
    }

    private enum Edge { Top, Left, Corner }

    private Thumb CreateGrip(Edge edge)
    {
        var grip = new ResizeGrip(edge);
        Point origin = default;
        grip.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (edge != Edge.Corner || e.ClickCount != 2) return;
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
            ResizeMoved?.Invoke(edge == Edge.Top ? 0 : delta.X, edge == Edge.Left ? 0 : delta.Y);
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
        private readonly Edge _edge;

        internal ResizeGrip(Edge edge)
        {
            _edge = edge;
            HorizontalAlignment = edge == Edge.Top ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            VerticalAlignment = edge == Edge.Left ? VerticalAlignment.Center : VerticalAlignment.Top;
            (Width, Height, Cursor, ToolTip) = edge switch
            {
                Edge.Top => (72, 15, Cursors.SizeNS, "Drag to change height."),
                Edge.Left => (14, 64, Cursors.SizeWE, "Drag to change width."),
                _ => (19, 19, Cursors.SizeNWSE, "Drag to resize. Double-click to reset.")
            };
            AutomationProperties.SetName(this, $"Resize Agent Pulse. {ToolTip}");
            Template = null;
            MouseEnter += (_, _) => InvalidateVisual();
            MouseLeave += (_, _) => InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            var pen = new Pen(IsMouseOver ? Accent : Muted, IsMouseOver ? 2.2 : 1.6)
            {
                StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
            };
            if (_edge == Edge.Top)
                dc.DrawLine(pen, new Point(22, 5), new Point(50, 5));
            else if (_edge == Edge.Left)
                dc.DrawLine(pen, new Point(5, 18), new Point(5, 46));
            else
            {
                dc.DrawLine(pen, new Point(5, 10), new Point(10, 5));
                dc.DrawLine(pen, new Point(5, 15), new Point(15, 5));
            }
        }
    }

    private sealed class AgentRow : Button
    {
        private readonly TextBlock _name = Label("", 14, Ink, true);
        private readonly TextBlock _status = Label("", 12, Muted, true);
        private readonly TextBlock _summary = Label("", 12.5, Muted);
        private readonly Path _launch = Stroke("M2,11 L11,2 M4,2 H11 V9", 13, 13, Accent);
        internal RowKey Key { get; private set; }

        private bool _canAnswer;

        internal AgentRow(Action<string, string> answer)
        {
            Height = 47;
            Cursor = Cursors.Hand;
            SetResourceReference(StyleProperty, "Flat");
            Padding = new Thickness(6, 0, 6, 0);
            var panel = new DockPanel();
            Content = panel;
            var title = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
            _launch.Margin = new Thickness(7, 1, 0, 0);
            DockPanel.SetDock(_launch, Dock.Right);
            title.Children.Add(_launch);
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
                if (Tag is "pulse" or "attention") return;
                e.Handled = true;
                if (Key.Id is not string id || Parent == null || !IsVisible) return;
                if (_canAnswer && Key.Question is { } question) answer(id, question);
                else CodexLink.Open(id);
            };
        }

        internal void Show(AgentEntry? entry, RowKey key = default, bool canAnswer = false)
        {
            Key = entry == null ? default : key;
            _canAnswer = canAnswer;
            bool attention = Key.Kind != null;
            ThreadExportMenu.Attach(this,attention ? null : entry?.Id,entry?.Name ?? "");
            Tag = entry is { CanOpen: false } && !canAnswer ? attention ? "attention" : "pulse" : null;
            _launch.Visibility = entry?.CanOpen == true && !canAnswer ? Visibility.Visible : Visibility.Collapsed;
            string destination = canAnswer ? "My Attention" : entry?.CanOpen == true ? "Codex" : attention ? "My Attention" : "Agent Pulse";
            ToolTip = entry == null ? null : $"Open {entry.Name} in {destination}";
            if (ContextMenu != null) ToolTip += "\nRight-click to export as HTML or Markdown.";
            if (Key.Question != null && entry != null) ToolTip += $"\n{entry.Summary}";
            IsEnabled = entry != null;
            Visibility = entry == null ? Visibility.Collapsed : Visibility.Visible;
            _name.Text = SingleLine(entry?.Name);
            _summary.Text = SingleLine(entry?.Summary);
            _status.Text = entry?.Status ?? "";
            AutomationProperties.SetName(this, entry == null ? "" : $"Open {_name.Text} in {destination}. {_status.Text}. {_summary.Text}");
            _status.Foreground = entry?.Status switch
            {
                "Review" or "Answer" => Accent, "Active" or "Queued" => Theme.Positive, "Waiting" or "Stale" or "Decision" or "Check" or "Question" => Theme.Warning,
                "Error" => Theme.Danger, _ => Muted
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

// A separate click target inside the tile. Keep the surrounding tile's
// action, resize grips and drag recogniser intact.
internal sealed class BriefingLink : Button
{
    private readonly TextBlock _summary;

    internal BriefingLink(Brush accent, Brush muted, Brush line, Action open)
    {
        SetResourceReference(StyleProperty, "Flat");
        Padding = new Thickness(0);
        Height = 26;
        Visibility = Visibility.Collapsed;
        var label = new TextBlock
        {
            Text = "Daily briefing", Foreground = accent, FontSize = 13, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
        };
        SizeChanged += (_, e) => label.Text = e.NewSize.Width < 245 ? "Briefing" : "Daily briefing";
        var arrow = new Path
        {
            Data = Geometry.Parse("M1,1 L5,5 1,9"), Stroke = accent, StrokeThickness = 1.7,
            StrokeLineJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center,
            Width = 7, Height = 11, Margin = new Thickness(6, 0, 1, 0)
        };
        DockPanel.SetDock(arrow, Dock.Right);
        _summary = new TextBlock
        {
            Foreground = muted, FontSize = 12.5, TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        };
        Content = new Border
        {
            BorderBrush = line, BorderThickness = new Thickness(0, 1, 0, 0),
            Child = new DockPanel { Children = { label, arrow, _summary } }
        };
        Click += (_, e) =>
        {
            e.Handled = true;
            if (IsVisible) open();
        };
    }

    internal void Update(string? summary)
    {
        string value = summary?.Trim() ?? "";
        if (_summary.Text == value) return;
        _summary.Text = value;
        bool show = value.Length > 0;
        ToolTip = show ? $"Open daily briefing · {value}" : null;
        AutomationProperties.SetName(this, show ? "Open daily briefing" : "");
        AutomationProperties.SetItemStatus(this, value);
        Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }
}
