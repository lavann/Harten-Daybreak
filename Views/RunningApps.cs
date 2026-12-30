using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Daybreak;

// A fixed window picker stays reachable even when there is only room for
// a few application icons. The centre strip scrolls independently.
internal sealed class RunningApps : DockPanel
{
    private readonly Button _all = Flat();
    private readonly TextBlock _count = Text("–", 13, Theme.BarInk);
    private readonly StackPanel _stack = new();
    private readonly Border _thumb = new()
    {
        Width = 2, CornerRadius = new CornerRadius(1), Background = Theme.BarMuted, Opacity = .62,
        IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed
    };
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false, PanningMode = PanningMode.VerticalOnly
    };
    private readonly Dictionary<string, AppButton> _buttons = new(StringComparer.Ordinal);
    private string? _active;
    private const double RowHeight = SidebarLayout.Row;
    internal int GroupCount => _buttons.Count;
    internal event Action? OccupancyChanged;
    internal event Action<SwitchGroup?>? Selected;

    internal RunningApps()
    {
        Width = 54;
        ClipToBounds = true;
        LastChildFill = true;
        var heading = new Grid { Width = 38, Height = 26 };
        heading.Children.Add(new Path
        {
            Stroke = Theme.BarAccent, StrokeThickness = 1.7, StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Data = Geometry.Parse("M2,10 H16 V21 H2 Z M6,7 V5 H20 V16 H19")
        });
        _count.HorizontalAlignment = HorizontalAlignment.Right;
        heading.Children.Add(new Viewbox
        {
            Width = 17, Height = 20, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Right, Child = _count
        });
        _all.Content = heading;
        _all.Height = SidebarLayout.Minimum;
        _all.Background = Theme.BarAlt;
        double gap = (SidebarLayout.Picker - _all.Height) / 2;
        _all.Margin = new Thickness(0, gap, 0, gap);
        _all.Click += (_, _) => Selected?.Invoke(null);
        SetDock(_all, Dock.Top);
        Children.Add(_all);
        _scroll.Content = _stack;
        _scroll.VerticalAlignment = VerticalAlignment.Top;
        _scroll.PreviewMouseWheel += (_, e) =>
        {
            if (_scroll.ScrollableHeight == 0) return;
            _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset - Math.Sign(e.Delta) * RowHeight);
            e.Handled = true;
        };
        AutomationProperties.SetName(_scroll, "Running apps");
        _scroll.ScrollChanged += (_, _) =>
        {
            bool overflow = _scroll.ScrollableHeight > .5 && _scroll.ViewportHeight >= RowHeight;
            _thumb.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
            if (!overflow) return;
            _thumb.Height = Math.Max(12, _scroll.ViewportHeight * _scroll.ViewportHeight / _scroll.ExtentHeight);
            double shift = (_scroll.ViewportHeight - _thumb.Height) * _scroll.VerticalOffset / _scroll.ScrollableHeight;
            _thumb.Margin = new Thickness(0, shift, 0, 0);
        };
        Children.Add(new Grid { Children = { _scroll, _thumb } });
        Update([], _ => null, false, false);
    }

    internal void SetRows(int rows) => _scroll.Height = rows * RowHeight;

    internal void Update(IReadOnlyList<SwitchGroup> groups, Func<LiveWindow, ImageSource?> icon,
        bool right, bool shortcut, bool unavailable = false)
    {
        int previous = GroupCount;
        int total = groups.Sum(group => group.Windows.Count);
        _thumb.HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        _count.Text = unavailable ? "!" : total.ToString();
        string hint = unavailable ? "Switch windows · Check again" :
            $"Switch windows · {total} open window{(total == 1 ? "" : "s")}";
        Describe(_all, shortcut ? hint + " · Ctrl+Alt+W" : hint);
        AutomationProperties.SetAcceleratorKey(_all, shortcut ? "Ctrl+Alt+W" : "");

        var keys = groups.Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        foreach (string key in _buttons.Keys.Where(key => !keys.Contains(key)).ToArray())
        {
            var old = _buttons[key];
            old.Retire();
            _stack.Children.Remove(old.Control);
            _buttons.Remove(key);
        }
        string? active = null;
        AppButton? current = null;
        for (int i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            if (_buttons.TryGetValue(group.Key, out var outdated) && !outdated.SameTargets(group))
            {
                outdated.Retire();
                _stack.Children.Remove(outdated.Control);
                _buttons.Remove(group.Key);
            }
            if (!_buttons.TryGetValue(group.Key, out var button))
            {
                button = new AppButton(g => Selected?.Invoke(g));
                _buttons.Add(group.Key, button);
                _stack.Children.Insert(i, button.Control);
            }
            button.Show(group, icon(group.Windows[0]), right);
            if (group.Active) { active = group.Key; current = button; }
        }
        if (active != _active && !IsMouseOver && !IsKeyboardFocusWithin && current != null)
            current.Control.BringIntoView();
        _active = active;
        if (GroupCount != previous) OccupancyChanged?.Invoke();
    }

    internal sealed class AppButton
    {
        internal Button Control { get; } = Flat();
        private sealed class Vertical
        {
            private readonly Border _marker = new() { Width = 3, CornerRadius = new CornerRadius(2) };
            private readonly Image _icon = new() { Width = 24, Height = 24 };
            private readonly TextBlock _initial = Text("", 17, Theme.BarInk);
            private readonly TextBlock _number = Text("", 10, Theme.Bar);
            private readonly Border _badge;
            internal Grid Content {get;}
            internal Vertical()
            {
                RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);
                _badge = new Border
                {
                    Background = Theme.BarCool, CornerRadius = new CornerRadius(8), Child = _number,
                    Height = 16, MinWidth = 16, Padding = new Thickness(3, 0, 3, 0),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                    BorderThickness = new Thickness(1), BorderBrush = Theme.Bar
                };
                Content = new Grid { Width = 46, Height = 38, Children = { _marker, _icon, _initial, _badge } };
            }

            internal void Show(SwitchGroup group,ImageSource? image,bool right,bool minimized,bool multiple)
            {
                double length = group.Active ? 23 : minimized ? 5 : 9;
                _marker.HorizontalAlignment = right ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                _marker.VerticalAlignment = VerticalAlignment.Stretch;
                _marker.Width = 3;
                _marker.Height = length;
                _marker.Background = group.Active ? Theme.BarAccent : Theme.BarMuted;
                _marker.Opacity = group.Active ? 1 : minimized ? .45 : .75;
                _icon.Source = image;
                _initial.Text = image == null ? System.Globalization.StringInfo.GetNextTextElement(group.Name).ToUpperInvariant() : "";
                _number.Text = group.Windows.Count.ToString();
                _badge.Visibility = multiple ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        private readonly Vertical? _vertical;
        private SwitchGroup? _group;

        internal AppButton(Action<SwitchGroup> select,bool taskbar=false)
        {
            Control.Height = SidebarLayout.Minimum;
            double gap = (RowHeight - Control.Height) / 2;
            Control.Margin = new Thickness(0, gap, 0, gap);
            if(taskbar)Control.Content=new TaskbarTile();
            else
            {
                _vertical=new Vertical();
                Control.Content=_vertical.Content;
            }
            Control.Click += (_, _) =>
            {
                if (_group != null && Control.IsVisible && Control.Parent != null) select(_group);
            };
        }

        internal void Retire()
        {
            _group = null;
            Control.IsEnabled = false;
            Describe(Control, "");
        }

        internal bool SameTargets(SwitchGroup next) => _group != null &&
            _group.Windows.Count == next.Windows.Count &&
            _group.Windows.Zip(next.Windows).All(pair => pair.First.Handle == pair.Second.Handle &&
                pair.First.ProcessId == pair.Second.ProcessId && pair.First.Info.SessionKey == pair.Second.Info.SessionKey);

        internal void Show(SwitchGroup group, ImageSource? image, bool right, bool horizontal = false)
        {
            _group = group;
            bool multiple = group.Windows.Count > 1;
            var first = group.Windows[0];
            bool minimized = group.Windows.All(w => w.Info.State == "Minimized");
            Control.Background = group.Active ? Theme.BarAlt : Brushes.Transparent;
            if(Control.Content is TaskbarTile tile)
                tile.Set(image,System.Globalization.StringInfo.GetNextTextElement(group.Name).ToUpperInvariant(),group.Active,minimized,group.Windows.Count);
            else _vertical!.Show(group,image,right,minimized,multiple);
            string action = multiple ? $"Choose from {group.Windows.Count} windows" :
                minimized ? "Restore window" : group.Active ? (horizontal ? "Minimise window" : "Active window") : "Switch to window";
            string title = !multiple && first.Title != group.Name ? "\n" + first.Title : "";
            Describe(Control, $"{group.Name} · {action}{title}");
        }
    }

    private static Button Flat()
    {
        var button = new Button
        {
            Width = 46, Padding = new Thickness(0), Cursor = Cursors.Hand,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        button.SetResourceReference(StyleProperty, "Flat");
        ToolTipService.SetInitialShowDelay(button, 300);
        return button;
    }

    private static void Describe(Button button, string text)
    {
        if (button.ToolTip as string == text) return;
        button.ToolTip = text.Length == 0 ? null : text;
        AutomationProperties.SetName(button, text);
    }

    private static TextBlock Text(string text, double size, Brush ink) => new()
    {
        Text = text, FontSize = size, Foreground = ink, FontWeight = FontWeights.SemiBold,
        TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
}
