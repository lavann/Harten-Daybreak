using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
        IReadOnlyList<string> selected, bool privacy, bool sources = false, bool shell = false)
    {
        Title = shell ? "Agent Pulse · Shell session" : "Agent Pulse · Harten Daybreak";
        if (owner?.IsVisible == true) Owner = owner;
        ShowInTaskbar = Owner is null;
        WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Width = Math.Min(728, SystemParameters.WorkArea.Width);
        Height = Math.Min(700, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(450, Width);
        MinHeight = Math.Min(505, Height);
        UseLayoutRounding = true;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        Foreground = Ink;
        Background = Theme.Surface;

        var root = new DockPanel { Background = Background };
        Content = root;
        Place(root, new Border { Height = 5, Background = Accent }, Dock.Top);
        var body = new DockPanel { Margin = new Thickness(22, 15, 22, 18) };
        root.Children.Add(body);

        var header = new StackPanel();
        Place(body, header, Dock.Top);
        header.Children.Add(new TextBlock { Text = "Agent Pulse", FontWeight = FontWeights.SemiBold, FontSize = 23 });
        var description = Hint("");
        description.MinHeight = 36;
        header.Children.Add(description);
        var tabs = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        header.Children.Add(tabs);

        var search = new TextBox
        {
            Padding = new Thickness(9, 7, 9, 7), BorderThickness = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center, Background = Brushes.Transparent,
            Foreground = Ink, CaretBrush = Ink, SelectionBrush = Accent
        };
        AutomationProperties.SetName(search, "Search agents by name");
        var prompt = Hint("Search agents by name");
        prompt.Margin = new Thickness(12, 0, 0, 0);
        prompt.VerticalAlignment = VerticalAlignment.Center;
        prompt.IsHitTestVisible = false;
        var searchFrame = Frame(new Grid { Children = { search, prompt } });
        var searchRow = new DockPanel { Margin = new Thickness(0, 10, 0, 2) };
        var sortButton = Action("Recent first  ▾");
        sortButton.ToolTip = "Sort the current list";
        sortButton.MinWidth = 128;
        AutomationProperties.SetName(sortButton, "Sort threads");
        Place(searchRow, sortButton, Dock.Right);
        search.IsKeyboardFocusedChanged += (_, _) => searchFrame.BorderBrush = search.IsKeyboardFocused ? Accent : Line;
        searchRow.Children.Add(searchFrame);
        header.Children.Add(searchRow);

        var tools = new DockPanel { Margin = new Thickness(0, 2, 0, 5) };
        var all = Action("Select all matching", compact: true);
        var clear = Action("Clear shown", compact: true);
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
        var privacyHint = Hint("Show only counts in Pulse. Hide agent names, links and messages.");
        _privacy.ToolTip = privacyHint.Text;
        footer.Children.Add(privacyHint);

        var actions = new DockPanel { Margin = new Thickness(0, 15, 0, 0) };
        var cancel = Action("Cancel");
        cancel.IsCancel = true;
        var save = Action(shell ? "Apply" : "Save");
        save.Background = Accent;
        save.Foreground = Theme.AccentInk;
        save.IsDefault = true;
        Place(actions, save, Dock.Right);
        Place(actions, cancel, Dock.Right);
        var off = Hint(shell ? "These choices last for this shell session only." : "Save an empty selection to turn off Pulse.");
        off.Margin = new Thickness(0, 0, 10, 0);
        off.VerticalAlignment = VerticalAlignment.Center;
        actions.Children.Add(off);
        footer.Children.Add(actions);

        var threads = new ThreadList(this);
        var empty = Hint("");
        empty.Margin = new Thickness(24, 5, 24, 5);
        empty.VerticalAlignment = VerticalAlignment.Center;
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.TextAlignment = TextAlignment.Center;
        empty.IsHitTestVisible = false;
        body.Children.Add(Frame(new Grid { Children = { threads, empty } }));

        // Preserve selections outside the current filter, even if a thread is temporarily unavailable.
        var ids = selected.ToHashSet(StringComparer.Ordinal);
        var available = ThreadChoice.ForPicker(choices, suffix: true).ToList();
        var missing = ids.Except(available.Select(choice => choice.Id)).ToArray();
        var view = sources ? ThreadView.Sources : ThreadView.Threads;
        var order = ThreadSort.Recent;
        var filters = new Dictionary<ThreadView, Button>();
        var totals = available.GroupBy(c => c.Kind).ToDictionary(g => g.Key, g => g.Count());
        int sourceCount = available.Count(c => c.Id.Contains(':'));
        int threadsCount = ThreadPicker.Visible(available, ids, ThreadView.Threads, order, "").Count;
        bool filtering = false;
        foreach (var category in Enum.GetValues<ThreadView>())
        {
            var tab = Action(category.ToString(), compact: true);
            tab.Margin = new Thickness(0, 2, 4, 2);
            tab.Padding = new Thickness(9, 8, 9, 8);
            AutomationProperties.SetName(tab, category.ToString());
            tab.Click += (_, _) => { view = category; Filter(); };
            filters.Add(category, tab);
            tabs.Children.Add(tab);
        }
        var sortMenu = new ContextMenu { Background = Theme.Card, Foreground = Ink, PlacementTarget = sortButton,
            Placement = PlacementMode.Bottom };
        foreach (var (key, text) in new[] { (ThreadSort.Recent, "Recent first"), (ThreadSort.Oldest, "Oldest first"), (ThreadSort.Name, "Name A–Z") })
        {
            var item = new MenuItem { Header = text, Tag = key, MinHeight = 34 };
            item.Click += (_, _) => { order = key; sortButton.Content = text + "  ▾"; Filter(); };
            sortMenu.Items.Add(item);
        }
        sortButton.ContextMenu = sortMenu;
        sortMenu.Opened += (_, _) =>
        {
            foreach (MenuItem option in sortMenu.Items) option.IsChecked = (ThreadSort)option.Tag == order;
        };
        sortButton.Click += (_, _) => sortMenu.IsOpen = true;
        bool ClearAll() => view == ThreadView.Selected && string.IsNullOrWhiteSpace(search.Text);

        void RefreshCount()
        {
            int unavailable = missing.Count(ids.Contains);
            foreach (var (key, tab) in filters)
            {
                int total = key switch
                {
                    ThreadView.Selected => ids.Count,
                    ThreadView.Sources => sourceCount,
                    ThreadView.Reviews => totals.GetValueOrDefault(ThreadKind.Guardian),
                    ThreadView.Subagents => totals.GetValueOrDefault(ThreadKind.Subagent),
                    ThreadView.All => available.Count,
                    _ => threadsCount
                };
                tab.Content = body.ActualWidth < 510 ? key.ToString() : $"{key}  {total:N0}";
                tab.ToolTip = $"{key}  {total:N0}";
                tab.Background = key == view ? Theme.Accent : Theme.Soft;
                tab.Foreground = key == view ? Theme.AccentInk : Ink;
                AutomationProperties.SetItemStatus(tab, key == view ? "Selected" : "");
            }
            count.Text = unavailable == 0
                ? $"{ids.Count:N0} selected · {threads.Items.Count:N0} shown"
                : $"{ids.Count:N0} selected · {unavailable:N0} unavailable";
            int capacity = Math.Max(0, Limit - ids.Count);
            int unselected = threads.Items.Count - threads.SelectedItems.Count;
            all.IsEnabled = capacity > 0 && unselected > 0;
            all.Content = unselected > capacity && capacity > 0 ? $"Select first {capacity}" : "Select all shown";
            all.Visibility = view == ThreadView.Selected ? Visibility.Collapsed : Visibility.Visible;
            limit.Text = capacity == 0
                ? "100 agents selected. Deselect one to add another."
                : "Choose up to 100 agents across all tabs.";
            limit.Visibility = threads.Items.Count > Limit || unselected > capacity || capacity == 0
                ? Visibility.Visible : Visibility.Collapsed;
            save.IsEnabled = ids.Count <= Limit;
            clear.Content = ClearAll() ? "Clear all" : "Clear shown";
            clear.IsEnabled = ClearAll() ? ids.Count > 0 : threads.SelectedItems.Count > 0;
        }

        void Filter(bool reset = true)
        {
            string query = search.Text.Trim();
            prompt.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            description.Text = view switch
            {
                ThreadView.Reviews when Privacy => "Private display hides Guardian decisions. Turn it off to inspect the actions and recorded reasons.",
                ThreadView.Reviews => "Click a review to see what Guardian checked and why. Use the checkbox to follow the session in Pulse.",
                ThreadView.Subagents => "Subagents are helpers started by another Codex conversation. Each has its own activity.",
                ThreadView.Selected => "Your choices across all tabs. Deselect a row to stop following it.",
                ThreadView.All => "All conversations, status sources, subagents and Guardian reviews.",
                ThreadView.Sources => "Follow Claude Code sessions, VS Code tasks and debug sessions, or local feeds. VS Code requires the Daybreak Activity extension.",
                _ => Privacy ? "Choose Codex conversations and local feeds." :
                    "Right-click a Codex conversation to export it. For Claude Code and VS Code, open Sources."
            };
            var matches = ThreadPicker.Visible(available, ids, view, order, query);
            filtering = true;
            threads.Replace(matches, ids, reset);
            filtering = false;
            empty.Text = available.Count == 0
                ? "Start a local Codex conversation or add agents.json in Daybreak’s settings folder."
                : query.Length > 0 ? "No matches in this tab. Try All." :
                    view == ThreadView.Selected ? "No selected agents available." : "No entries in this tab.";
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
            if (view == ThreadView.Selected && e.RemovedItems.Count > 0)
                Dispatcher.InvokeAsync(() => { if (view == ThreadView.Selected) Filter(reset: false); });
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
        clear.Click += (_, _) =>
        {
            if (ClearAll()) ids.Clear();
            else foreach (ThreadChoice choice in threads.Items) ids.Remove(choice.Id);
            Filter();
        };
        search.TextChanged += (_, _) => Filter();
        _privacy.Checked += (_, _) => Filter(reset: false);
        _privacy.Unchecked += (_, _) => Filter(reset: false);
        save.Click += (_, _) =>
        {
            Selected.AddRange(ThreadPicker.SaveOrder(selected, available, ids));
            DialogResult = true;
        };
        body.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Height < 540;
            privacyHint.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            _privacy.Content = compact ? "Private display · counts only" : "Private display";
            footer.Margin = new Thickness(0, compact ? 6 : 13, 0, 0);
            actions.Margin = new Thickness(0, compact ? 6 : 15, 0, 0);
            if (e.WidthChanged) RefreshCount();
        };
        Filter();
        Loaded += (_, _) => search.Focus();
    }

    private void Inspect(ThreadChoice choice)
    {
        if (!Privacy && choice.Kind == ThreadKind.Guardian)
            new GuardianDetails(this, choice, () => GuardianReviews.Read(choice)).ShowDialog();
    }

    // Keep native multiple selection for the checkbox and Space key. The
    // separate review button opens a read-only window without changing Pulse.
    private sealed class ThreadList : ListBox
    {
        private readonly PulseSetup _owner;
        internal ThreadList(PulseSetup owner)
        {
            _owner = owner;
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
            AutomationProperties.SetName(this, "Available agents");
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Enter && e.OriginalSource is ListBoxItem { DataContext: ThreadChoice { Kind: ThreadKind.Guardian } choice })
            {
                e.Handled = true;
                if (!e.IsRepeat) _owner.Inspect(choice);
                return;
            }
            base.OnPreviewKeyDown(e);
        }

        internal void Replace(List<ThreadChoice> matches, HashSet<string> ids, bool reset)
        {
            ItemsSource = matches;
            SetSelectedItems(matches.Where(item => ids.Contains(item.Id)));
            if (reset && matches.Count > 0)
                Dispatcher.InvokeAsync(() =>
                {
                    if (ReferenceEquals(ItemsSource, matches)) ScrollIntoView(matches[0]);
                }, System.Windows.Threading.DispatcherPriority.Loaded);
        }

        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            var row = (ListBoxItem)element;
            var thread = (ThreadChoice)item;
            ThreadExportMenu.Attach(row, _owner.Privacy || thread.Kind == ThreadKind.Guardian ? null : thread.Id, thread.Name);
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
            string source = thread.Kind switch
            {
                ThreadKind.Guardian => "Guardian review · automatic action check",
                ThreadKind.Subagent => "Codex subagent",
                _ => thread.Id.Contains(':') ? AgentProviders.Source(thread.Id) + " · Read-only status" : "Codex conversation"
            };
            row.ToolTip = $"{name}\n{source}\n{thread.Id}";
            AutomationProperties.SetHelpText(row, source);
            AutomationProperties.SetName(row, name);
            var check = new CheckBox
            {
                Focusable = false, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 9, 0)
            };
            check.SetBinding(CheckBox.IsCheckedProperty, new Binding(nameof(ListBoxItem.IsSelected))
                { Source = row, Mode = BindingMode.OneWay });
            var line = new DockPanel();
            Place(line, check, Dock.Left);
            var content = new DockPanel();
            if (thread.Kind == ThreadKind.Guardian)
            {
                Place(content, new TextBlock
                {
                    Text = _owner.Privacy ? "Private" : "Inspect ›", FontWeight = FontWeights.SemiBold, Foreground = Accent,
                    Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
                }, Dock.Right);
                var open = new Button
                {
                    Style = TryFindResource("Flat") as Style, Content = content, IsEnabled = !_owner.Privacy,
                    Padding = new Thickness(3, 8, 5, 8), ToolTip = "View actions, decisions and recorded reasons"
                };
                AutomationProperties.SetName(open, $"Inspect {name}");
                open.Click += (_, _) => _owner.Inspect(thread);
                line.Children.Add(open);
            }
            else line.Children.Add(content);
            if (thread.Updated is { } updated)
                Place(content, new TextBlock
                {
                    Text = updated.ToLocalTime().ToString("g"), FontSize = 12, Foreground = Muted,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0)
                }, Dock.Right);
            content.Children.Add(new TextBlock { Text = name, Foreground = Ink, TextTrimming = TextTrimming.CharacterEllipsis });
            row.Content = new Border { Style = _itemStyle, Child = line,
                Padding = thread.Kind == ThreadKind.Guardian ? new Thickness(8, 0, 3, 0) : new Thickness(8) };
        }

        protected override void ClearContainerForItemOverride(DependencyObject element, object item)
        {
            ThreadExportMenu.Attach((ListBoxItem)element,null,"");
            base.ClearContainerForItemOverride(element,item);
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
