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

internal sealed partial class AttentionDetails
{
    // Filtering lives only in this window. The desktop, reply validation and
    // sidebar always see the full set of outstanding items.
    private AttentionSnapshot _source = AttentionSnapshot.Empty;
    private readonly Dictionary<string, (Button Button, TextBlock Caption)> _tabs = new();
    private string _kind = "All";
    private TextBox? _query;
    private Button? _clearFilters, _showDecisions;
    private TextBlock? _resultCount;
    private DockPanel? _filterInfo;
    internal bool ShowingAll => _kind == "All" && string.IsNullOrEmpty(_query?.Text);

    private static Brush CategoryColour(string kind) => kind switch
    {
        "Decision" => Theme.Warning,
        "Error" => Theme.Danger,
        "Review" => Theme.Positive,
        _ => Theme.Ink
    };

    private void AddFilters(DockPanel root)
    {
        var counters = new UniformGrid
        {
            Columns = _privacy ? 3 : 4, Rows = 1, Margin = new Thickness(18, 0, 18, 10)
        };
        foreach (var (kind, title) in new[] { ("All", "All"), ("Decision", "Decisions"),
            ("Error", "Errors"), ("Review", _privacy ? "Ready to review" : "To review") })
        {
            if (_privacy && kind == "All") continue;
            var count = Label("–", CategoryColour(kind), 22, true);
            var caption = Label(title, Theme.Muted, 13, true);
            count.TextAlignment = caption.TextAlignment = TextAlignment.Center;
            _counts.Add(kind, count);
            var stack = new StackPanel { Children = { count, caption } };
            if (_privacy) { counters.Children.Add(stack); continue; }

            var tab = new Button
            {
                Style = TryFindResource("Flat") as Style, Content = stack, Tag = kind,
                Padding = new Thickness(2, 6, 2, 7), Margin = new Thickness(4, 0, 4, 0),
                BorderThickness = new Thickness(1), VerticalContentAlignment = VerticalAlignment.Center
            };
            tab.Click += (_, _) => SelectKind(kind);
            _tabs.Add(kind, (tab, caption));
            counters.Children.Add(tab);
        }
        Place(root, counters, Dock.Top);
        if (_privacy) return;

        var bar = new DockPanel { Margin = new Thickness(22, 0, 22, 12) };
        _clearFilters = ActionButton("Clear filters", compact: true);
        _clearFilters.Margin = new Thickness(8, 0, 0, 0);
        _clearFilters.ToolTip = "Show every item (Esc)";
        _clearFilters.Visibility = Visibility.Collapsed;
        _clearFilters.Click += (_, _) => { SelectKind("All", clearQuery: true); _query?.Focus(); };
        Place(bar, _clearFilters, Dock.Right);

        var search = new DockPanel();
        var icon = Label("\uE721", Theme.Muted, 15);
        icon.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        icon.Margin = new Thickness(11, 0, 8, 0);
        Place(search, icon, Dock.Left);
        var box = new TextBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), MaxLength = 160,
            Foreground = Theme.Ink, CaretBrush = Theme.Ink, SelectionBrush = Theme.Accent,
            FontSize = 14, Padding = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center
        };
        _query = box;
        AutomationProperties.SetName(box, "Search agents and updates");
        AutomationProperties.SetAcceleratorKey(box, "Ctrl+F");
        var placeholder = Label("Search agents and updates", Theme.Muted, 14);
        placeholder.TextWrapping = TextWrapping.NoWrap;
        placeholder.TextTrimming = TextTrimming.CharacterEllipsis;
        placeholder.Margin = new Thickness(2, 0, 5, 0);
        placeholder.IsHitTestVisible = false;
        search.Children.Add(new Grid { Children = { box, placeholder } });
        var field = new Border
        {
            Child = search, Height = 38, Background = Theme.Card, BorderBrush = Theme.Line,
            CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1), ToolTip = "Search this list (Ctrl+F)"
        };
        icon.MouseLeftButtonDown += (_, _) => box.Focus();
        box.IsKeyboardFocusedChanged += (_, _) => field.BorderBrush = box.IsKeyboardFocused ? Theme.Accent : Theme.Line;
        box.TextChanged += (_, _) =>
        {
            placeholder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
            ApplyFilter(resetScroll: true);
        };
        bar.Children.Add(field);
        Place(root, bar, Dock.Top);

        _filterInfo = new DockPanel { Margin = new Thickness(22, -4, 22, 8), Visibility = Visibility.Collapsed };
        _showDecisions = ActionButton("", compact: true);
        _showDecisions.Margin = new Thickness(0);
        _showDecisions.Padding = new Thickness(9, 4, 9, 4);
        _showDecisions.Foreground = Theme.Warning;
        _showDecisions.Click += (_, _) =>
        {
            SelectKind("Decision", clearQuery: true);
            _tabs["Decision"].Button.Focus();
        };
        AutomationProperties.SetLiveSetting(_showDecisions, AutomationLiveSetting.Polite);
        Place(_filterInfo, _showDecisions, Dock.Right);
        _resultCount = Label("", Theme.Muted, 13);
        AutomationProperties.SetLiveSetting(_resultCount, AutomationLiveSetting.Polite);
        _filterInfo.Children.Add(_resultCount);
        Place(root, _filterInfo, Dock.Top);
    }

    private void UpdateCounts(AttentionSnapshot source)
    {
        foreach (var (kind, counter) in _counts)
        {
            int count = kind == "All" ? source.Items.Count : source.Items.Count(item => item.Kind == kind);
            counter.Text = count.ToString("N0");
            if (_tabs.TryGetValue(kind, out var tab))
                AutomationProperties.SetName(tab.Button, $"{tab.Caption.Text}, {count} items");
        }
    }

    private void SelectKind(string kind, bool clearQuery = false)
    {
        _kind = kind;
        if (clearQuery && _query is { Text.Length: > 0 }) _query.Clear(); // TextChanged applies both changes.
        else ApplyFilter(resetScroll: true);
    }

    private void ApplyFilter(bool resetScroll)
    {
        if (_closed || _privacy || _query == null) return;
        var result = new AttentionFilter(_kind, _query.Text).Apply(_source, _privacy);
        foreach (var (kind, tab) in _tabs)
        {
            bool selected = kind == _kind;
            tab.Button.Background = selected ? Theme.Accent : Theme.Card;
            tab.Button.BorderBrush = selected ? Theme.Accent : Theme.Line;
            _counts[kind].Foreground = selected ? Theme.AccentInk : CategoryColour(kind);
            tab.Caption.Foreground = selected ? Theme.AccentInk : Theme.Muted;
            AutomationProperties.SetItemStatus(tab.Button, selected ? "Selected" : "");
        }

        bool filtered = _kind != "All" || _query.Text.Length > 0;
        _clearFilters!.Visibility = _filterInfo!.Visibility = filtered ? Visibility.Visible : Visibility.Collapsed;
        _resultCount!.Text = $"{result.Items.Count:N0} of {_source.Items.Count:N0} shown";
        _showDecisions!.Content = result.HiddenDecisions == 1 ? "Show 1 hidden decision" :
            $"Show {result.HiddenDecisions:N0} hidden decisions";
        _showDecisions.Visibility = result.HiddenDecisions > 0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Text = filtered ? "No matching items" :
            _source.Error == null && _source.Unavailable == 0 ? "All clear" : "No other items to show";
        _empty.Visibility = result.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Reconcile(result.Items);
        if (resetScroll) _scroll.ScrollToTop();
    }

    private bool HandleFilterKey(KeyEventArgs e)
    {
        if (_query == null || _privacy || _closed) return false;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _query.Focus();
            _query.SelectAll();
            return true;
        }
        if (e.Key != Key.Escape || (_kind == "All" && _query.Text.Length == 0)) return false;
        SelectKind("All", clearQuery: true);
        _query.Focus();
        return true;
    }

    // A click on the desktop can target a question outside the current filter.
    internal bool RevealBriefingItem(AttentionItem item)
    {
        if (_privacy || _closed || !_source.Items.Contains(item)) return false;
        if (!_visible.Any(row=>row.Item==item)) SelectKind("All",clearQuery:true);
        if (_visible.FirstOrDefault(row=>row.Item==item) is not { } target) return false;
        target.View.UpdateLayout();
        target.View.BringIntoView();
        (target.Answer ?? target.Open ?? target.Review)?.Focus();
        return true;
    }

    internal bool RevealQuestion(AttentionItem item)
    {
        if (_privacy || _closed || !item.CanAnswer || !_source.Items.Contains(item)) return false;
        if (!_visible.Any(row => row.Item == item)) SelectKind("All", clearQuery: true);
        if (_visible.FirstOrDefault(row => row.Item == item) is not { Answer: { } button }) return false;
        button.BringIntoView();
        button.Focus();
        return true;
    }
}
