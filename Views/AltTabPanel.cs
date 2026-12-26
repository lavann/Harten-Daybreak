using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

// A short-lived, non-activating view. Holding Alt never moves focus away
// from the original app, so cancelling needs no compensating switch.
internal sealed class AltTabPanel : Window
{
    private readonly CycleTarget[] _targets;
    private readonly Func<LiveWindow, ImageSource?> _icon;
    private readonly bool _live;
    private readonly int _capacity;
    private readonly UniformGrid _grid;
    private readonly TextBlock _counter;
    private readonly List<WindowPreviewThumbnail> _thumbnails = [];
    private readonly List<(Border Frame, TextBlock Name)> _cards = [];
    private readonly List<(FrameworkElement Slot, LiveWindow Window)> _slots = [];
    private readonly BitmapImage _logo = new(new Uri("pack://application:,,,/Assets/Daybreak.ico"));
    private int _page = -1;
    internal Action<int>? Chosen { get; set; }
    internal int Selected { get; private set; }
    internal int Count => _targets.Length;
    internal CycleTarget Target => _targets[Selected];

    internal AltTabPanel(CycleTarget[] targets, int selected, bool live, Rect work, Func<LiveWindow, ImageSource?> icon)
    {
        _targets = targets;
        _icon = icon;
        _live = live;
        Title = "Switch windows · Harten Daybreak";
        WindowStyle = WindowStyle.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = ShowActivated = Focusable = false;
        Topmost = UseLayoutRounding = true;
        Background = Theme.Surface;
        Foreground = Theme.Ink;
        FontFamily = new FontFamily("Segoe UI");

        int columns = Math.Clamp((int)((work.Width - 60) / 215), 1, 4);
        if (targets.Length == 4 && columns == 3 && work.Height > 520) columns = 2;
        columns = Math.Min(columns, targets.Length);
        int rows = Math.Min((targets.Length + columns - 1) / columns, work.Height >= 466 ? 2 : 1);
        _capacity = columns * rows;
        Width = Math.Max(1, Math.Min(work.Width - 24, 36 + columns * 256));
        Height = Math.Max(1, Math.Min(work.Height - 24, 96 + rows * (live ? 184 : 132)));
        Left = work.Left + (work.Width - Width) / 2;
        Top = work.Top + (work.Height - Height) / 2;

        var frame = new DockPanel { Margin = new Thickness(15, 13, 15, 12) };
        Content = new Border { Child = frame, Background = Theme.Surface, BorderBrush = Theme.Line, BorderThickness = new Thickness(1) };
        var header = new DockPanel { Margin = new Thickness(6, 0, 6, 9) };
        _counter = Text("", 14, Theme.Accent, true);
        AutomationProperties.SetLiveSetting(_counter, AutomationLiveSetting.Polite);
        DockPanel.SetDock(_counter, Dock.Right);
        header.Children.Add(_counter);
        header.Children.Add(Text("Switch windows", 19, Theme.Ink, true));
        DockPanel.SetDock(header, Dock.Top);
        frame.Children.Add(header);
        var help = Text("Release Alt to switch      Shift+Tab to go back      Esc to cancel", 13, Theme.Muted);
        help.Margin = new Thickness(6, 9, 6, 0);
        DockPanel.SetDock(help, Dock.Bottom);
        frame.Children.Add(help);
        _grid = new UniformGrid { Columns = columns, Rows = rows };
        frame.Children.Add(_grid);
        Closed += (_, _) => ClearThumbnails();
        Loaded += (_, _) => AttachThumbnails();
        Select(selected);
    }

    internal void Select(int index)
    {
        Selected = index;
        var next = index / _capacity;
        if (next != _page)
        {
            _page = next;
            ClearThumbnails();
            _slots.Clear();
            _grid.Children.Clear();
            _cards.Clear();
            for (int i = next * _capacity; i < Math.Min(_targets.Length, (next + 1) * _capacity); i++) AddCard(i);
            if (IsVisible) AttachThumbnails();
        }
        for (int i = 0; i < _cards.Count; i++)
        {
            bool current = i == index % _capacity;
            var (frame, name) = _cards[i];
            frame.BorderBrush = current ? Theme.Accent : Theme.Line;
            frame.Background = current ? Theme.Hover : Theme.Card;
            name.Foreground = current ? Theme.Accent : Theme.Ink;
            AutomationProperties.SetItemStatus(frame, current ? "Selected" : "");
        }
        _counter.Text = $"{index + 1} of {_targets.Length}";
        AutomationProperties.SetName(_counter, $"{Target.App} · {Target.Title} · {_counter.Text}");
    }

    private void AddCard(int index)
    {
        var target = _targets[index];
        var image = target.External == null ? _logo : _icon(target.External);
        var name = Text(target.App, 14, Theme.Ink, true);
        var title = Text(target.Title, 12.5, Theme.Muted);
        title.Margin = new Thickness(0, 3, 0, 0);
        var header = new DockPanel { Margin = new Thickness(2, 7, 2, 1) };
        if (image != null)
        {
            var small = new Image { Source = image, Width = 20, Height = 20, Margin = new Thickness(0, 0, 7, 0) };
            DockPanel.SetDock(small, Dock.Left);
            header.Children.Add(small);
        }
        header.Children.Add(name);
        var caption = new StackPanel { Children = { header, title } };
        var fallback = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        if (image != null) fallback.Children.Add(new Image { Source = image, MaxHeight = 40, MaxWidth = 40 });
        else fallback.Children.Add(Text("▣", 22, Theme.Muted));
        if (target.External?.Info.State == "Minimized") fallback.Children.Add(Text("Minimised", 11.5, Theme.Muted));
        var slot = new Border { Background = Theme.Surface, CornerRadius = new CornerRadius(5), Child = fallback };
        var body = new DockPanel();
        DockPanel.SetDock(caption, Dock.Bottom);
        body.Children.Add(caption);
        body.Children.Add(slot);
        var frame = new Border
        {
            Child = body, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(2),
            Padding = new Thickness(10), Margin = new Thickness(5), Cursor = Cursors.Hand
        };
        AutomationProperties.SetName(frame, $"{target.App} · {target.Title}");
        frame.MouseLeftButtonDown += (_, e) => { e.Handled = true; Chosen?.Invoke(index); };
        _grid.Children.Add(frame);
        _cards.Add((frame, name));
        if (_live && target.External != null) _slots.Add((slot, target.External));
    }

    private void ClearThumbnails()
    {
        foreach (var thumbnail in _thumbnails) thumbnail.Dispose();
        _thumbnails.Clear();
    }

    private void AttachThumbnails()
    {
        UpdateLayout();
        foreach (var (slot, source) in _slots)
            if (WindowPreviewThumbnail.Attach(slot, source, !_live) is { } thumbnail) _thumbnails.Add(thumbnail);
    }

    private static TextBlock Text(string text, double size, Brush colour, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = colour, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
    };
}
