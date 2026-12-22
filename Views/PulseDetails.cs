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

internal sealed class PulseDetails : Window
{
    private static readonly Brush Ink = Paint(0x0D202D);
    private static readonly Brush Accent = Paint(0x056D79);
    private static readonly Brush Muted = Paint(0x506975);
    private static readonly Brush Line = Paint(0xD9E5EA);
    private static readonly Brush Alert = Paint(0xA43338);
    private static readonly Dictionary<string, (Brush Color, string Description)> States = new()
    {
        ["Active"] = (Accent, "Recent activity or scheduled pause"),
        ["Waiting"] = (Paint(0x93500B), "Awaiting input"),
        ["Idle"] = (Muted, "Last turn ended · may be unloaded"),
        ["Stale"] = (Paint(0x815518), "Open turn with no recent activity"),
        ["Unknown"] = (Muted, "No recent turn record"),
        ["Error"] = (Alert, "Last turn failed")
    };

    private readonly bool privacy;
    private readonly Dictionary<string, TextBlock> counts = new();
    private readonly TextBlock total = Label("", 14, Muted);
    private readonly TextBlock checkedAt = Label("", 13, Muted);
    private readonly TextBox filter = new() { MaxLength = 180, Padding = new Thickness(10, 7, 10, 7), BorderBrush = Line };
    private readonly StackPanel rows = new();
    private readonly ScrollViewer scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        PanningMode = PanningMode.VerticalOnly
    };
    private PulseSnapshot? current;

    internal PulseDetails(Window? owner, bool privacy, Action configure)
    {
        this.privacy = privacy;
        Title = "Agent Pulse · Harten Daybreak";
        if (owner?.IsVisible == true) Owner = owner;
        ShowInTaskbar = Owner is null;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = Math.Min(privacy ? 552 : 670, SystemParameters.WorkArea.Width);
        Height = Math.Min(privacy ? 240 : 700, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(460, Width);
        MinHeight = Math.Min(privacy ? 240 : 400, Height);
        Background = Paint(0xF4F8FA);
        Foreground = Ink;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        UseLayoutRounding = true;

        var root = new DockPanel();
        Content = root;
        var footer = new DockPanel();
        var close = new Button
        {
            Style = TryFindResource("Pill") as Style, Content = "Close", Background = Accent,
            Foreground = Brushes.White, IsCancel = true, Margin = new Thickness(8, 0, 0, 0)
        };
        var choose = new Button { Style = TryFindResource("Pill") as Style, Content = "Choose threads" };
        choose.Click += (_, _) =>
        {
            Close();
            // Let the modal loop return to the owner before opening settings.
            Dispatcher.BeginInvoke(configure);
        };
        Place(footer, close, Dock.Right);
        Place(footer, choose, Dock.Right);
        footer.Children.Add(checkedAt);
        Place(root, new Border
        {
            Background = Brushes.White, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(22, 13, 22, 13), Child = footer
        }, Dock.Bottom);

        var header = new DockPanel { Margin = new Thickness(22, 16, 22, 12) };
        Place(header, total, Dock.Right);
        header.Children.Add(Label("Agent Pulse", 23, Ink, true));
        Place(root, header, Dock.Top);
        var summary = new UniformGrid { Rows = 1, Margin = new Thickness(14, 0, 14, 14) };
        foreach (var (status, info) in States)
        {
            var amount = Label("–", 22, info.Color, true);
            amount.TextAlignment = TextAlignment.Center;
            counts.Add(status, amount);
            var caption = Label(status, 13, Muted);
            caption.TextAlignment = TextAlignment.Center;
            summary.Children.Add(new StackPanel { Children = { amount, caption } });
        }
        if (privacy)
        {
            summary.VerticalAlignment = VerticalAlignment.Center;
            root.Children.Add(summary);
            return;
        }

        Place(root, summary, Dock.Top);
        var prompt = Label("Filter by thread name", 14, Muted);
        prompt.Margin = new Thickness(13, 0, 0, 0);
        prompt.IsHitTestVisible = false;
        AutomationProperties.SetName(filter, "Filter by thread name");
        filter.TextChanged += (_, _) =>
        {
            prompt.Visibility = filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            RenderRows();
            scroll.ScrollToTop();
        };
        Place(root, new Grid { Margin = new Thickness(22, 0, 22, 14), Children = { filter, prompt } }, Dock.Top);
        scroll.Content = rows;
        root.Children.Add(new Border
        {
            Background = Brushes.White, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0), Child = scroll
        });
        Loaded += (_, _) => filter.Focus();
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
            {
                filter.Focus();
                filter.SelectAll();
            }
            else if (e.Key == Key.PageDown) scroll.PageDown();
            else if (e.Key == Key.PageUp) scroll.PageUp();
            else return;
            e.Handled = true;
        };
    }

    internal void Update(PulseSnapshot snapshot)
    {
        foreach (var (status, text) in counts)
            text.Text = snapshot.Agents.Count(a => a.Status == status).ToString("N0");

        // In private mode never retain the snapshot or render any per-thread data.
        if (privacy)
        {
            total.Text = CountLabel(snapshot.Agents.Count);
            return;
        }

        checkedAt.Text = $"Checked {snapshot.Checked.ToLocalTime():T}";
        if (current != null && current.Error == snapshot.Error && current.Agents.SequenceEqual(snapshot.Agents)) return;
        current = snapshot;
        RenderRows();
    }

    private void RenderRows()
    {
        if (current == null) return;
        string query = filter.Text.Trim();
        var visible = current.Agents
            .Where(a => a.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.Status is "Active" or "Waiting" ? 0 : 1)
            .ToArray();
        total.Text = query.Length == 0 ? CountLabel(visible.Length) : $"{visible.Length:N0} of {CountLabel(current.Agents.Count)}";
        rows.Children.Clear();
        if (!string.IsNullOrWhiteSpace(current.Error))
            rows.Children.Add(Message(current.Error, Alert));
        else if (visible.Length == 0)
            rows.Children.Add(Message(query.Length == 0 ? "Choose threads to see their latest activity." : "No thread names match your search.", Muted));
        foreach (var entry in visible) rows.Children.Add(ThreadRow(entry));
    }

    private static Border ThreadRow(AgentEntry entry)
    {
        var info = States.GetValueOrDefault(entry.Status, States["Unknown"]);
        var header = new DockPanel();
        var timestamp = Label(entry.Updated?.ToLocalTime().ToString("g") ?? "No timestamp", 12, Muted);
        timestamp.Margin = new Thickness(12, 2, 0, 0);
        timestamp.VerticalAlignment = VerticalAlignment.Top;
        Place(header, timestamp, Dock.Right);
        header.Children.Add(Label(entry.Name, 16, Ink, true));
        var status = new DockPanel { Margin = new Thickness(0, 4, 0, 7) };
        Place(status, Label(entry.Status, 13, info.Color, true), Dock.Left);
        var description = Label(info.Description, 13, Muted);
        description.Margin = new Thickness(10, 0, 0, 0);
        status.Children.Add(description);
        var body = new StackPanel { Children = { header, status } };
        if (!string.IsNullOrWhiteSpace(entry.Summary))
        {
            var text = Label(entry.Summary, 14, Ink);
            text.LineHeight = 21;
            body.Children.Add(text);
        }
        return new Border
        {
            Child = body, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 15, 0, 15), Margin = new Thickness(22, 0, 22, 0)
        };
    }

    private static string CountLabel(int count) => count == 1 ? "1 thread" : $"{count:N0} threads";

    private static TextBlock Message(string text, Brush color)
    {
        var block = Label(text, 14, color);
        block.Margin = new Thickness(22, 16, 22, 16);
        return block;
    }

    private static TextBlock Label(string text, double size, Brush color, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = color, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
    };

    private static void Place(DockPanel panel, UIElement element, Dock side)
    {
        DockPanel.SetDock(element, side);
        panel.Children.Add(element);
    }

    private static Brush Paint(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }
}
