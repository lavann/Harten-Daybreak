using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed class ProjectReview : Window
{
    private readonly List<(WorkspaceTarget Target, CheckBox Box)> _items = [];
    private readonly CheckBox _layout = new();
    private readonly CheckBox _conversation = new();
    private readonly bool _canOpenConversation;
    private readonly TextBlock _count = Label("", Theme.Muted, 13);
    private readonly Button _open = new();

    internal WorkspaceTarget[] Selected => _items.Where(i => i.Box.IsChecked == true && i.Box.IsEnabled)
        .Select(i => i.Target).ToArray();
    internal bool WithLayout => _layout.IsChecked == true;
    internal bool WithConversation => _conversation.IsEnabled && _conversation.IsChecked == true;

    internal ProjectReview(Window owner, Workspace workspace, IReadOnlyDictionary<string, string> chrome,
        string? conversationName, Func<string, bool>? folderAvailable = null, WorkProfile? workProfile = null)
    {
        _canOpenConversation = workspace.OpenThreadId != null && conversationName != null;
        Title = "Open workspace · Daybreak Start";
        if (owner.IsVisible) Owner = owner;
        ShowInTaskbar = Owner == null;
        WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Width = Math.Min(558, SystemParameters.WorkArea.Width);
        Height = Math.Min(620, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(390, Width);
        MinHeight = Math.Min(340, Height);
        Background = Theme.Surface;
        Foreground = Theme.Ink;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        UseLayoutRounding = true;

        var root = new DockPanel();
        Content = root;
        _open.Style = TryFindResource("Pill") as Style;
        _open.Background = Theme.Accent;
        _open.Foreground = Theme.AccentInk;
        _open.Click += (_, _) => { if (_open.IsEnabled) DialogResult = true; };
        var cancel = new Button { Style = _open.Style, Content = "Cancel", IsCancel = true, Margin = new Thickness(8,0,8,0) };
        var actions = new DockPanel();
        DockPanel.SetDock(_open, Dock.Right);
        DockPanel.SetDock(cancel, Dock.Right);
        actions.Children.Add(_open);
        actions.Children.Add(cancel);
        actions.Children.Add(_count);
        AutomationProperties.SetLiveSetting(_count, AutomationLiveSetting.Polite);
        var footer = new Border
        {
            Background = Theme.Card, BorderBrush = Theme.Line, BorderThickness = new Thickness(0,1,0,0),
            Child = actions, Padding = new Thickness(20,13,20,13)
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var body = new StackPanel { Margin = new Thickness(22,16,22,18) };
        body.Children.Add(Label(workspace.Name, Theme.Ink, 22, true));
        if (workProfile != null) body.Children.Add(Hint($"Work profile on success · {workProfile.Name} · {WorkProfilesWindow.Summary(workProfile)}"));
        body.Children.Add(Hint("Choose what to open this time. Saved choices stay the same. Each request can open a new tab or window."));
        root.Children.Add(new ScrollViewer
        {
            Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly
        });
        folderAvailable ??= WorkspaceTarget.AvailableFolder;
        foreach (var item in workspace.ProjectItems)
        {
            bool available;
            string title = item.Label;
            if (item.Kind == WorkspaceTarget.Web)
            {
                string? profile = item.ChromeKey == null ? null : chrome.GetValueOrDefault(item.ChromeKey);
                available = item.ChromeKey == null || profile != null;
                title += item.ChromeKey == null ? " · Default browser" : available ?
                    " · Chrome · " + profile : " · Chrome profile unavailable";
            }
            else
            {
                available = folderAvailable(item.Value);
                if (item.Kind == WorkspaceTarget.Terminal) title = "Windows PowerShell";
                if (!available) title += " · Folder unavailable";
            }
            var box = new CheckBox();
            _items.Add((item, box));
            AddChoice(body, box, title, item.Value, available);
        }

        if (workspace.Windows.Length > 0)
        {
            var text = workspace.Windows.Length == 1 ? "Restore 1 window position" :
                $"Restore {workspace.Windows.Length} window positions";
            AddChoice(body, _layout, text, workspace.Reopen ?
                "Reopen missing apps when possible." : "Use existing windows and the items selected above.", true);
        }
        if (workspace.AgentIds.Length > 0)
        {
            int n = workspace.AgentIds.Length;
            body.Children.Add(Hint($"After a successful restore, focus Agent Pulse on {n} linked agent{(n == 1 ? "" : "s")}."));
            if (workspace.OpenThreadId != null)
                AddChoice(body, _conversation, "Open in Codex", conversationName ?? "Conversation unavailable", conversationName != null);
        }
        body.Children.Add(Hint("Undo restore moves windows back. It leaves opened items running."));
        Refresh();
    }

    private void AddChoice(Panel body, CheckBox box, string title, string detail, bool available)
    {
        box.Content = new StackPanel
        {
            Margin = new Thickness(6,0,0,0),
            Children = { Label(title, available ? Theme.Ink : Theme.Warning, 14, true), Label(detail, Theme.Muted, 13) }
        };
        box.IsEnabled = available;
        box.IsChecked = available;
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        box.Cursor = available ? Cursors.Hand : Cursors.Arrow;
        box.Checked += (_, _) => Refresh();
        box.Unchecked += (_, _) => Refresh();
        AutomationProperties.SetName(box, title + ", " + detail);
        var card = new Border
        {
            Background = Theme.Card, BorderBrush = Theme.Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9), Child = box, Padding = new Thickness(12,9,12,9),
            Margin = new Thickness(0,8,0,0)
        };
        box.IsKeyboardFocusedChanged += (_, _) => card.BorderBrush = box.IsKeyboardFocused ? Theme.Accent : Theme.Line;
        body.Children.Add(card);
    }

    private void Refresh()
    {
        int count = Selected.Length;
        int missing = _items.Count(item => !item.Box.IsEnabled);
        _count.Text = $"{count} of {_items.Count} items" + (missing > 0 ? $" · {missing} unavailable" : "");
        _open.Content = WithLayout ? count > 0 ? "Open and restore" : "Restore" : "Open selected";
        _open.IsEnabled = WithLayout || count > 0;
        _conversation.IsEnabled = _open.IsEnabled && _canOpenConversation;
        if (!_open.IsEnabled && _canOpenConversation) _count.Text = "Select a project item or layout first.";
    }

    private static TextBlock Hint(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Theme.Muted,
        Margin = new Thickness(0,8,0,3)
    };

    private static TextBlock Label(string text, Brush color, double size, bool bold = false) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size, Foreground = color,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center
    };
}
