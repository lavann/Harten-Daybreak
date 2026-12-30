using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Daybreak;

// A narrow agent list with fixed commands above and below its own viewport.
// Thread buttons keep an identity across reorders, never an index or summary.
internal sealed class CodexRail : Grid
{
    private const int Row = 44;
    private const int BriefHeight = 46;
    private readonly Grid _body = new();
    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll = Scroller();
    private readonly Border _thumb = new()
    {
        Width = 2, Background = Theme.BarMuted, Opacity = .55, CornerRadius = new CornerRadius(1),
        VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right,
        IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    private readonly TextBlock _total = Text("–", 13, Theme.BarInk);
    private readonly TextBlock _active = Text("–", 13, Theme.BarCool);
    private readonly TextBlock _provider = Text("Codex", 12, Theme.BarInk);
    private readonly TextBlock _count = Text("0", 14, Theme.BarMuted);
    private readonly TextBlock _empty = Text("No\nagents", 11, Theme.BarMuted);
    private readonly Dictionary<string, ThreadButton> _buttons = new(StringComparer.Ordinal);
    private readonly Button _attention;
    private readonly bool _shell;
    private readonly Path _bell = Glyph("M4,17 H20 L18,14 V10 C18,2 6,2 6,10 V14 Z M10,20 Q12,23 14,20 M12,2 V4", Theme.BarMuted);
    internal Button PulseButton { get; }
    internal event Action<string>? InvokeCommand;

    internal CodexRail(bool shell = false)
    {
        _shell = shell;
        Width = 54;
        Background = Theme.Bar;
        TextElement.SetFontFamily(this, new FontFamily("Segoe UI"));
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Cycle);
        AutomationProperties.SetName(this, "Codex agents");
        _body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _body.RowDefinitions.Add(new RowDefinition());
        _body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var outer = Scroller();
        outer.Content = _body;
        Children.Add(outer);

        var badge = new Border
        {
            Child = Glyph("M1,13 H6 L9,4 14,20 17,10 20,13 H23", Theme.BarAlt),
            Background = Theme.BarAccent, Width = 30, Height = 30, CornerRadius = new CornerRadius(10)
        };
        PulseButton = Command("pulse", "Open Agent Pulse", new StackPanel
        {
            Children = { badge, _provider, Counter("All", _total), Counter("Active", _active) }
        }, 96);
        PulseButton.Background = Theme.BarAlt;
        _attention = Command("attention", "My Attention", Fit(new StackPanel
        {
            Orientation = Orientation.Horizontal, Children = { _bell, _count }
        }), 40);
        _attention.Margin = new Thickness(0, 5, 0, 0);
        var briefing = Command("briefing", "Daily briefing", new StackPanel
        {
            Children =
            {
                Glyph("M2,17 H22 M6,17 A6,6 0 0 1 18,17 M12,3 V6 M3,8 L5,10 M21,8 L19,10 M6,21 H18", Theme.BarWarm),
                Text("Brief", 11, Theme.BarInk)
            }
        }, BriefHeight);
        AutomationProperties.SetHelpText(briefing, "Review progress, blockers and decisions, then resume work.");
        _body.Children.Add(new StackPanel
        {
            Margin = new Thickness(0, 6, 0, 0), Children = { PulseButton, _attention, briefing, Rule() }
        });

        _scroll.Content = _list;
        _scroll.VerticalAlignment = VerticalAlignment.Center;
        _scroll.ScrollChanged += (_, _) =>
        {
            bool overflow = _scroll.ScrollableHeight > .5 && _scroll.ViewportHeight > 0;
            _thumb.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
            if (!overflow) return;
            _thumb.Height = Math.Max(10, _scroll.ViewportHeight * _scroll.ViewportHeight / _scroll.ExtentHeight);
            double y = (_scroll.ViewportHeight - _thumb.Height) * _scroll.VerticalOffset / _scroll.ScrollableHeight;
            _thumb.Margin = new Thickness(0, y, 0, 0);
        };
        _scroll.PreviewMouseWheel += (_, e) =>
        {
            if (_scroll.ScrollableHeight <= 0) return;
            _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset - Math.Sign(e.Delta) * Row);
            e.Handled = true;
        };
        _scroll.PreviewKeyDown += Jump;
        var viewport = new Grid { Children = { _scroll, _empty, _thumb } };
        viewport.SizeChanged += (_, e) =>
        {
            _scroll.Height = Row * Math.Floor(e.NewSize.Height / Row);
        };
        SetRow(viewport, 1);
        _body.Children.Add(viewport);

