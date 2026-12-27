using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Daybreak;

internal sealed partial class ActivityRulesWindow : Window
{
    private readonly ActivityRules _rules;
    private readonly bool _shell;
    private readonly Dictionary<string,string> _sources = [];
    private ActivityRule _draft = null!;
    private bool _editing;
    internal bool Changed { get; private set; }

    internal ActivityRulesWindow(ActivityRules rules, bool shell, PulseSnapshot snapshot)
    {
        InitializeComponent();
        _rules = rules;
        _shell = shell;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width,area.Width);
        Height = Math.Min(Height,area.Height);
        MinWidth = Math.Min(MinWidth,Width);
        MinHeight = Math.Min(MinHeight,Height);
        foreach (var key in new[] { "*","codex","claude","vscode","local" })
            _sources[key] = ActivityRules.ProviderLabel(key);
        var selected = snapshot.Agents.Where(a => AgentProviders.ValidId(a.Id) && !string.IsNullOrWhiteSpace(a.Name))
            .Take(100).Select(a => new ThreadChoice(a.Id,TurnSample.Clean(a.Name,100),a.Updated));
        foreach (var row in ThreadChoice.ForPicker(selected))
            _sources.TryAdd(row.Id, ActivityRules.ProviderLabel(ActivityRules.Provider(row.Id))+"  ·  "+row.Name);

