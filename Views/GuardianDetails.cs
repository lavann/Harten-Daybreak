using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed class GuardianDetails : Window
{
    private readonly StackPanel _rows = new();
    private readonly ScrollViewer _scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, PanningMode = PanningMode.VerticalOnly
    };
    private readonly Dictionary<string, Button> _filters = new();
    private readonly TextBlock _notice = Label("Reading this session…", Theme.Muted);
    private IReadOnlyList<GuardianDecision> _decisions = [];

    internal GuardianDetails(Window owner, ThreadChoice choice, Func<GuardianHistory> read)
    {
        Owner = owner;
        Title = "Guardian reviews · Harten Daybreak";
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(670, area.Width);
        Height = Math.Min(726, area.Height);
        MinWidth = Math.Min(464, Width);
        MinHeight = Math.Min(460, Height);
        FontSize = 14;
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        Background = Theme.Surface;
        Foreground = Theme.Ink;

        var root = new DockPanel();
        Content = root;
        var header = new StackPanel { Margin = new Thickness(20, 15, 18, 8) };
        Place(root, new Border { Background = Theme.Accent, Height = 5 }, Dock.Top);
        Place(root, header, Dock.Top);
        header.Children.Add(Label("Guardian reviews", Theme.Ink, 23, true));
        const string prefix = "Guardian review · ";
        var title = Label(choice.Name.StartsWith(prefix, StringComparison.Ordinal) ? choice.Name[prefix.Length..] : choice.Name,
            Theme.Muted, 14);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.TextWrapping = TextWrapping.NoWrap;
        title.ToolTip = choice.Name;
        header.Children.Add(title);
        var tabs = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        header.Children.Add(tabs);
        foreach (string key in new[] { "All", "Allowed", "Blocked", "No decision" })
        {
            var button = new Button
            {
                Style = TryFindResource("Pill") as Style, FontSize = 13, Content = key, IsEnabled = false,
                Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 5, 5)
            };
            AutomationProperties.SetName(button, key);
            button.Click += (_, _) => ShowFilter(key);
            _filters.Add(key, button);
            tabs.Children.Add(button);
        }
        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Polite);
        header.Children.Add(_notice);

        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 12) };
        var close = new Button
        {
            Style = TryFindResource("Pill") as Style, Background = Theme.Accent, Foreground = Theme.AccentInk,
            Content = "Close", IsCancel = true, Margin = new Thickness(14, 0, 0, 0)
        };
        close.Click += (_, _) => Close();
        Place(footer, close, Dock.Right);
        var hint = Label("Read-only · An approval alone doesn’t confirm an action ran.", Theme.Muted);
        hint.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(hint);
        Place(root, footer, Dock.Bottom);
        _rows.Margin = new Thickness(20, 0, 16, 0);
        _scroll.Content = _rows;
        AutomationProperties.SetName(_scroll, "Guardian decisions, newest first");
        root.Children.Add(_scroll);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.PageDown) _scroll.PageDown();
            else if (e.Key == Key.PageUp) _scroll.PageUp();
            else return;
            e.Handled = true;
        };

        Loaded += async (_, _) =>
        {
            var result = await Task.Run(read);
            if (!IsVisible) return;
            _decisions = result.Decisions;
            _notice.Text = result.Notice ?? "";
            if (_notice.Text.Length == 0) _notice.Visibility = Visibility.Collapsed;
            foreach (var (key, button) in _filters)
            {
                int count = _decisions.Count(row => key == "All" || row.Status == key);
                button.Content = $"{key}  {count}";
                button.IsEnabled = count > 0;
            }
            ShowFilter("All");
        };
    }

    private void ShowFilter(string filter)
    {
        foreach (var (key, button) in _filters)
        {
            button.Background = key == filter ? Theme.Accent : Theme.Soft;
            button.Foreground = key == filter ? Theme.AccentInk : Theme.Ink;
            AutomationProperties.SetItemStatus(button, filter == key ? "Selected" : "");
        }
        _rows.Children.Clear();
        foreach (var entry in _decisions)
            if (filter == "All" || entry.Status == filter) _rows.Children.Add(Card(entry));
        if (_decisions.Count == 0 && _notice.Text.Length == 0)
            _rows.Children.Add(Label("No readable review actions were recorded in this session.", Theme.Muted, 15));
        _scroll.ScrollToTop();
    }

    private static Border Card(GuardianDecision row)
    {
        Brush tone = row.Status switch { "Blocked" => Theme.Danger, "Allowed" => Theme.Positive, _ => Theme.Warning };
        var body = new StackPanel();
        var top = new DockPanel();
        Place(top, Label(row.Time?.ToLocalTime().ToString("g") ?? "", Theme.Muted), Dock.Right);
        top.Children.Add(Label(row.Status, tone, 14, true));
        body.Children.Add(top);
        var title = Label(row.Action, Theme.Ink, 17, true);
        title.Margin = new Thickness(0, 4, 0, 0);
        body.Children.Add(title);
        if (row.Detail.Length > 0) body.Children.Add(Label(row.Detail, Theme.Muted, 14));

        var reason = Label(row.Status == "No decision" ? "Review status" : "Guardian’s reason", tone, 13, true);
        reason.Margin = new Thickness(0, 10, 0, 1);
        body.Children.Add(reason);
        string fallback = row.Status == "No decision" ? "No final decision was recorded." : "Codex didn’t record a reason.";
        body.Children.Add(Label(row.Rationale.Length > 0 ? row.Rationale : fallback, Theme.Ink, 14));
        var info = new List<string>();
        if (row.Risk.Length > 0) info.Add($"Risk · {row.Risk}");
        if (row.Authorization.Length > 0) info.Add($"User authorisation · {row.Authorization}");
        if (info.Count > 0)
        {
            var details = Label(string.Join("       ", info), Theme.Muted);
            details.Margin = new Thickness(0, 11, 0, 0);
            body.Children.Add(details);
        }
        return new Border
        {
            Background = Theme.Card, BorderBrush = Theme.Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(15, 12, 15, 13),
            Margin = new Thickness(0, 0, 0, 10), Child = body
        };
    }

    private static TextBlock Label(string text, Brush ink, int size = 13, bool bold = false) => new()
    {
        Text = text, Foreground = ink, TextWrapping = TextWrapping.Wrap, FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
    };

    private static void Place(DockPanel panel, UIElement child, Dock side)
    {
        DockPanel.SetDock(child, side);
        panel.Children.Add(child);
    }
}