        var choose = Command("choose", "Choose agents", new StackPanel
        {
            Children = { Glyph("M4,21 V19 C4,13 16,13 16,19 V21 M10,4 A4,4 0 1 0 10,12 A4,4 0 1 0 10,4 M16,10 H23 M19.5,6.5 V13.5", Theme.BarCool),
                Text("Choose", 11, Theme.BarInk) }
        }, 46);
        var projects = Command("project-centre", "Project Centre", Glyph(
            "M4,7 H20 Q22,7 22,9 V19 Q22,21 20,21 H4 Q2,21 2,19 V9 Q2,7 4,7 Z " +
            "M8,7 V4 Q8,3 9,3 H15 Q16,3 16,4 V7 M2,12 Q12,16 22,12 M12,12 V16", Theme.BarAccent), 42);
        var activity = Command("activity", "Agent Activity", new StackPanel
        {
            Children = { Glyph("M3,5 H8 M3,12 H8 M3,19 H8 M12,5 H21 M12,12 H19 M12,19 H21", Theme.BarCool),
                Text("Activity",11,Theme.BarInk) }
        }, 46);
        var footer = new StackPanel { Margin = new Thickness(0, 0, 0, 4), Children = { Rule(), activity, choose, projects } };
        if (_shell)
            footer.Children.Add(Command("agent-sidebar", "Hide agent sidebar", Glyph(
                "M4,3 H20 V21 H4 Z M14,3 V21 M7,8 L11,12 L7,16",Theme.BarMuted),38));
        SetRow(footer, 2);
        _body.Children.Add(footer);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // At very short work heights the entire rail can scroll, retaining
        // the full-size buttons. Typically only the agent list scrolls.
        double minimum = (_shell ? 388 : 350) + BriefHeight;
        _body.Height = double.IsFinite(availableSize.Height) ? Math.Max(minimum, availableSize.Height) : minimum;
        return base.MeasureOverride(availableSize);
    }

    internal void UpdateAttention(AttentionSnapshot data)
    {
        int count = data.Items.Count;
        bool problem = data.Error != null || data.Unavailable != 0;
        _count.Text = count > 0 ? count.ToString() : problem ? "!" : "0";
        _attention.Background = count > 0 ? Theme.BarWarm : Theme.BarAlt;
        _bell.Stroke = _count.Foreground = count > 0 ? Theme.Bar : problem ? Theme.BarWarm : Theme.BarMuted;
        Describe(_attention, $"My Attention · {count} items" + (problem ? " · Some activity unavailable" : ""));
    }

    internal void Update(Profile profile, PulseSnapshot snapshot)
    {
        bool error = snapshot.Error != null;
        var selected = profile.PulseThreads.Where(AgentProviders.ValidId).ToHashSet(StringComparer.Ordinal);
        _provider.Text = selected.Any(id => id.Contains(':')) ? "Agents" : "Codex";
        AutomationProperties.SetName(this, _provider.Text == "Agents" ? "Selected agents" : "Codex agents");
        var agents = snapshot.Agents.Where(a => selected.Remove(a.Id)).ToArray();
        int active = agents.Count(a => a.Status == "Active");
        _total.Text = error ? "!" : agents.Length.ToString();
        _active.Text = error ? "–" : active.ToString();
        Describe(PulseButton, error ? "Agent Pulse · Activity unavailable" :
            $"Agent Pulse · {agents.Length} total, {active} active");
        _empty.Text = error ? "Offline" : profile.PulsePrivate ? "Private" :
            profile.PulseThreads.Length == 0 ? "No\nagents" : "Checking";
        if (error || profile.PulsePrivate) agents = [];
        _empty.Visibility = agents.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var labels = Labels(agents);
        if (_buttons.Count == 0 || labels.Count == 0) _scroll.ScrollToTop();
        var focused = Keyboard.FocusedElement as ThreadButton;
        bool hadFocus = focused?.Parent == _list;
        foreach (string key in _buttons.Keys.Where(k => !labels.ContainsKey(k)).ToArray())
        {
            var old = _buttons[key];
            _buttons.Remove(key);
            old.Click -= ThreadClick;
            old.Retire();
            _list.Children.Remove(old);
        }

        int index = 0;
        foreach (var agent in agents.OrderBy(a => Rank(a.Status)).ThenByDescending(a => a.Updated)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (!_buttons.TryGetValue(agent.Id, out var row))
            {
                row = new ThreadButton(_shell) { Tag = agent.Id };
                row.Click += ThreadClick;
                _buttons.Add(agent.Id, row);
            }
            row.Present(labels[agent.Id], agent);
            if (index >= _list.Children.Count || _list.Children[index] != row)
            {
                if (row.Parent == _list) _list.Children.Remove(row);
                _list.Children.Insert(index, row);
            }
            index++;
        }
        if (hadFocus && focused != null && !focused.IsKeyboardFocused)
            (focused.Parent == _list ? (Button)focused : PulseButton).Focus();
    }

    private void Jump(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not ThreadButton current) return;
        int page = Math.Max(1, (int)(_scroll.ViewportHeight / Row));
        int last = _list.Children.Count - 1;
        int index = _list.Children.IndexOf(current);
        int target = e.Key switch
        {
            Key.Home => 0, Key.End => last,
            Key.PageUp => Math.Max(0, index - page), Key.PageDown => Math.Min(last, index + page),
            _ => -1
        };
        if (index >= 0 && target >= 0) e.Handled = _list.Children[target].Focus();
    }

    private void ThreadClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ThreadButton { Tag: string id, IsEnabled: true } button ||
            button.Parent != _list || _buttons.GetValueOrDefault(id) != button) return;
        InvokeCommand?.Invoke(_shell ? "agent:" + id : button.CanOpen ? "thread:" + id : "pulse");
    }

    private static int Rank(string status) => status switch
    {
        "Waiting" => 0, "Error" => 1, "Active" => 2, "Stale" => 3, "Idle" => 5, _ => 4
    };

    private static readonly Regex Numbered = new(@"\b(\p{L}+)[ #\-]*([0-9]{1,3})\b", RegexOptions.NonBacktracking);
    private static readonly Regex Words = new(@"[\p{L}\p{N}]+", RegexOptions.NonBacktracking);

    // Assign collisions in identity order so changing activity never renames a button.
    private static Dictionary<string, string> Labels(AgentEntry[] agents)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var agent in agents.OrderBy(a => a.Id, StringComparer.Ordinal))
        {
            string value;
            var name = agent.Name ?? "";
            var match = Numbered.Match(name);
            if (match.Success)
                value = match.Groups[1].Value[..1].ToUpperInvariant() + match.Groups[2].Value;
            else
            {
                var words = Words.Matches(name);
                value = words.Count switch
                {
                    0 => "A",
                    1 => words[0].Value[..1],
                    _ => words[0].Value[..1] + words[^1].Value[..1]
                };
                value = value.ToUpperInvariant();
            }
            string unique = value;
            for (int n = 2; !used.Add(unique); n++) unique = value + "·" + n;
            labels.Add(agent.Id, unique);
        }
        return labels;
    }

    private sealed class ThreadButton : Button
    {
        private readonly TextBlock _initials = Text("", 14, Theme.BarInk);
        private readonly Border _dot = new()
        {
            Height = 11, Width = 11, CornerRadius = new CornerRadius(6), BorderBrush = Theme.Bar,
            BorderThickness = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        private readonly ToolTip _tip = new();
        internal bool CanOpen { get; private set; }
        private readonly bool _shell;

        internal ThreadButton(bool shell)
        {
            _shell = shell;
            Style = TryFindResource("Flat") as Style;
            Width = 46;
            Height = Row - 4;
            Margin = new Thickness(0, 2, 0, 2);
            ToolTipService.SetInitialShowDelay(this, 250);
            ToolTip = _tip;
            HorizontalContentAlignment = HorizontalAlignment.Center;
            VerticalContentAlignment = VerticalAlignment.Center;
            Content = new Grid
            {
                Width = 38, Height = 38, Children =
                {
                    new Border
                    {
                        Background = Theme.BarAlt, CornerRadius = new CornerRadius(11),
                        Width = 34, Height = 34, Padding = new Thickness(3), Child = Fit(_initials)
                    },
                    _dot
                }
            };
            GotKeyboardFocus += (_, _) => BringIntoView();
        }

        internal void Present(string label, AgentEntry agent)
        {
            ThreadExportMenu.Attach(this,agent.Id,agent.Name);
            CanOpen = !_shell && agent.CanOpen;
            string state = agent.Status is "Active" or "Waiting" or "Error" or "Stale" or "Idle" ? agent.Status : "Unknown";
            string title = string.IsNullOrWhiteSpace(agent.Name) ? "Agent" : agent.Name.ReplaceLineEndings(" ").Trim();
            string description = $"{title} · {state}";
            if (_tip.Content as string == description && _initials.Text == label) return;
            _tip.IsOpen = false;
            _tip.Content = description;
            _initials.Text = label;
            _initials.Foreground = state switch
            {
                "Waiting" => Theme.BarWarm, "Active" => Theme.BarCool,
                "Error" => ErrorInk, "Idle" => Theme.BarMuted, _ => Theme.BarInk
            };
            _dot.Background = _initials.Foreground;
            _dot.Opacity = state is "Idle" or "Unknown" ? .6 : 1;
            AutomationProperties.SetName(this, description);
            AutomationProperties.SetItemStatus(this, state);
            AutomationProperties.SetHelpText(this, CanOpen ? "Open conversation in Codex" : "Open Agent Pulse");
        }

        internal void Retire()
        {
            ThreadExportMenu.Attach(this,null,"");
            IsEnabled = false;
            CanOpen = false;
            Tag = null;
            _tip.IsOpen = false;
            _tip.Content = ToolTip = null;
            _initials.Text = "";
            AutomationProperties.SetName(this, "");
            AutomationProperties.SetItemStatus(this, "");
            AutomationProperties.SetHelpText(this, "");
        }
    }

    private static Brush ErrorInk => Theme.IsDaybreak ? Brushes.LightCoral : Theme.Danger;
    private Button Command(string key, string hint, UIElement content, double height)
    {
        var button = new Button
        {
            Style = TryFindResource("Flat") as Style, Tag = key, Width = 46, Height = height, Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        Describe(button, hint);
        button.Click += (_, _) => InvokeCommand?.Invoke(key);
        return button;
    }

    private static void Describe(Button button, string description)
    {
        if (button.ToolTip as string == description) return;
        button.ToolTip = description;
        AutomationProperties.SetName(button, description);
    }

    private static ScrollViewer Scroller() => new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false, PanningMode = PanningMode.VerticalOnly
    };

    private static Border Rule() => new()
    {
        Margin = new Thickness(0, 4, 0, 4), Height = 1, Width = 32, Background = Theme.BarMuted, Opacity = .24
    };

    private static Viewbox Fit(UIElement child) => new() { Child = child, StretchDirection = StretchDirection.DownOnly };

    private static UIElement Counter(string label, TextBlock value)
    {
        var row = new Grid { Width = 40, Height = 19 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var title = Fit(Text(label, 10, Theme.BarMuted));
        title.HorizontalAlignment = HorizontalAlignment.Left;
        var number = Fit(value);
        SetColumn(number, 1);
        row.Children.Add(title);
        row.Children.Add(number);
        return row;
    }

    private static TextBlock Text(string value, double size, Brush colour) => new()
    {
        Text = value, FontSize = size, Foreground = colour, FontWeight = FontWeights.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center
    };

    private static Path Glyph(string geometry, Brush brush) => new()
    {
        Data = Geometry.Parse(geometry), Stroke = brush, StrokeThickness = 1.9, Width = 24, Height = 24,
        StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
    };
}
