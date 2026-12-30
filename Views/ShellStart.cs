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

internal sealed partial class ShellHome
{
    private readonly List<string> _recentTools = [];
    private readonly List<Button> _menuTools = [];
    private readonly Dictionary<string,Button> _categories = [];
    private readonly Dictionary<string,string> _categoriesByKey = [];
    private string _category="All";
    private string _initialSearch="";
    private AgentSearchSession _chatSession=null!;
    private readonly ResourceDictionary _startStyles=new() { Source=new Uri("pack://application:,,,/Views/JumpStyles.xaml") };

    private void InitShellStart()
    {
        _chatSession=new(new(AgentPulse.LocalHome,_replacement ? Profile.Folder : null));
        ShellChats.Connect(_chatSession,ShellQuery,()=>SelectChats(false),null);
        ShellChats.ResultsChanged=()=>
        {
            if (_category!="All") return;
            bool onlyChats=MenuRows.Children.Count==0 && AppMenuItems.Visibility!=Visibility.Visible;
            NoMatches.Visibility=onlyChats && !ShellChats.HasResults?Visibility.Visible:Visibility.Collapsed;
            ShellChats.PositionPreview(false);
            if (onlyChats && ShellChats.HasResults) ShellChats.Hits.SelectedIndex=0;
        };
        void Add(string key,string title,string hint,string glyph,string group)
        {
            var label=new TextBlock { Text=title,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis };
            var detail=new TextBlock { Text=hint,Style=(Style)FindResource("Muted"),TextTrimming=TextTrimming.CharacterEllipsis };
            var choice=new Button
            {
                Style=(Style)FindResource("MenuTool"), Tag=key,ToolTip=title+" · "+hint,
                Content=new DockPanel { Children={ new TextBlock {Text=glyph,Style=(Style)FindResource("MenuGlyph")},
                    new StackPanel{Children={label,detail}} } }
            };
            AutomationProperties.SetName(choice,"Open "+title);
            _categoriesByKey[key]=group;
            MenuRows.Children.Add(choice);
        }
        if (_replacement) Add("apps","Installed apps","Search Windows apps","\uECAA","Apps");
        Add("search","File search","Names and contents","\uE721","Tools");
        Add("pulse","Agent Pulse","Ctrl+Alt+P","\uE9D9","Agents");
        Add("agent-search","Agent Search","Search local Codex conversations","\uE8BD","Agents");
        Add("briefing","Daily briefing","Progress and blockers","\uE8A1","Agents");
        Add("connections","Agent connections","Events and permissions","\uE774","Agents");
        Add("attention","My Attention","Decisions and reports","\uEA8F","Agents");
        Add("projects","Project Centre","Workspaces and profiles","\uE821","Agents");
        Add("agent-sidebar","Agent sidebar","Show or hide","\uE8A0","Agents");
        Add("notes","Notes","Shell notebook","\uE70B","Tools");
        Add("reminders","Reminders","Your task list","\uE9D5","Tools");
        Add("calendar","Calendar","Dates and tasks","\uE787","Tools");
        Add("weather","Weather","Optional forecast","\uE706","Tools");
        Add("switcher","Switch windows","Ctrl+Shift+Tab","\uE8A7","Tools");
        Add("keyboard","On-screen keyboard","Type into tools","\uE765","Tools");
        Add("personalise","Personalise","Desktop and widgets","\uE790","Tools");
        Add("gallery","Widget gallery","Clocks and cards","\uE80A","Tools");
        Add("settings","Shell settings","Theme and shortcuts","\uE713","Tools");
        _categoriesByKey["activity"]="Agents";
        _categoriesByKey["sessions"]="Tools";
        foreach (Button b in MenuRows.Children)
        {
            _menuTools.Add(b);
            b.Margin=new Thickness(2);
            if (b.Tag is string key && (Keys.Contains(key)||ExtraKeys.Contains(key))) AttachPin(b,key);
        }
        foreach (string key in _replacement ? new[]{"All","Apps","Chats","Pinned","Recent","Agents","Tools"} :
            new[]{"All","Chats","Pinned","Recent","Agents","Tools"})
        {
            var button=new Button {Content=key,Style=(Style)FindResource("Pill"),FontSize=13,
                Margin=new Thickness(0,0,4,2),Padding=new Thickness(10,6,10,6)};
            _categories[key]=button;
            button.Click+=(_,_)=>{ _category=key; FilterShellStart(); ShellQuery.Focus(); };
            StartChoices.Children.Add(button);
        }
        ShellQuery.TextChanged+=(_,_)=>FilterShellStart();
        PinsChanged+=()=>{ if (StartPanel.IsVisible) FilterShellStart(); };
        MenuScroll.SizeChanged+=(_,_)=>MenuRows.Columns=MenuScroll.ActualWidth<458 ? 1 : 2;
    }

