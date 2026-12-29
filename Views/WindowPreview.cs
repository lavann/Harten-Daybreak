using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

// One non-activating top-level window for the hovered group. Page instead of
// scrolling: the compositor draws into the HWND, outside WPF's clip regions.
internal sealed class WindowPreview : Window
{
    private readonly DesktopTaskbar _bar;
    private readonly Button _anchor;
    private readonly ImageSource? _icon;
    private SwitchGroup _group;
    private readonly TextBlock _name = Text("", Theme.Ink, 15);
    private readonly TextBlock _count = Text("", Theme.Muted, 12);
    private readonly StackPanel _cards = new() { Orientation = Orientation.Horizontal };
    private readonly Button _back = Arrow("\uE76B", "Previous windows"), _next = Arrow("\uE76C", "Next windows");
    private readonly List<(WindowPreviewThumbnail Thumbnail, Border Slot)> _live = [];
    private int _page, _capacity;
    private bool _closed;
    internal event Action<LiveWindow>? Selected;
    internal int LiveCount => _live.Count(item => item.Thumbnail.Live);

    internal WindowPreview(DesktopTaskbar bar, Button anchor, SwitchGroup group)
    {
        _bar = bar;
        _anchor = anchor;
        _group = group;
        _icon = (anchor.Content as Panel)?.Children.OfType<Image>().FirstOrDefault()?.Source;
        Title = "Window previews · Harten Daybreak";
        Owner = bar;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = new FontFamily("Segoe UI");
        Foreground = Theme.Ink;
        Background = Theme.Surface;
        UseLayoutRounding = true;

        var header = new DockPanel { Height = 30, Margin = new Thickness(5, 0, 5, 6) };
        DockPanel.SetDock(_next, Dock.Right);
        DockPanel.SetDock(_back, Dock.Right);
        DockPanel.SetDock(_count, Dock.Right);
        header.Children.Add(_next);
        header.Children.Add(_back);
        _count.Margin = new Thickness(8, 0, 6, 0);
        header.Children.Add(_count);
        if (_icon != null)
            header.Children.Add(new Image { Source = _icon, Width = 19, Height = 19, Margin = new Thickness(0, 0, 8, 0) });
        _name.FontWeight = FontWeights.SemiBold;
        header.Children.Add(_name);
        Content = new Border
        {
            BorderBrush = Theme.Line, BorderThickness = new Thickness(1), Padding = new Thickness(6),
            Child = new StackPanel { Children = { header, _cards } }
        };
        _back.Click += (_, _) => Page(-1);
        _next.Click += (_, _) => Page(1);
        PreviewMouseWheel += (_, e) => { Page(-Math.Sign(e.Delta)); e.Handled = true; };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Dismiss(); }
        };
        // Closing the active HWND can synchronously raise Deactivated before
        // Closed. Mark the preview retired before any nested window messages.
        Closing += (_, _) => _closed = true;
        Deactivated += (_, _) => Dismiss();
        Closed += (_, _) => { _closed = true; ReleaseThumbnails(); };
    }

    internal void Dismiss()
    {
        if (_closed) return;
        _closed = true;
        Close();
    }

    internal bool Open()
    {
        try
        {
            if (!Place(_bar)) return false;
            Show();
            if (_closed || !Place(this)) return false;
            Draw();
            return true;
        }
        catch (InvalidOperationException) { return false; } // Display or anchor disappeared.
    }

    private bool Place(Visual reference)
    {
        if (!_bar.PreviewsEnabled || !_anchor.IsVisible || !_bar.IsVisible || _group.Windows.Count == 0) return false;
        var area = _bar.TrayArea(reference);
        var dpi = VisualTreeHelper.GetDpi(reference);
        double x = _anchor.PointToScreen(new Point(_anchor.ActualWidth / 2, 0)).X / dpi.DpiScaleX;
        double bottom = area.Bottom - 6;
        double room = area.Width - 12;
        if (room < 188 || bottom - area.Top < 120) return false;
        _capacity = Math.Clamp((int)((room - 14) / 216), 1, 4);
        Width = Math.Min(room, Math.Min(_group.Windows.Count, _capacity) * 234 + 14);
        Height = Math.Min(224, bottom - area.Top);
        Left = Math.Clamp(x - Width / 2, area.Left + 6, Math.Max(area.Left + 6, area.Right - 6 - Width));
        Top = _bar.AtTop ? area.Top + 6 : bottom - Height;
        return true;
    }

    private void Page(int direction)
    {
        if (_capacity == 0 || _closed) return;
        int next = Math.Clamp(_page + direction, 0, (_group.Windows.Count - 1) / _capacity);
        if (next == _page) return;
        _page = next;
        Draw();
    }

    internal void Refresh(SwitchGroup group)
    {
        if (_closed) return;
        // The taskbar retires the entire button on a changed HWND or session.
        bool changed = _group.Name != group.Name || !_group.Windows.Zip(group.Windows).All(pair =>
            pair.First.Title == pair.Second.Title && pair.First.Info.State == pair.Second.Info.State);
        _group = group;
        if (changed) { Draw(); return; }
        foreach (var (thumbnail, slot) in _live)
        {
            thumbnail.Refresh();
            if (!thumbnail.Live) slot.Child.Visibility = Visibility.Visible;
        }
    }

    private void Draw()
    {
        ReleaseThumbnails();
        _cards.Children.Clear();
        int total = _group.Windows.Count;
        int first = _page * _capacity, end = Math.Min(total, first + _capacity);
        _name.Text = _group.Name;
        _count.Text = total > _capacity ? $"{first + 1}–{end} / {total}" : total > 1 ? $"{total} windows" : "";
        _back.Visibility = _next.Visibility = total > _capacity ? Visibility.Visible : Visibility.Collapsed;
        _back.IsEnabled = first > 0;
        _next.IsEnabled = end < total;
        double width = (Width - 14) / Math.Min(total, _capacity);
        var slots = new List<(Border Slot, LiveWindow Window)>();
        for (int i = first; i < end; i++)
        {
            var window = _group.Windows[i];
            var fallback = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            if (_icon != null) fallback.Children.Add(new Image { Width = 28, Height = 28, Source = _icon });
            var status = Text(window.Info.State == "Minimized" ? "Minimised" : "Preview unavailable", Theme.Muted, 12);
            status.TextAlignment = TextAlignment.Center;
            status.Margin = new Thickness(0, 5, 0, 0);
            fallback.Children.Add(status);
            var slot = new Border { Background = Theme.Soft, CornerRadius = new CornerRadius(6), Child = fallback };
            var title = Text(window.Title, Theme.Ink, 13);
            title.Height = 29;
            title.Margin = new Thickness(3, 3, 3, 0);
            DockPanel.SetDock(title, Dock.Bottom);
            var button = new Button
            {
                Style = (Style)FindResource("Flat"), Background = Theme.Card,
                Content = new DockPanel { Children = { title, slot } }, Padding = new Thickness(6),
                Width = width - 6, Height = Height - 56, Margin = new Thickness(3), ToolTip = window.Title
            };
            AutomationProperties.SetName(button, "Switch to " + window.Title);
            button.Click += (_, _) =>
            {
                if (!_closed && button.IsVisible && _bar.PreviewsEnabled) Selected?.Invoke(window);
            };
            _cards.Children.Add(button);
            slots.Add((slot, window));
        }
        UpdateLayout();
        foreach (var (slot, window) in slots)
        {
            var thumbnail = WindowPreviewThumbnail.Attach(slot, window, !_bar.PreviewsEnabled);
            if (thumbnail == null) continue;
            slot.Child.Visibility = Visibility.Hidden;
            _live.Add((thumbnail, slot));
        }
    }

    private void ReleaseThumbnails()
    {
        foreach (var (thumbnail, _) in _live) thumbnail.Dispose();
        _live.Clear();
    }

    private static TextBlock Text(string value, Brush brush, int size) => new()
    {
        Text = value, Foreground = brush, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static Button Arrow(string glyph, string name)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.FindResource("Pill"), Content = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            Width = 30, Height = 28, Padding = new Thickness(0), Margin = new Thickness(3, 0, 0, 0),
            ToolTip = name, Foreground = Theme.Accent
        };
        AutomationProperties.SetName(button, name);
        return button;
    }
}