        Preset("\uEA8F","Needs input","Notify me", "*","Waiting",null);
        Preset("\uE734","Work completed","Bookmark in Activity", "*","Completed","bookmark");
        Preset("\uE783","Error","Suggest Performance", "*","Error","performance");
        Presets.SizeChanged += (_,_) => Presets.Columns = Presets.ActualWidth < 505 ? 1 : 3;
        PreviewKeyDown += (_,e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (e.IsRepeat) return;
            if (_editing) ShowList();
            else Close();
        };
        ShowList();
    }

    private void Preset(string glyph,string title,string sub,string source,string trigger,string? action)
    {
        var button = new Button { Style=(Style)FindResource("Tile"), Margin=new(4,0,4,5),
            Background=Theme.Card, BorderBrush=Theme.Line, Padding=new(13,11,12,12) };
        var group = new StackPanel();
        group.Children.Add(new TextBlock { Text=glyph, FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),
            Foreground=Theme.Accent, FontSize=19, Margin=new(0,0,0,8) });
        group.Children.Add(new TextBlock { Text=title, FontWeight=FontWeights.SemiBold, TextWrapping=TextWrapping.Wrap });
        group.Children.Add(new TextBlock { Text=sub, FontSize=13, Style=(Style)FindResource("Hint"), Margin=new(0,3,0,0) });
        button.Content = group;
        AutomationProperties.SetName(button,"Create rule · " + title + " · " + sub);
        button.Click += (_,_) => Edit(ActivityRule.Create(source,trigger,action));
        Presets.Children.Add(button);
    }

    private void Notice(string text,bool warning = false)
    {
        Status.Text = text;
        Status.Foreground = warning ? Theme.Warning : Theme.Muted;
    }

    private string SourceName(string key) => _sources.GetValueOrDefault(key,
        ActivityRules.ProviderLabel(ActivityRules.Provider(key)) + " · Unselected agent");

    private static string ActionName(string? action) =>
        action is null or "bookmark" ? ActivityRules.ActionLabel(action) : "Suggest “" + ActivityRules.ActionLabel(action) + "”";

    private void ShowList()
    {
        _editing = false;
        TitleText.Text = "Local automation";
        Intro.Text = "Watch new activity from your selected agents. Rules can notify you or bookmark an update. You decide whether to open a suggested tool.";
        Overview.Visibility = Done.Visibility = Pause.Visibility = Visibility.Visible;
        Editor.Visibility = Save.Visibility = Cancel.Visibility = Visibility.Collapsed;
        Count.Text = $"Your rules  ·  {_rules.Rules.Count}";
        Pause.Content = _rules.Paused ? "Resume all" : "Pause all";
        Pause.IsEnabled = _rules.Error == null && (_rules.Paused || _rules.Rules.Count != 0);
        NewRule.IsEnabled = Presets.IsEnabled = _rules.Error == null && _rules.Rules.Count < ActivityRules.Limit;
        List.Children.Clear();
        foreach (var rule in _rules.Rules) List.Children.Add(Card(rule));
        Empty.Visibility = List.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_rules.Error != null)
        {
            EmptyTitle.Text = "Rules unavailable";
            EmptyHint.Text = _rules.Error;
            Notice("Existing settings are untouched.",true);
        }
        else Notice(_rules.Paused ? "All rules paused. Resuming starts with the current activity." :
            (_shell ? "This shell session only" : "Saved on this PC") + "  ·  " + _rules.Rules.Count(r => r.Enabled) + " enabled");
        Scroll.ScrollToHome();
    }

    private Border Card(ActivityRule rule)
    {
        var row = new StackPanel();
        var top = new DockPanel();
        string name = ActivityRules.TriggerLabel(rule.Trigger);
        string source = SourceName(rule.Source);
        string label = name + " · " + source;
        var flag = new TextBlock { Text = !rule.Enabled ? "Off" : _rules.Paused ? "Paused" : "On",
            Foreground = rule.Enabled && !_rules.Paused ? Theme.Positive : Theme.Muted, FontWeight=FontWeights.SemiBold };
        DockPanel.SetDock(flag,Dock.Right);
        top.Children.Add(flag);
        top.Children.Add(new TextBlock { Text=label, TextTrimming=TextTrimming.CharacterEllipsis,
            FontWeight=FontWeights.SemiBold, ToolTip=label, Margin=new(0,0,8,0) });
        row.Children.Add(top);
        row.Children.Add(new TextBlock { Text=ActionName(rule.Action), Margin=new(0,4,0,2), Style=(Style)FindResource("Hint") });
        var actions = new WrapPanel { Margin=new(0,6,0,0) };
        void Add(string text,Action click)
        {
            var item = new Button { Content=text, Style=(Style)FindResource("Pill"), Padding=new(12,5,12,5),
                Margin=new(0,0,7,2), FontSize=13 };
            AutomationProperties.SetName(item,text+" rule · "+label);
            item.Click += (_,_) => click();
            actions.Children.Add(item);
        }
        Add("Edit", () => Edit(rule));
        Add(rule.Enabled ? "Disable" : "Enable", () => Commit(() => _rules.Put(rule with { Enabled = !rule.Enabled })));
        Add("Remove", () =>
        {
            if (MessageBox.Show(this,$"Remove the rule “{name}” for {source}?", "Remove rule",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) == MessageBoxResult.Yes)
                Commit(() => _rules.Remove(rule.Id));
        });
        row.Children.Add(actions);
        return new Border { Style=(Style)FindResource("Surface"), Child=row };
    }

    private void Edit(ActivityRule rule)
    {
        _draft = rule;
        _editing = true;
        TitleText.Text = _rules.Rules.Any(r => r.Id == rule.Id) ? "Edit rule" : "New rule";
        Intro.Text = "Rules start with the next change. Earlier activity stays in the timeline.";
        Overview.Visibility = Done.Visibility = Pause.Visibility = Visibility.Collapsed;
        Editor.Visibility = Save.Visibility = Cancel.Visibility = Visibility.Visible;
        Scroll.ScrollToHome();
        Fields();
        SourcePicker.Focus();
    }

    private void Fields()
    {
        bool questions = _draft.Source is "*" or "codex" || AgentEntry.ConversationUrl(_draft.Source) != null;
        if (!questions && _draft.Trigger == "Question") _draft = _draft with { Trigger="Waiting" };
        Picker(SourcePicker,"Source",SourceName(_draft.Source),_sources,
            key => _draft = _draft with { Source=key });
        var triggers = new[] { "Waiting","Question","Error","Completed","Active","Stale" }
            .Where(t => questions || t != "Question").ToDictionary(t => t,
                t => t == "Question" ? "New question in Codex" : ActivityRules.TriggerLabel(t));
        Picker(TriggerPicker,"Event",triggers[_draft.Trigger],triggers,
            key => _draft = _draft with { Trigger=key });
        var actions = new Dictionary<string,string> { [""] = ActionName(null) };
        foreach (var action in new[] { "bookmark","performance","controls","tasks","daybreak-files" })
            actions[action] = ActionName(action);
        Picker(ActionPicker,"Action", ActionName(_draft.Action), actions,
            key => _draft = _draft with { Action=key == "" ? null : key });
        ActionHint.Text = ActivityRules.Describe(_draft.Action);
        PreviewTitle.Text = "Preview";
        Preview.Text = $"{SourceName(_draft.Source)}  ·  {triggers[_draft.Trigger]}  →  {ActionName(_draft.Action)}";
        bool duplicate = _rules.Rules.Any(r => r.Id != _draft.Id && r.Source == _draft.Source &&
            r.Trigger == _draft.Trigger && r.Action == _draft.Action);
        Save.IsEnabled = !duplicate;
        Notice(duplicate ? "This rule already exists." :
            !_draft.Enabled ? "This rule will stay disabled." :
            _rules.Paused ? "Rules are paused." :
            "Testing uses a sample event.", duplicate);
    }

    private void Picker(Button button,string caption,string selected,Dictionary<string,string> options,Action<string> set)
    {
        var label = new DockPanel();
        var caret = new TextBlock { Text="\uE70D", VerticalAlignment=VerticalAlignment.Center, FontSize=12,
            FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets") };
        DockPanel.SetDock(caret,Dock.Right);
        label.Children.Add(caret);
        label.Children.Add(new TextBlock { Text=selected, TextTrimming=TextTrimming.CharacterEllipsis, Margin=new(0,0,8,0) });
        button.Content = label;
        AutomationProperties.SetName(button,caption+" · "+selected);
        var menu = new ContextMenu { Style=(Style)FindResource("JumpMenu"), PlacementTarget=button,
            Placement=PlacementMode.Bottom, MaxHeight=300 };
        foreach (var (key,text) in options)
        {
            var item = new MenuItem { Style=(Style)FindResource("JumpCommand"),
                Header=new TextBlock { Text=text, TextTrimming=TextTrimming.CharacterEllipsis, ToolTip=text } };
            AutomationProperties.SetName(item,text);
            item.Click += (_,_) => { set(key); Fields(); };
            menu.Items.Add(item);
        }
        button.ContextMenu = menu;
        button.Click -= Choose;
        button.Click += Choose;
    }

    private void Choose(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.ContextMenu.Width = Math.Max(240,button.ActualWidth);
        button.ContextMenu.IsOpen = true;
    }

    private void TestClick(object sender, RoutedEventArgs e)
    {
        // Evaluate a fictional transition separately. Never edit live cursors,
        // dispatch a suggestion, post a notification or bookmark real work.
        var test = new ActivityRules(null);
        test.Put(_draft with { Enabled=true });
        string id = AgentProviders.ValidId(_draft.Source) ? _draft.Source : _draft.Source switch
        {
            "*" or "codex" => "00000000-0000-4000-8000-000000000001",
            _ => _draft.Source+":example"
        };
        DateTimeOffset now = DateTimeOffset.UnixEpoch.AddHours(1);
        AgentEntry sample = new(id,"Example","Idle","",now.AddSeconds(-1));
        test.Evaluate(new([sample],now.AddSeconds(-1),null),false);
        var changed = sample with
        {
            Status = _draft.Trigger switch { "Completed" => "Idle", "Question" => "Active", _ => _draft.Trigger },
            Updated = now,
            Completed = _draft.Trigger == "Completed",
            Questions = _draft.Trigger == "Question" ? [new("sample",now,"Example")] : []
        };
        var result = test.Evaluate(new([changed],now,null),false);
        PreviewTitle.Text = result.Count == 1 ? "Sample matched" : "No match";
        Preview.Text = result.Count == 1 ? $"{result[0].Title}  ·  {result[0].Message}" : "Check the source and event.";
        Notice("Test only. No action taken.");
    }

    private void Commit(Action write)
    {
        try { write(); }
        catch (Exception ex) when (ActivityRules.Expected(ex))
        {
            Notice("Couldn’t save activity-rules.json. Check the file and restart Daybreak.",true);
            return;
        }
        Changed = true;
        ShowList();
    }
    private void NewClick(object sender,RoutedEventArgs e) => Edit(ActivityRule.Create("*","Waiting",null));
    private void SaveClick(object sender,RoutedEventArgs e) => Commit(() => _rules.Put(_draft));
    private void CancelClick(object sender,RoutedEventArgs e) => ShowList();
    private void PauseClick(object sender,RoutedEventArgs e) => Commit(() => _rules.SetPaused(!_rules.Paused));
    private void DoneClick(object sender,RoutedEventArgs e) => Close();
}