    private void AttachPin(Button button,string key)
    {
        var menu=new ContextMenu { Style=(Style)_startStyles["JumpMenu"] };
        var item=new MenuItem { Style=(Style)_startStyles["JumpCommand"] };
        menu.Items.Add(item);
        menu.Opened+=(_,_)=>item.Header=IsPinned(key)?"Unpin from taskbar":"Pin to taskbar";
        item.Click+=(_,_)=>TogglePin(key);
        button.ContextMenu=menu;
        AutomationProperties.SetHelpText(button,"Right-click or use Shift+F10 to pin or unpin.");
    }

    private void RememberShellTool(string key)
    {
        if (ShellAgentProfile.PulsePrivate) return;
        _recentTools.Remove(key);
        _recentTools.Insert(0,key);
        if (_recentTools.Count>12) _recentTools.RemoveAt(_recentTools.Count-1);
    }

    private void PrepareShellStart()
    {
        StartPanel.Width=Math.Min(574, Math.Max(290,ActualWidth-22));
        foreach(var (key,item) in _appButtons)
            if (item.Start.ContextMenu==null) AttachPin(item.Start,key);
        _category="All";
        ShellQuery.Clear();
        FilterShellStart();
    }

    private void FilterShellStart()
    {
        string query=ShellQuery.Text.Trim();
        MenuScroll.Visibility=_category=="Chats"?Visibility.Collapsed:Visibility.Visible;
        QueryHint.Text=_category=="Chats" ? "Search all local Codex conversations…" : "Find tools, apps, files and chats";
        ShellChats.Show(_category,ShellAgentProfile.PulsePrivate);
        QueryHint.Visibility=query.Length==0?Visibility.Visible:Visibility.Collapsed;
        foreach(var (name,tab) in _categories)
        {
            tab.Background=_category==name?Theme.Accent:Theme.Soft;
            tab.Foreground=_category==name?Theme.AccentInk:Theme.Ink;
            AutomationProperties.SetItemStatus(tab,name==_category?"Selected":"");
        }
        int score(Button b)
        {
            string key=(string)b.Tag;
            bool ok=_category switch
            {
                "Pinned"=>IsPinned(key),"Recent"=>_recentTools.Contains(key),"All"=>true,
                _=>_categoriesByKey.GetValueOrDefault(key,"Tools")==_category
            };
            if (!ok) return -1;
            if (query.Length==0) return _category=="Recent"?100-_recentTools.IndexOf(key):1;
            if (key=="apps" && _category is "All" or "Apps") return _category=="Apps" ? int.MaxValue : 1;
            string label=AutomationProperties.GetName(b);
            if (label.StartsWith("Open ",StringComparison.Ordinal)) label=label[5..];
            if (label.Equals(query,StringComparison.OrdinalIgnoreCase)) return int.MaxValue;
            return FileMatcher.NameScore(label,query);
        }
        var rows=_menuTools.Select(b=>(Button:b,Score:score(b))).Where(x=>x.Score>0)
            .OrderByDescending(x=>x.Score).Select(x=>x.Button).ToArray();
        MenuRows.Children.Clear();
        foreach(var row in rows) MenuRows.Children.Add(row);
        foreach(var item in _appButtons.Values)
            item.Start.Visibility=score(item.Start)>0?Visibility.Visible:Visibility.Collapsed;
        bool anyApp=_appButtons.Values.Any(x=>x.Start.Visibility==Visibility.Visible);
        AppMenuItems.Visibility=anyApp?Visibility.Visible:Visibility.Collapsed;
        NoMatches.Visibility=rows.Length==0&&!anyApp?Visibility.Visible:Visibility.Collapsed;
        NoMatches.Text=query.Length>0?"No matching tools":_category=="Pinned"?"Right-click a tool in All to pin it here.":"No recent tools in this session.";
        FindInFiles.Visibility=query.Length!=0&&!ShellAgentProfile.PulsePrivate ? Visibility.Visible:Visibility.Collapsed;
        MenuScroll.ScrollToTop();
    }

