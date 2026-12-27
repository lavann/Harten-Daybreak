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

internal sealed partial class ActivityWindow : Window
{
    private sealed record Offer(long Number, ActivityRuleMatch Match)
    {
        public string Label => ActivityRules.ActionLabel(Match.Action);
    }

    private sealed class Row(ActivityEvent item, bool shell, ActivityTimeline timeline, string? command = null)
    {
        internal ActivityEvent Item => item;
        internal string? Command => command;
        public string Name => item.Name;
        public string Provider => command == null ? item.Source : "Daybreak";
        public string State => command == null ? item.State : "Command";
        public string Detail => item.Detail;
        public string Time => command != null ? "" : item.At.LocalDateTime.ToString(
            item.At.LocalDateTime.Date == DateTime.Today ? "HH:mm:ss" : "dd MMM  HH:mm");
        public string Exact => item.At.LocalDateTime.ToString("f") + (item.Initial ? " · First observation" : "");
        public Brush Colour => State switch
        {
            "Waiting" or "Question" or "Stale" => Theme.Warning, "Error" => Theme.Danger,
            "Active" or "Completed" => Theme.Positive, "Command" => Theme.Accent, _ => Theme.Muted
        };
        public string Star => item.Bookmarked ? "\uE735" : "\uE734";
        public Brush StarColour => item.Bookmarked ? Theme.Accent : Theme.Muted;
        public string SaveTip => item.Bookmarked ? "Remove bookmark" : "Bookmark for this session";
        public Visibility SaveVisible => command == null && item.Number > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string OpenLabel => command == null ? "Open in Codex  ↗" : "Open";
        public Visibility OpenVisible => command != null || (!shell && AgentEntry.ConversationUrl(item.Id) != null)
            ? Visibility.Visible : Visibility.Collapsed;
        public Offer[] Offers => item.Suggestions.Where(m => timeline.CanOffer(item.Number,m))
            .Select(m => new Offer(item.Number,m)).ToArray();
    }

    private readonly ActivityTimeline _timeline;
    private readonly bool _shell;
    private readonly Func<Window,Task> _choose;
    private readonly Action<string> _open;
    private readonly Action _refresh;
    internal Func<string?>? ConnectionStatus { get; init; }
    private readonly Dictionary<string,Button> _filters = new();
    private readonly Dictionary<string,Button> _sources = new();
    private readonly Dictionary<string,TextBlock> _values = new();
    private long _revision = -1;
    private string _view = "Timeline", _provider = "All";
    private bool _closed, _choosing, _editing;
    private bool CommandMode => Query.Text.StartsWith('>');

    internal ActivityWindow(ActivityTimeline timeline, bool shell, Func<Window,Task> choose,
        Action<string> open, Action refresh)
    {
        InitializeComponent();
        _timeline = timeline;
        _shell = shell;
        _choose = choose;
        _open = open;
        _refresh = refresh;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(area.Width,Width);
        Height = Math.Min(area.Height,Height);
        MinWidth = Math.Min(MinWidth,Width);
        MinHeight = Math.Min(MinHeight,Height);
        void Count(string name,string filter,Brush ink)
        {
            var label = new TextBlock { Text=name,Style=(Style)FindResource("Muted") };
            var value = new TextBlock { FontWeight=FontWeights.SemiBold,Foreground=ink,FontSize=23 };
            _values.Add(name,value);
            var button = new Button { Style=(Style)FindResource("Flat"), Background=Theme.Card,
                BorderBrush=Theme.Line, BorderThickness=new(1), Padding=new(12,7,8,8),Margin=new(4,0,4,0),
                Content=new StackPanel { Children={value,label} }, ToolTip="Current selection · "+name };
            Counts.Children.Add(button);
            button.Click += (_,_) => Select(filter);
        }
        Count("Following","Now",Theme.Ink);
        Count("Active","Active",Theme.Positive);
        Count("Needs input","Needs input",Theme.Warning);
        Count("Issues","Issues",Theme.Danger);
        void Add(Panel parent, Dictionary<string,Button> buttons, string text,Action click)
        {
            var b = new Button { Style=(Style)FindResource("Small"), Content=text, Margin=new(4,0,0,3),
                Padding=new(10,6,10,6) };
            b.Click += (_,_) => click();
            parent.Children.Add(b);
            buttons[text]=b;
        }
        foreach (string source in new[] { "All","Codex","Claude Code","VS Code","Local" })
            Add(Sources,_sources,source,() => { _provider = source; Select(_view); });
        foreach (string view in new[] { "Timeline","Now","Active","Needs input","Issues","Completed","Saved","Suggested" })
            Add(Views,_filters,view,() => Select(view));
        Query.TextChanged += (_,_) => Render();
        Query.GotKeyboardFocus += (_,_) => SearchFrame.BorderBrush=Theme.Accent;
        Query.LostKeyboardFocus += (_,_) => SearchFrame.BorderBrush=Theme.Line;
        SizeChanged += (_,_) =>
        {
            ChooseCaption.Text = ActualWidth < 620 ? "Sources" : "Choose sources";
            ChooseCaption.Visibility = ActualWidth < 520 ? Visibility.Collapsed : Visibility.Visible;
            TitleLabel.FontSize = ActualWidth < 580 ? 19 : 24;
            Commands.Content = ActualWidth < 580 ? "Ctrl+K" : "Commands   Ctrl+K";
            AdaptFilters();
        };
        PreviewKeyDown += KeyDownActivity;
        Closed += (_,_) => _closed = true;
        IsVisibleChanged += (_,_) => { if (IsVisible) Update(true); };
        Update(true);
    }

