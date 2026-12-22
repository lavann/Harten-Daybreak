using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed class WorkspaceAgentPicker : Window
{
    private const int Limit = 100;
    private readonly List<string> _ids;
    private readonly TextBlock _count = Label("", Theme.Muted, 13);
    private readonly StackPanel _rows = new();
    private readonly List<(string Name, CheckBox Check, Border Row)> _items = [];
    private readonly Button _clear = ActionButton("Clear all");
    private readonly RadioButton _none = new()
    {
        GroupName = Guid.NewGuid().ToString("N"), Content = "Don’t open a conversation",
        VerticalContentAlignment = VerticalAlignment.Center, Foreground = Theme.Ink, Cursor = Cursors.Hand
    };

    internal string[] Selected => _ids.ToArray();
    internal string? OpenThreadId { get; private set; }

    internal WorkspaceAgentPicker(Window owner, IReadOnlyList<ThreadChoice> available,
        IReadOnlyList<string> selected, string? openId, bool privacy)
    {
        _ids = selected.Where(AgentProviders.ValidId).Distinct().ToList();
        OpenThreadId = openId != null && _ids.Contains(openId) && AgentEntry.ConversationUrl(openId) != null
            ? openId : null;
        Title = "Workspace agents · Daybreak Start";
        if (owner.IsVisible) Owner = owner;
        ShowInTaskbar = Owner == null;
        WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Width = Math.Min(518, SystemParameters.WorkArea.Width);
        Height = Math.Min(privacy ? 298 : 600, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(400, Width);
        MinHeight = Math.Min(privacy ? 298 : 452, Height);
        Background = Theme.Surface;
        Foreground = Theme.Ink;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        UseLayoutRounding = true;

        var root = new DockPanel();
        Content = root;
        var cancel = ActionButton("Cancel");
        cancel.IsCancel = true;
        var done = ActionButton("Done");
        done.Background = Theme.Accent;
        done.Foreground = Theme.AccentInk;
        done.Margin = new Thickness(8, 0, 0, 0);
        done.Click += (_, _) => DialogResult = true;
        var actions = new DockPanel();
        Place(actions, done, Dock.Right);
        Place(actions, cancel, Dock.Right);
        _count.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(_count, AutomationLiveSetting.Polite);
        actions.Children.Add(_count);
        Place(root, new Border
        {
            Child = actions, Background = Theme.Card, BorderBrush = Theme.Line,
            BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(22, 13, 22, 13)
        }, Dock.Bottom);
        var header = new StackPanel();
        header.Children.Add(Label("Workspace agents", Theme.Ink, 22, true));
        var margin = new Thickness(22, 15, 22, 18);
        if (privacy)
        {
            // Do not build any name, tooltip or automation label from the agent list.
            header.Margin = margin;
            header.Children.Add(Hint("Private display hides agent names. Keep the saved links or remove them from this workspace."));
            var unlink = new CheckBox
            {
                Content = "Remove all agent links", Foreground = Theme.Ink, Cursor = Cursors.Hand,
                Margin = new Thickness(0, 16, 0, 0), VerticalContentAlignment = VerticalAlignment.Center
            };
            header.Children.Add(unlink);
            var stop = new CheckBox
            {
                Content = "Remove the Codex launch preference", Foreground = Theme.Ink, Cursor = Cursors.Hand,
                Margin = new Thickness(0, 10, 0, 0), VerticalContentAlignment = VerticalAlignment.Center,
                Visibility = OpenThreadId == null ? Visibility.Collapsed : Visibility.Visible
            };
            header.Children.Add(stop);
            var original = _ids.ToArray();
            string? launch = OpenThreadId;
            void Review()
            {
                bool remove = unlink.IsChecked == true;
                stop.IsEnabled = !remove;
                _ids.Clear();
                if (!remove) _ids.AddRange(original);
                OpenThreadId = remove || stop.IsChecked == true ? null : launch;
                UpdateCount();
            }
            unlink.Checked += (_, _) => Review();
            unlink.Unchecked += (_, _) => Review();
            stop.Checked += (_, _) => Review();
            stop.Unchecked += (_, _) => Review();
            root.Children.Add(Scroll(header));
            Review();
            return;
        }

        header.Children.Add(Hint("Restoring this workspace focuses Agent Pulse on the linked agents. You can return to all agents in Pulse."));
        var query = new TextBox
        {
            Background = Brushes.Transparent, Foreground = Theme.Ink, CaretBrush = Theme.Ink,
            SelectionBrush = Theme.Accent, BorderThickness = new Thickness(0), MaxLength = 160,
            Padding = new Thickness(9, 7, 9, 7)
        };
        AutomationProperties.SetName(query, "Filter agents by name");
        var placeholder = Label("Filter agents by name", Theme.Muted, 14);
        placeholder.Margin = new Thickness(12, 0, 0, 0);
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.IsHitTestVisible = false;
        var search = Frame(new Grid { Children = { query, placeholder } });
        query.IsKeyboardFocusedChanged += (_, _) => search.BorderBrush = query.IsKeyboardFocused ? Theme.Accent : Theme.Line;
        var tools = new DockPanel { Margin = new Thickness(0, 13, 0, 10) };
        _clear.Margin = new Thickness(8, 0, 0, 0);
        _clear.ToolTip = "Unlink all agents, including filtered and unavailable entries";
        _clear.Click += (_, _) =>
        {
            foreach (var item in _items) item.Check.IsChecked = false;
        };
        Place(tools, _clear, Dock.Right);
        tools.Children.Add(search);
        header.Children.Add(tools);

        _none.IsChecked = OpenThreadId == null;
        _none.Checked += (_, _) => OpenThreadId = null;
        var choices = ThreadChoice.ForPicker(available.Where(a => AgentProviders.ValidId(a.Id)));
        var missing = _ids.Except(choices.Select(a => a.Id)).ToArray();
        foreach (var choice in choices) AddRow(choice.Id, choice.Name, true);
        for (int i = 0; i < missing.Length; i++)
            AddRow(missing[i], $"Unavailable agent {i + 1}", false);
        var empty = Hint("No agents match this search.");
        empty.TextAlignment = TextAlignment.Center;
        empty.Margin = new Thickness(10, 20, 10, 20);
        empty.Visibility = Visibility.Collapsed;
        _rows.Children.Add(empty);
        _rows.Margin = new Thickness(4);
        var explanation = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        explanation.Children.Add(_none);
        explanation.Children.Add(Hint("Choose Open for one linked Codex agent to open its conversation when you restore this workspace."));
        var scroll = Scroll(_rows);
        if (Height < 452)
        {
            scroll.Content = null;
            scroll.Content = new StackPanel { Margin = margin, Children = { header, Frame(_rows), explanation } };
            root.Children.Add(scroll);
        }
        else
        {
            var body = new DockPanel { Margin = margin };
            Place(body, header, Dock.Top);
            Place(body, explanation, Dock.Bottom);
            body.Children.Add(Frame(scroll));
            root.Children.Add(body);
        }
        query.TextChanged += (_, _) =>
        {
            string text = query.Text.Trim();
            placeholder.Visibility = query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var item in _items)
                item.Row.Visibility = item.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible : Visibility.Collapsed;
            empty.Visibility = _items.Any(x => x.Row.Visibility == Visibility.Visible) ? Visibility.Collapsed : Visibility.Visible;
            scroll.ScrollToTop();
        };
        UpdateCount();
        Loaded += (_, _) => query.Focus();
    }

    private void AddRow(string id, string name, bool available)
    {
        bool codex = AgentEntry.ConversationUrl(id) != null;
        var label = Label(name, Theme.Ink, 14, true);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        var details = new StackPanel { Children = { label } };
        if (!available) details.Children.Add(Hint("Outside Agent Pulse. Untick to remove."));
        else if (!codex) details.Children.Add(Hint("Activity only"));
        var include = new CheckBox
        {
            Content = details, IsChecked = _ids.Contains(id), VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Cursor = Cursors.Hand,
            ToolTip = available ? $"{name}\n{id}" : $"Saved link · {id}"
        };
        AutomationProperties.SetName(include, $"Link {name}");
        var panel = new DockPanel();
        var open = new RadioButton
        {
            GroupName = _none.GroupName, Content = "Open", IsChecked = OpenThreadId == id, ToolTip = include.ToolTip,
            VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0), Cursor = Cursors.Hand, Foreground = Theme.Ink
        };
        AutomationProperties.SetName(open, $"Open {name} in Codex on restore");
        if (codex && (available || OpenThreadId == id)) Place(panel, open, Dock.Right);
        panel.Children.Add(include);
        var row = new Border { Child = panel, Padding = new Thickness(9, 9, 9, 9), CornerRadius = new CornerRadius(6) };
        void Highlight()
        {
            bool linked = include.IsChecked == true;
            open.IsEnabled = linked && available;
            open.Foreground = open.IsEnabled ? Theme.Ink : Theme.Muted;
            row.Background = row.IsMouseOver || row.IsKeyboardFocusWithin ? Theme.Hover : linked ? Theme.Soft : Theme.Card;
        }
        include.Checked += (_, _) => { if (!_ids.Contains(id)) _ids.Add(id); Highlight(); UpdateCount(); };
        include.Unchecked += (_, _) =>
        {
            _ids.Remove(id);
            if (OpenThreadId == id) _none.IsChecked = true;
            Highlight();
            UpdateCount();
        };
        open.Checked += (_, _) =>
        {
            if (available && codex && _ids.Contains(id)) OpenThreadId = id;
        };
        row.IsKeyboardFocusWithinChanged += (_, _) => Highlight();
        row.MouseEnter += (_, _) => Highlight();
        row.MouseLeave += (_, _) => Highlight();
        Highlight();
        _items.Add((name, include, row));
        _rows.Children.Add(row);
    }

    private void UpdateCount()
    {
        _count.Text = _ids.Count == Limit ? "100 linked · limit reached" : $"{_ids.Count} linked";
        _clear.IsEnabled = _ids.Count > 0;
        foreach (var (_, check, _) in _items)
            check.IsEnabled = check.IsChecked == true || _ids.Count < Limit;
    }

    private static ScrollViewer Scroll(UIElement child) => new()
    {
        Content = child, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly
    };

    private static Button ActionButton(string text) => new()
    {
        Style = Application.Current.TryFindResource("Pill") as Style, Content = text,
        MinWidth = 78, Background = Theme.Soft, Foreground = Theme.Ink
    };

    private static Border Frame(UIElement child) => new()
    {
        Child = child, Background = Theme.Card, BorderThickness = new Thickness(1),
        BorderBrush = Theme.Line, CornerRadius = new CornerRadius(8)
    };

    private static TextBlock Label(string text, Brush ink, double size, bool bold = false) => new()
    {
        Text = text, Foreground = ink, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
    };

    private static TextBlock Hint(string text)
    {
        var hint = Label(text, Theme.Muted, 13);
        hint.Margin = new Thickness(0, 4, 0, 0);
        hint.TextWrapping = TextWrapping.Wrap;
        return hint;
    }

    private static void Place(DockPanel panel, UIElement child, Dock side)
    {
        DockPanel.SetDock(child, side);
        panel.Children.Add(child);
    }
}