    private void SelectChats(bool clear)
    {
        _category="Chats";
        if (clear) ShellQuery.Clear();
        FilterShellStart();
        ShellQuery.Focus();
    }

    private void LaunchShellChoice(string key)
    {
        if (key=="agent-search") { SelectChats(true); return; }
        if (key=="apps" && ReplacementActive) { OpenInstalled(ShellQuery.Text.Trim()); return; }
        if (key=="search" && _start?.IsOpen==true) _initialSearch=ShellQuery.Text.Trim();
        OpenTool(key);
        if (key=="search" && Tool(key) is ShellSearch search) search.Find(_initialSearch);
        _initialSearch="";
    }

    private bool HandleShellNavigation(Key key,KeyEventArgs args)
    {
        var modifiers=Keyboard.Modifiers;
        if (_start?.IsOpen==true && modifiers==ModifierKeys.None &&
            (_category=="Chats" || _category=="All" && MenuRows.Children.Count==0 &&
                AppMenuItems.Visibility!=Visibility.Visible && ShellChats.HasResults))
        {
            if (ShellChats.Navigate(args)) { args.Handled=true; return true; }
            if (key==Key.F5) { ShellChats.Show(_category,ShellAgentProfile.PulsePrivate,true); args.Handled=true; return true; }
            if (ShellQuery.IsKeyboardFocused && key is Key.Enter or Key.Down) { args.Handled=true; return true; }
        }
        if (_start?.IsOpen==true && ShellQuery.IsKeyboardFocused && modifiers==ModifierKeys.None)
        {
            if (key==Key.Escape && ShellQuery.Text.Length>0) { args.Handled=true; ShellQuery.Clear(); return true; }
            if (key is Key.Enter or Key.Down)
            {
                var target=MenuRows.Children.OfType<Button>().Concat(_appButtons.Values.Select(a=>a.Start)).Append(FindInFiles)
                    .FirstOrDefault(b=>b.Visibility==Visibility.Visible && b.IsEnabled);
                if (target!=null && !args.IsRepeat)
                {
                    if (key==Key.Enter) LaunchShellChoice((string)target.Tag);
                    else { target.BringIntoView(); target.Focus(); }
                }
                args.Handled=true;
                return true;
            }
        }
        string? action = (modifiers,key) switch
        {
            (ModifierKeys.Control | ModifierKeys.Alt, Key.P) => "pulse",
            (ModifierKeys.Control | ModifierKeys.Shift, Key.Tab) when args.OriginalSource is DependencyObject target &&
                Window.GetWindow(target) is not FilesWindow => "switcher",
            (ModifierKeys.Control | ModifierKeys.Shift, Key.F) when args.OriginalSource is DependencyObject source &&
                Window.GetWindow(source) is not FilesWindow => "search",
            (ModifierKeys.Control, Key.OemComma) => "settings",
            _ => null
        };
        if(action==null) return false;
        args.Handled=true;
        if (!args.IsRepeat) LaunchShellChoice(action);
        return true;
    }
}
