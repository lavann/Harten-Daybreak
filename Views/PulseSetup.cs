using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed class PulseSetup : Window
{
    private const int Limit = 100;
    internal List<string> Selected { get; } = [];
    internal bool Privacy => _privacy.IsChecked == true;

    private static Brush Ink => Theme.Ink;
    private static Brush Accent => Theme.Accent;
    private static Brush Muted => Theme.Muted;
    private static Brush Line => Theme.Line;
    private readonly CheckBox _privacy = new();

    internal PulseSetup(Window? owner, IReadOnlyList<ThreadChoice> choices,
        IReadOnlyList<string> selected, bool privacy)
    {
        Title = "Agent Pulse · Harten Daybreak";
        if (owner?.IsVisible == true) Owner = owner;
        ShowInTaskbar = Owner is null;
        WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Width = Math.Min(590, SystemParameters.WorkArea.Width);
        Height = Math.Min(665, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(450, Width);
        MinHeight = Math.Min(505, Height);
        UseLayoutRounding = true;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        Foreground = Ink;
        Background = Theme.Surface;

        var root = new DockPanel();
        Content = root;
        Place(root, new Border { Height = 5, Background = Accent }, Dock.Top);
        var body = new DockPanel { Margin = new Thickness(22, 15, 22, 18) };
        root.Children.Add(body);

        var header = new StackPanel();
        Place(body, header, Dock.Top);
        header.Children.Add(new TextBlock { Text = "Agent Pulse", FontWeight = FontWeights.SemiBold, FontSize = 23 });
        header.Children.Add(Hint("Daybreak reads the selected local Codex session logs to show activity and short excerpts from agent messages. It saves only thread IDs and the privacy setting for this widget."));

        var search = new TextBox
        {
            Padding = new Thickness(9, 7, 9, 7), BorderThickness = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center, Background = Brushes.Transparent,
            Foreground = Ink, CaretBrush = Ink, SelectionBrush = Accent
        };
        AutomationProperties.SetName(search, "Search threads by name");
        var prompt = Hint("Search threads by name");
        prompt.Margin = new Thickness(12, 0, 0, 0);
        prompt.VerticalAlignment = VerticalAlignment.Center;
        prompt.IsHitTestVisible = false;
        var searchFrame = Frame(new Grid { Children = { search, prompt } });
        searchFrame.Margin = new Thickness(0, 14, 0, 2);
        search.IsKeyboardFocusedChanged += (_, _) => searchFrame.BorderBrush = search.IsKeyboardFocused ? Accent : Line;
        header.Children.Add(searchFrame);

        var tools = new DockPanel { Margin = new Thickness(0, 2, 0, 5) };
        var all = Action("Select all matching", compact: true);
        var clear = Action("Clear", compact: true);
        clear.ToolTip = "Clear every selection, including threads outside this search";
        var count = Hint("");
        count.VerticalAlignment = VerticalAlignment.Center;
        count.Margin = new Thickness(0);
        AutomationProperties.SetLiveSetting(count, AutomationLiveSetting.Polite);
        Place(tools, clear, Dock.Right);
        Place(tools, all, Dock.Right);
        tools.Children.Add(count);
        header.Children.Add(tools);
        var limit = Hint("");
        limit.Margin = new Thickness(0, 0, 0, 8);
        header.Children.Add(limit);

        var footer = new StackPanel { Margin = new Thickness(0, 13, 0, 0) };
        Place(body, footer, Dock.Bottom);
        _privacy.Content = "Private display";
        _privacy.Foreground = Ink;
        _privacy.IsChecked = privacy;
        _privacy.FontWeight = FontWeights.SemiBold;
        _privacy.VerticalContentAlignment = VerticalAlignment.Center;
        footer.Children.Add(_privacy);
        footer.Children.Add(Hint("Show only totals on the widget. Hide thread names and message excerpts."));

        var actions = new DockPanel { Margin = new Thickness(0, 15, 0, 0) };
        var cancel = Action("Cancel");
        cancel.IsCancel = true;
        var save = Action("Save");
        save.Background = Accent;
        save.Foreground = Theme.AccentInk;
        save.IsDefault = true;
        Place(actions, save, Dock.Right);
        Place(actions, cancel, Dock.Right);
        var off = Hint("Save with no threads selected to turn off Agent Pulse.");
        off.Margin = new Thickness(0, 0, 10, 0);
        off.VerticalAlignment = VerticalAlignment.Center;
        actions.Children.Add(off);
        footer.Children.Add(actions);

        var threads = new ThreadList();
        var empty = Hint("");
        empty.Margin = new Thickness(24, 5, 24, 5);
        empty.VerticalAlignment = VerticalAlignment.Center;
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.TextAlignment = TextAlignment.Center;
        empty.IsHitTestVisible = false;
        body.Children.Add(Frame(new Grid { Children = { threads, empty } }));

        // Preserve selections outside the current filter, even if a thread is temporarily unavailable.
        var ids = selected.ToHashSet(StringComparer.Ordinal);
        var available = choices.DistinctBy(choice => choice.Id).ToList();
        var missing = ids.Except(available.Select(choice => choice.Id)).ToArray();
        bool filtering = false;

        void RefreshCount()
        {
            int unavailable = missing.Count(ids.Contains);
            count.Text = unavailable == 0
                ? $"{ids.Count:N0} selected · {threads.Items.Count:N0} shown"
                : $"{ids.Count:N0} selected · {unavailable:N0} unavailable";
            int capacity = Math.Max(0, Limit - ids.Count);
            int unselected = threads.Items.Count - threads.SelectedItems.Count;
            all.IsEnabled = capacity > 0 && unselected > 0;
            all.Content = unselected > capacity && capacity > 0 ? $"Select first {capacity}" : "Select all matching";
            limit.Text = capacity == 0
                ? "100 threads selected. Deselect a thread to add another."
                : "Select up to 100 threads, with the newest matches first.";
            limit.Visibility = threads.Items.Count > Limit || unselected > capacity || capacity == 0
                ? Visibility.Visible : Visibility.Collapsed;
            save.IsEnabled = ids.Count <= Limit;
            clear.IsEnabled = ids.Count > 0;
        }

        void Filter()
        {
            string query = search.Text.Trim();
            prompt.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var matches = available.Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
            filtering = true;
            threads.Replace(matches, ids);
            filtering = false;
            empty.Text = available.Count == 0
                ? "No local Codex threads found. Start a local conversation in Codex, then reopen Agent Pulse."
                : "No threads match this search.";
            empty.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RefreshCount();
        }

        threads.SelectionChanged += (_, e) =>
        {
            if (filtering) return;
            foreach (ThreadChoice item in e.RemovedItems) ids.Remove(item.Id);
            foreach (ThreadChoice item in e.AddedItems)
            {
                if (ids.Count < Limit) ids.Add(item.Id);
                else
                {
                    filtering = true;
                    threads.SelectedItems.Remove(item);
                    filtering = false;
                }
            }
            RefreshCount();
        };
        all.Click += (_, _) =>
        {
            foreach (ThreadChoice thread in threads.Items)
            {
                if (ids.Count >= Limit) break;
                ids.Add(thread.Id);
            }
            Filter();
        };
        clear.Click += (_, _) => { ids.Clear(); threads.UnselectAll(); RefreshCount(); };
        search.TextChanged += (_, _) => Filter();
        save.Click += (_, _) =>
        {
            Selected.AddRange(available.Select(choice => choice.Id).Concat(missing).Where(ids.Contains));
            DialogResult = true;
        };
        Filter();
        Loaded += (_, _) => search.Focus();
    }

    // Native multiple selection supports keyboard toggling and virtualized scrolling.
    // The checkbox reflects the row's selection so the entire row is one click target.
    private sealed class ThreadList : ListBox
    {
        internal ThreadList()
        {
            SelectionMode = SelectionMode.Multiple;
            Foreground = Ink;
            Background = Theme.Card;
            BorderThickness = new Thickness(0);
            Margin = new Thickness(4);
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            CommandBindings.Add(new CommandBinding(ApplicationCommands.SelectAll, (_, e) => e.Handled = true,
                (_, e) => { e.CanExecute = false; e.Handled = true; }));
            ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
            AutomationProperties.SetName(this, "Local Codex threads");
        }

        internal void Replace(List<ThreadChoice> matches, HashSet<string> ids)
        {
            ItemsSource = matches;
            SetSelectedItems(matches.Where(item => ids.Contains(item.Id)));
            if (matches.Count > 0) ScrollIntoView(matches[0]);
        }

        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            var row = (ListBoxItem)element;
            var thread = (ThreadChoice)item;
            row.Padding = new Thickness(0);
            row.Foreground = Ink;
            row.Cursor = Cursors.Hand;
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            row.HorizontalAlignment = HorizontalAlignment.Left;
            row.SetBinding(WidthProperty, new Binding(nameof(ActualWidth))
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ScrollContentPresenter), 1)
            });
            string name = thread.Name.ReplaceLineEndings(" ");
            row.ToolTip = name;
            AutomationProperties.SetName(row, name);
            var check = new CheckBox
            {
                Focusable = false, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 9, 0)
            };
            check.SetBinding(CheckBox.IsCheckedProperty, new Binding(nameof(ListBoxItem.IsSelected))
                { Source = row, Mode = BindingMode.OneWay });
            var content = new DockPanel();
            Place(content, check, Dock.Left);
            if (thread.Updated is { } updated)
                Place(content, new TextBlock
                {
                    Text = updated.ToLocalTime().ToString("g"), FontSize = 12, Foreground = Muted,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0)
                }, Dock.Right);
            content.Children.Add(new TextBlock { Text = name, Foreground = Ink, TextTrimming = TextTrimming.CharacterEllipsis });
            row.Content = new Border { Style = _itemStyle, Padding = new Thickness(8), Child = content };
        }

        // Native ListBox selection colours can make light text unreadable in a dark theme.
        private readonly Style _itemStyle = ItemSurface();

        private static Style ItemSurface()
        {
            var style = new Style(typeof(Border));
            style.Setters.Add(new Setter(Border.BackgroundProperty, Theme.Card));
            style.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(1)));
            style.Setters.Add(new Setter(Border.BorderBrushProperty, Brushes.Transparent));
            foreach (var property in new[] { nameof(IsMouseOver), nameof(ListBoxItem.IsSelected), nameof(IsKeyboardFocused) })
            {
                var trigger = new DataTrigger
                {
                    Binding = new Binding(property)
                    {
                        RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ListBoxItem), 1)
                    },
                    Value = true
                };
                trigger.Setters.Add(new Setter(Border.BackgroundProperty, Theme.Hover));
                if (property == nameof(IsKeyboardFocused))
                    trigger.Setters.Add(new Setter(Border.BorderBrushProperty, Accent));
                style.Triggers.Add(trigger);
            }
            return style;
        }
    }

    private Button Action(string title, bool compact = false) => new()
    {
        Style = TryFindResource("Pill") as Style, Content = title, Foreground = Accent,
        Background = compact ? Brushes.Transparent : Theme.Soft,
        MinWidth = compact ? 0 : 84, FontSize = compact ? 13 : 14,
        Padding = compact ? new Thickness(7, 6, 7, 6) : new Thickness(16, 9, 16, 9),
        Margin = new Thickness(5, 0, 0, 0), Cursor = Cursors.Hand
    };

    private static TextBlock Hint(string text) => new()
    {
        Text = text, Foreground = Muted, TextWrapping = TextWrapping.Wrap, FontSize = 13,
        LineHeight = 18, Margin = new Thickness(0, 4, 0, 0)
    };

    private static Border Frame(UIElement child) => new()
    {
        Child = child, Background = Theme.Card, CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1), BorderBrush = Line
    };

    private static void Place(DockPanel panel, UIElement child, Dock side)
    {
        DockPanel.SetDock(child, side);
        panel.Children.Add(child);
    }
}