    internal void BringForward()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Update(true);
    }

    internal void Update(bool force = false)
    {
        if (_closed) return;
        var sample = _timeline.Latest;
        if (_timeline.Private && Query.Text.Length > 0) Query.Clear();
        int count = sample.Agents.Count;
        _values["Following"].Text = _timeline.SelectionCount.ToString();
        _values["Active"].Text = sample.Agents.Count(r => r.Status=="Active").ToString();
        _values["Needs input"].Text = sample.Agents.Count(r => r.PendingInput || r.Status=="Waiting" || r.Questions.Count>0).ToString();
        _values["Issues"].Text = sample.Agents.Count(r => r.Status is "Error" or "Stale").ToString();
        Rules.IsEnabled = !_timeline.Private;
        RulesCaption.Text = _timeline.Rules.Paused ? "Rules paused" : "Rules  "+_timeline.EnabledRules;
        var scope = ConnectionStatus?.Invoke() ?? (_shell ? "Shell session" : "This session");
        string checkedAt = sample.Checked == default ? "Choose sources to start" : $"Checked {sample.Checked.LocalDateTime:T}";
        Report(_timeline.Private ? "Private display · Rules paused" : _timeline.Rules.Error ??
            $"{scope}   ·   {checkedAt}" + (sample.Error != null && count > 0 ? "   ·   Source unavailable" : ""));
        if (!force && _revision == _timeline.Revision) return;
        _revision = _timeline.Revision;
        Render();
    }

    private void Report(string text)
    {
        Status.Text = text;
        Status.ToolTip = text;
    }

    private void AdaptFilters()
    {
        bool filters = !_timeline.Private && !CommandMode;
        bool compact = ActualWidth < 665 || ActualHeight < 540;
        bool stats = _timeline.Private || ActualHeight >= 540 && !CommandMode;
        Counts.Visibility = stats ? Visibility.Visible : Visibility.Collapsed;
        SearchFrame.Margin = new Thickness(0,stats ? 0 : 12,0,0);
        Sources.Visibility = Views.Visibility = filters && !compact ? Visibility.Visible : Visibility.Collapsed;
        CompactFilters.Visibility = filters && compact ? Visibility.Visible : Visibility.Collapsed;
        PickSource.Content = (_provider=="All" ? "All sources" : _provider) + "   ▾";
        PickView.Content = _view + "   ▾";
    }

    private void PickSourceClick(object sender,RoutedEventArgs e) => Pick(PickSource,_sources);
    private void PickViewClick(object sender,RoutedEventArgs e) => Pick(PickView,_filters);
    private static void Pick(Button owner, Dictionary<string,Button> buttons)
    {
        var styles = new ResourceDictionary { Source = new Uri("pack://application:,,,/Views/JumpStyles.xaml") };
        var menu = new ContextMenu { Style=(Style)styles["JumpMenu"], PlacementTarget=owner,
            Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (name,button) in buttons)
        {
            var item = new MenuItem { Header=name, Style=(Style)styles["JumpCommand"] };
            item.Click += (_,_) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    internal bool RevealSource(string id)
    {
        if (_closed || _timeline.Private || !_timeline.Latest.Agents.Any(a=>a.Id==id)) return false;
        _provider="All";
        Query.Clear();
        Select("Now");
        var row=Feed.Items.OfType<Row>().FirstOrDefault(r=>r.Item.Id==id);
        if (row==null) return false;
        Feed.SelectedItem=row;
        Feed.ScrollIntoView(row);
        Feed.Focus();
        return true;
    }

    private void Select(string view)
    {
        _view = view;
        if (CommandMode) Query.Clear();
        Render();
        if (Feed.Items.Count > 0) Feed.ScrollIntoView(Feed.Items[0]);
    }

    private IEnumerable<ActivityEvent> Current()
    {
        long key = 0;
        foreach (var row in _timeline.Latest.Agents)
        {
            string state = row.Questions.Count > 0 || row.PendingInput ? "Waiting" : ActivityTimeline.State(row);
            if (_provider != "All" && _provider != AgentProviders.Source(row.Id)) continue;
            if (_view == "Active" && row.Status != "Active" || _view == "Needs input" && state != "Waiting" ||
                _view == "Issues" && row.Status is not ("Stale" or "Error")) continue;
            var item = _timeline.Events.FirstOrDefault(e => e.Id == row.Id && e.State == state && e.At == row.Updated);
            yield return item ?? new ActivityEvent(--key,row.Id, row.Name,state,
                row.Questions.Count>0 ? $"{row.Questions.Count} unanswered · {row.Summary}" : row.Summary,
                row.Updated ?? _timeline.Latest.Checked, true,false,[]);
        }
    }

    private IEnumerable<Row> CommandsFor(string text)
    {
        var commands = new (string Key,string Title,string Hint)[]
        {
            ("choose","Choose sources","Codex, Claude Code, VS Code and local status feeds"),
            ("connections","Agent connections","Live updates and permission requests"),
            ("rules","Local automation rules","Manage notifications, bookmarks and suggested actions"),
            ("saved","Saved activity","Show this session’s bookmarks"),
            ("performance","Performance","CPU, memory and the search index"),
            ("sessions","Sessions","Save or restore windows and local Files tabs"),
            ("daybreak-files","Daybreak Files","Browse local folders"),
            ("controls","Control Centre","Audio mixer, wireless and displays"),
            ("tasks","Task Manager","Inspect running processes")
        };
        foreach (var (key,title,hint) in commands)
            if ((title+" "+hint).Contains(text,StringComparison.OrdinalIgnoreCase))
                yield return new Row(new(0,"",title,"Command",hint,default,false,false,[]),_shell,_timeline,key);
    }

    private void Render()
    {
        if (_closed) return;
        bool privacy = _timeline.Private;
        bool commands = !privacy && CommandMode;
        string query = Query.Text.Trim();
        string? keep = (Feed.SelectedItem as Row)?.Item.Id;
        long? number = (Feed.SelectedItem as Row)?.Item.Number;
        Query.IsEnabled = Commands.IsEnabled = !privacy;
        AdaptFilters();
        Prompt.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Clear.IsEnabled = !privacy && _timeline.Events.Any(e => !e.Bookmarked);
        void Paint(Dictionary<string,Button> items,string choice,Brush active,Brush text)
        {
            foreach(var (label,button) in items)
            {
                bool selected = choice == label;
                button.Background = selected ? active : Brushes.Transparent;
                button.Foreground = selected ? text : Theme.Muted;
                AutomationProperties.SetItemStatus(button,selected ? "Selected" : "");
            }
        }
        Paint(_sources,_provider,Theme.Soft,Theme.Ink);
        Paint(_filters,_view,Theme.Accent,Theme.AccentInk);
        IEnumerable<Row> result;
        if (privacy) result = [];
        else if (commands) result = CommandsFor(query[1..].Trim());
        else
        {
            var events = _view is "Now" or "Active" or "Needs input" or "Issues"
                ? Current().Where(e => (e.Name+" "+e.Source+" "+e.Detail).Contains(query,StringComparison.OrdinalIgnoreCase))
                : _timeline.Filter(_provider,_view,query);
            result = events.Select(e => new Row(e,_shell,_timeline));
        }
        var visible = result.ToArray();
        Feed.ItemsSource = visible;
        if (commands && visible.Length>0) Feed.SelectedIndex=0;
        else if (keep != null) Feed.SelectedItem = visible.FirstOrDefault(r => r.Item.Number==number && r.Item.Id==keep);
        Blank.Visibility = visible.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        (EmptyTitle.Text,EmptyText.Text) = privacy ? ("Private display","Only counts are visible. History and rule suggestions are cleared.") :
            commands ? ("No matching command","Try “Files”, “Performance” or “Rules”.") :
            _timeline.SelectionCount==0 ? ("Connect your first source","Choose sources to follow local Codex conversations, Claude Code sessions, VS Code tasks or a status feed.") :
            _timeline.Latest.Checked==default ? ("Checking activity…","Waiting for the first local reading.") :
            _view=="Saved" ? ("No saved events","Click a star to keep an event here for this session.") :
            _view=="Suggested" ? ("No suggested actions","Rules can suggest a tool. You decide whether to open it.") :
            ("No matching activity","Try another source or filter, or choose more sources.");
    }

    private async void ChooseClick(object sender, RoutedEventArgs e)
    {
        if (_choosing || _editing || _closed) return;
        _choosing = true;
        Choose.IsEnabled = false;
        try
        {
            Report("Finding local sources…");
            await _choose(this);
            if (!_closed) { _provider="All"; Select("Timeline"); Update(true); }
        }
        catch (Exception ex) when (FilesWindow.Expected(ex)) { Report("Couldn’t load the local source list."); }
        finally { _choosing=false; Choose.IsEnabled=true; }
    }

    internal void EditRules()
    {
        if (_editing || _choosing || _closed || _timeline.Private) return;
        _editing = true;
        try
        {
            var dialog = new ActivityRulesWindow(_timeline.Rules,_shell,_timeline.Latest) { Owner=this };
            dialog.ShowDialog();
            if (dialog.Changed)
            {
                _timeline.Rules.Evaluate(_timeline.Latest, _timeline.Private);
                Update(true);
            }
        }
        finally { _editing=false; }
    }

    private void RulesClick(object sender,RoutedEventArgs e) => EditRules();
    private void RefreshClick(object sender,RoutedEventArgs e)
    {
        if (_timeline.SelectionCount==0) { ChooseClick(sender,e); return; }
        _refresh();
    }

    private void SaveClick(object sender,RoutedEventArgs e)
    {
        if (sender is not Button { DataContext:Row row } || _timeline.Private) return;
        if (_timeline.Bookmark(row.Item.Number)) Update(true);
        else Report("Up to 100 bookmarks per session. Remove a bookmark to make room.");
    }

    private void OfferClick(object sender,RoutedEventArgs e)
    {
        if (sender is Button { DataContext:Offer offer } && _timeline.CanOffer(offer.Number,offer.Match))
            _open(offer.Match.Action!);
    }

    private void OpenClick(object sender,RoutedEventArgs e)
    {
        if (sender is Button { DataContext:Row row }) ActivateRow(row);
    }

    private void ActivateRow(Row row)
    {
        if (_closed || _timeline.Private) return;
        if (row.Command != null)
        {
            Query.Clear();
            switch (row.Command)
            {
                case "choose": ChooseClick(this,new()); break;
                case "rules": EditRules(); break;
                case "saved": _provider = "All"; Select("Saved"); break;
                case "tasks" or "performance" or "controls" or "daybreak-files" or "sessions" or "connections": _open(row.Command); break;
            }
            return;
        }
        if (!_shell && AgentEntry.ConversationUrl(row.Item.Id) != null &&
            _timeline.Latest.Agents.Any(a => a.Id == row.Item.Id && a.CanOpen) && !CodexLink.Open(row.Item.Id))
            Report("Couldn’t open this conversation in Codex.");
    }

    private void ClearClick(object sender,RoutedEventArgs e)
    {
        if (MessageBox.Show(this,"Clear all unsaved events for this session? Bookmarks and original conversations stay in place.",
            "Agent Activity", MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _timeline.ClearUnmarked();
        Update(true);
    }

    private void CommandsClick(object sender,RoutedEventArgs e)
    {
        if (_timeline.Private) return;
        Query.Text = ">";
        Query.Focus();
        Query.CaretIndex = 1;
    }

    private void KeyDownActivity(object sender,KeyEventArgs e)
    {
        if (e.Handled || e.IsRepeat) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.K) CommandsClick(this,new());
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F) { Query.Focus(); Query.SelectAll(); }
        else if (Keyboard.Modifiers != ModifierKeys.None) return;
        else if (e.Key == Key.F5) RefreshClick(this,new());
        else if (e.Key == Key.Escape) { if (Query.Text.Length>0) Query.Clear(); else Close(); }
        else if (Query.IsKeyboardFocused && e.Key is Key.Down or Key.Up && Feed.Items.Count > 0)
        {
            Feed.SelectedIndex = Math.Clamp(Feed.SelectedIndex + (e.Key==Key.Down ? 1 : -1),0,Feed.Items.Count-1);
            Feed.ScrollIntoView(Feed.SelectedItem);
        }
        else if (e.Key == Key.Enter && Keyboard.FocusedElement is not Button && Feed.SelectedItem is Row row)
            ActivateRow(row);
        else return;
        e.Handled = true;
    }
}
