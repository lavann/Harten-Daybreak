using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class AttentionDetails : Window
{
    private sealed record Row(AttentionItem Item, string Name, Border View, Button? Open, Button? Review, Button? Answer);

    private readonly bool _privacy;
    private readonly bool _shell;
    private readonly bool _draftOnly;
    private readonly TextBlock _status = Label("", Theme.Muted, 13);
    private readonly TextBlock _notice = Label("", Theme.Warning, 13);
    private readonly TextBlock _replyStatus = Label("", Theme.Accent, 13, true);
    private readonly TextBlock _empty = Label("", Theme.Muted, 15, true);
    private readonly Dictionary<string, TextBlock> _counts = new();
    private readonly StackPanel _rows = new();
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        PanningMode = PanningMode.VerticalOnly, Focusable = false
    };
    private readonly Button _undo = ActionButton("Undo review");
    private readonly Button _restoreQuestion = ActionButton("Restore question", compact: true);
    private readonly Button _pulse = ActionButton("Agent Pulse", primary: true);
    private Row[] _visible = [];
    private bool _closed;

    internal Action<AttentionItem>? MarkReviewed { get; set; }
    internal Action? UndoReview { get; set; }
    internal Action? OpenPulse { get; set; }
    internal Action<AttentionItem>? AnswerRequested { get; set; }
    internal Action<AttentionItem>? ReviewPermission { get; set; }
    internal Action? OpenConnections { get; set; }
    internal Action<AttentionItem>? AlreadyAnswered { get; set; }
    internal Action<string>? RestoreAnswered { get; set; }

    internal void ReplyStatus(string text)
    {
        if (_closed || _privacy) return;
        _replyStatus.Text = text;
        _replyStatus.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal AttentionDetails(Window? owner, bool privacy, bool shell = false, bool liveShell = false)
    {
        _shell = shell;
        _draftOnly = shell && !liveShell;
        _privacy = privacy;
        Title = "My Attention · Harten Daybreak";
        if (owner?.IsVisible == true) Owner = owner;
        ShowInTaskbar = Owner == null;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(privacy ? 486 : 638, area.Width);
        Height = Math.Min(privacy ? 274 : 762, area.Height);
        MinWidth = Math.Min(420, Width);
        MinHeight = Math.Min(privacy ? 274 : 460, Height);
        ResizeMode = privacy ? ResizeMode.NoResize : ResizeMode.CanResizeWithGrip;
        UseLayoutRounding = true;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        Background = Theme.Surface;
        Foreground = Theme.Ink;

        var root = new DockPanel { Background = Background };
        Content = root;
        var header = new DockPanel { Margin = new Thickness(22, 16, 22, 10) };
        _status.Text = privacy ? "Private display" : "";
        Place(header, _status, Dock.Right);
        var connections=ActionButton("Connections",compact:true);
        connections.ToolTip="Manage live updates and permission requests";
        connections.Click+=(_,_)=>OpenConnections?.Invoke();
        Place(header,connections,Dock.Right);
        SizeChanged+=(_,_)=>_status.Visibility=ActualWidth<540 ? Visibility.Collapsed:Visibility.Visible;
        header.Children.Add(Label("My Attention", Theme.Ink, 23, true));
        Place(root, header, Dock.Top);

        AddFilters(root);

        var footer = new DockPanel();
        var close = ActionButton("Close");
        close.TabIndex = 3;
        close.Margin = new Thickness(8, 0, 0, 0);
        close.Click += (_, _) => Close();
        _pulse.TabIndex = 2;
        _pulse.ToolTip = "View all agents in Agent Pulse";
        _pulse.Click += (_, _) => OpenPulse?.Invoke();
        Place(footer, close, Dock.Right);
        Place(footer, _pulse, Dock.Right);
        _undo.TabIndex = 1;
        _undo.HorizontalAlignment = HorizontalAlignment.Left;
        _undo.Visibility = Visibility.Collapsed;
        _undo.ToolTip = "Return the last reviewed item to My Attention";
        _undo.Click += (_, _) => { if (_undo.IsVisible && !_privacy) UndoReview?.Invoke(); };
        _restoreQuestion.Visibility = Visibility.Collapsed;
        _restoreQuestion.ToolTip = "Show the last question marked already answered. Nothing is sent to Codex.";
        _restoreQuestion.Margin = new Thickness(0, 0, 7, 0);
        _restoreQuestion.Click += (_, _) =>
        {
            if (!_privacy && _restoreQuestion.IsVisible && _source.RestoreQuestion is { } key)
                RestoreAnswered?.Invoke(key);
        };
        if (!privacy) footer.Children.Add(new WrapPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Children = { _restoreQuestion, _undo }
        });
        else footer.Children.Add(new Border());
        Place(root, new Border
        {
            Child = footer, Background = Theme.Card, BorderBrush = Theme.Line,
            BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(20, 13, 20, 13)
        }, Dock.Bottom);

        _notice.Visibility = Visibility.Collapsed;
        _notice.Margin = new Thickness(22, 0, 22, 12);
        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Polite);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.TextAlignment = TextAlignment.Center;
        _empty.Margin = new Thickness(18, 0, 18, 0);
        AutomationProperties.SetLiveSetting(_empty, AutomationLiveSetting.Polite);
        if (privacy)
        {
            _notice.TextAlignment = TextAlignment.Center;
            root.Children.Add(new Grid { Children = { _empty, _notice } });
        }
        else
        {
            Place(root, _notice, Dock.Top);
            _replyStatus.Margin = new Thickness(22, 0, 22, 12);
            _replyStatus.Visibility = Visibility.Collapsed;
            AutomationProperties.SetLiveSetting(_replyStatus, AutomationLiveSetting.Polite);
            Place(root, _replyStatus, Dock.Top);
            _scroll.Content = _rows;
            AutomationProperties.SetName(_scroll, "Items needing attention");
            root.Children.Add(new Border
            {
                BorderBrush = Theme.Line, BorderThickness = new Thickness(0, 1, 0, 0), Background = Theme.Card,
                Child = new Grid { Children = { _scroll, _empty } }
            });
        }
        PreviewKeyDown += (_, e) =>
        {
            if (HandleFilterKey(e)) { e.Handled = true; return; }
            if (e.Key == Key.Escape) Close();
            else if (e.IsRepeat && e.Key is Key.Enter or Key.Space && e.OriginalSource is not TextBox)
            { e.Handled = true; return; }
            else if (!privacy && e.Key == Key.PageDown) _scroll.PageDown();
            else if (!privacy && e.Key == Key.PageUp) _scroll.PageUp();
            else return;
            e.Handled = true;
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _source = AttentionSnapshot.Empty;
            _query?.Clear();
            _visible = [];
            _rows.Children.Clear();
        };
    }

    internal void Update(AttentionSnapshot snapshot)
    {
        if (_closed) return;
        UpdateCounts(snapshot);

        bool failed = !string.IsNullOrWhiteSpace(snapshot.Error);
        int missing = snapshot.Unavailable;
        string unavailable = missing == 1 ? "1 agent has no recent status." : $"{missing:N0} agents have no recent status.";
        _notice.Text = failed ? (_privacy ? "Status unavailable." : snapshot.Error!) : "";
        if (missing > 0) _notice.Text = (_notice.Text + " " + unavailable).Trim();
        _notice.Foreground = failed ? Theme.Danger : Theme.Warning;
        _notice.Visibility = _notice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // In private display no item, name, summary, timestamp or provider error is retained.
        if (_privacy)
        {
            _empty.Text = "All clear";
            _empty.Visibility = snapshot.Items.Count == 0 && !failed && missing == 0 ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        _status.Text = snapshot.Checked == default ? "" : $"Checked {snapshot.Checked.ToLocalTime():T}";
        bool undoFocused = _undo.IsKeyboardFocused;
        _undo.Visibility = snapshot.CanUndo ? Visibility.Visible : Visibility.Collapsed;
        _restoreQuestion.Visibility = snapshot.RestoreQuestion == null ? Visibility.Collapsed : Visibility.Visible;
        if (undoFocused && !snapshot.CanUndo && IsActive) _pulse.Focus();
        bool refresh = !ReferenceEquals(_source, snapshot) && (_source.Error != snapshot.Error ||
            _source.Unavailable != snapshot.Unavailable || !_source.Items.SequenceEqual(snapshot.Items));
        _source = snapshot;
        if (refresh || _empty.Text.Length == 0) ApplyFilter(resetScroll: false);
    }

    private void Reconcile(IReadOnlyList<AttentionItem> items)
    {
        var previous = _visible.ToList();
        var focused = previous.FirstOrDefault(row => row.View.IsKeyboardFocusWithin);
        bool reviewing = focused?.Review?.IsKeyboardFocused == true;
        bool answering = focused?.Answer?.IsKeyboardFocused == true;
        double Top(Row row) => row.View.TranslatePoint(default, _rows).Y;
        var anchor = _scroll.VerticalOffset > 0
            ? previous.FirstOrDefault(row => Top(row) + row.View.ActualHeight > _scroll.VerticalOffset) : null;
        double offset = anchor == null ? 0 : Top(anchor) - _scroll.VerticalOffset;

        // Only reuse an unchanged item. A button's target never becomes a newer event or a different agent.
        var names = ThreadChoice.ForPicker(_source.Items.Select(i => new ThreadChoice(i.Agent.Id, i.Agent.Name, i.Agent.Updated)))
            .ToDictionary(choice => choice.Id, choice => choice.Name);
        var next = new List<Row>();
        foreach (var item in items)
        {
            string name = names[item.Agent.Id];
            int found = previous.FindIndex(row => row.Name == name && Equals(row.Item, item));
            next.Add(found < 0 ? CreateRow(item, name) : previous[found]);
            if (found >= 0) previous.RemoveAt(found);
        }
        _visible = next.ToArray();
        foreach (var removed in previous) _rows.Children.Remove(removed.View);
        for (int i = 0; i < next.Count; i++)
        {
            var view = next[i].View;
            if (i < _rows.Children.Count && _rows.Children[i] == view) continue;
            if (view.Parent == _rows) _rows.Children.Remove(view);
            _rows.Children.Insert(i, view);
        }
        // One agent may have several questions and a current report at the same time.
        // Preserve the observation being read, never jump to that agent's first item.
        Row? Match(Row old) => next.FirstOrDefault(row => row.View == old.View)
            ?? next.FirstOrDefault(row => row.Item.Agent.Id == old.Item.Agent.Id &&
                row.Item.QuestionKey == old.Item.QuestionKey && row.Item.Kind == old.Item.Kind &&
                row.Item.Agent.Updated == old.Item.Agent.Updated);
        if (anchor != null && Match(anchor) is { } replacement)
        {
            _scroll.UpdateLayout();
            _scroll.ScrollToVerticalOffset(Top(replacement) - offset);
        }
        if (focused == null || !IsActive) return;
        if (Match(focused) is { } target)
        {
            if (!target.View.IsKeyboardFocusWithin)
                (reviewing ? target.Review : answering ? target.Answer : target.Open)?.Focus();
        }
        else if (reviewing && _undo.IsVisible) _undo.Focus();
        else _pulse.Focus();
    }

    private Row CreateRow(AttentionItem item, string name)
    {
        var agent = item.Agent;
        var content = new StackPanel();
        var view = new Border
        {
            Child = content, Margin = new Thickness(22, 0, 22, 0), Padding = new Thickness(0, 14, 0, 14),
            BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = Theme.Line
        };
        var meta = new DockPanel();
        var time = Label(item.PermissionId!=null && agent.Updated is {} opened
            ? $"Until {opened.AddSeconds(60).ToLocalTime():T}" :
            agent.Updated?.ToLocalTime().ToString("g") ?? "Time unavailable", Theme.Muted, 12);
        time.Margin = new Thickness(10, 0, 0, 0);
        Place(meta, time, Dock.Right);
        string label = _shell || item.PermissionId!=null ? $"{item.Label}  ·  {AgentProviders.Source(agent.Id)}" :
            agent.CanOpen ? item.Label : $"{item.Label}  ·  Activity only";
        meta.Children.Add(Label(label, CategoryColour(item.Kind), 13, true));
        content.Children.Add(meta);
        var heading = Label(name, Theme.Ink, 16, true);
        heading.Margin = new Thickness(0, 3, 0, 0);
        content.Children.Add(heading);
        if (!string.IsNullOrWhiteSpace(agent.Summary))
        {
            var summary = Label(agent.Summary, Theme.Ink, 14);
            summary.LineHeight = 20;
            summary.Margin = new Thickness(0, 4, 0, 0);
            content.Children.Add(summary);
        }
        var actions = new WrapPanel();
        Button? open = null, review = null, answer = null;
        bool Current(Button button) => !_closed && !_privacy && button.IsVisible && view.Parent == _rows &&
            _visible.Any(row => row.View == view);
        if (item.PermissionId!=null)
        {
            answer=ActionButton("Review permission",primary:true,compact:true);
            answer.ToolTip="Read the complete request. The provider takes over after 60 seconds.";
            AutomationProperties.SetName(answer,"Review permission · "+name);
            answer.Click+=(_,_)=> { if (Current(answer)) ReviewPermission?.Invoke(item); };
            actions.Children.Add(answer);
        }
        else if (item.CanAnswer && agent.CanOpen && item.QuestionKey != null && item.Kind == "Decision")
        {
            bool sent = item.Delivery != ReplyState.None;
            answer = ActionButton(_draftOnly ? "Draft reply…" : sent ? "Check queue" : "Answer", primary: !sent, compact: true);
            answer.ToolTip = _draftOnly ? "Prepare a reply to copy yourself. This does not send anything." :
                sent ? "Check whether Codex still has this answer queued" : "Answer here in My Attention";
            AutomationProperties.SetName(answer, $"{answer.Content} · {name}");
            AutomationProperties.SetHelpText(answer, agent.Summary);
            answer.Click += (_, _) =>
            {
                if (Current(answer)) AnswerRequested?.Invoke(item);
            };
            actions.Children.Add(answer);
        }
        if (!_shell && agent.CanOpen)
        {
            open = ActionButton("Open in Codex ↗", compact: true);
            open.Foreground = Theme.Accent;
            open.ToolTip = $"Open {name} in Codex";
            AutomationProperties.SetName(open, $"Open {name} in Codex");
            AutomationProperties.SetHelpText(open, $"{item.Label}. {agent.Summary}");
            open.Click += (sender, _) =>
            {
                if (Current((Button)sender) && agent.CanOpen) CodexLink.Open(agent.Id);
            };
            actions.Children.Add(open);
        }
        if (item.Kind is "Review" or "Error")
        {
            review = ActionButton("Mark reviewed", compact: true);
            review.ToolTip = "Hide this update in Daybreak only. Codex is unchanged.";
            AutomationProperties.SetName(review, $"Mark {name} reviewed in Daybreak");
            AutomationProperties.SetHelpText(review, (string)review.ToolTip);
            review.Click += (sender, _) =>
            {
                if (Current((Button)sender)) MarkReviewed?.Invoke(item);
            };
            actions.Children.Add(review);
        }
        if (item.CanAcknowledge)
        {
            var handled = ActionButton("Already answered", compact: true);
            handled.ToolTip = "Hide this question in Daybreak only. Nothing is sent. Use Restore question to undo.";
            AutomationProperties.SetName(handled, $"Already answered · {name}");
            AutomationProperties.SetHelpText(handled, (string)handled.ToolTip);
            handled.Click += (_, _) => { if (Current(handled)) AlreadyAnswered?.Invoke(item); };
            actions.Children.Add(handled);
        }
        content.Children.Add(actions);
        return new Row(item, name, view, open, review, answer);
    }

    private static Button ActionButton(string title, bool primary = false, bool compact = false) => new()
    {
        Style = Application.Current.TryFindResource("Pill") as Style, Content = title, TabIndex = 0,
        Foreground = primary ? Theme.AccentInk : Theme.Ink, Background = primary ? Theme.Accent : Theme.Soft,
        FontSize = compact ? 13 : 14, Padding = compact ? new Thickness(11, 6, 11, 6) : new Thickness(14, 9, 14, 9),
        Margin = compact ? new Thickness(0, 10, 8, 0) : new Thickness(0), ClickMode = ClickMode.Release
    };

    private static TextBlock Label(string text, Brush colour, double size, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = colour, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
    };

    private static void Place(DockPanel panel, UIElement child, Dock side)
    {
        DockPanel.SetDock(child, side);
        panel.Children.Add(child);
    }
}
