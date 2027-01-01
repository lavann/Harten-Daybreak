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
    private sealed record ToolRow(string Id,string TitleText,string Glyph,string Description)
        : StartRow(Id,TitleText,Glyph,Description)
    {
        internal override string Name=>"Open "+Title;
    }
    private readonly List<ToolRow> _menuTools = [];
    private readonly Dictionary<string,string> _categoriesByKey = [];
    private StartLibrary _shellGroups=new();
    private string _category="All";
    private string _initialSearch="";
    private AgentSearchSession _chatSession=null!;
    private ResourceDictionary? _startStyles;

    private void InitShellStart()
    {
        _chatSession=new(new(AgentPulse.LocalHome,_replacement ? Profile.Folder : null));
        ShellChats.Connect(_chatSession,ShellQuery,()=>SelectChats(false),null);
        ShellChats.ResultsChanged=()=>
        {
            if (_category!="All") return;
            bool onlyChats=MenuRows.Items.Count==0;
            NoMatches.Visibility=onlyChats && !ShellChats.HasResults?Visibility.Visible:Visibility.Collapsed;
            ShellChats.PositionPreview(false);
            if (onlyChats && ShellChats.HasResults) ShellChats.Hits.SelectedIndex=0;
        };
        MenuRows.Tiles=true;
        MenuRows.Action=(row,part)=>
        {
            if(part==StartPart.Context)ShowToolMenu(row.Key);
            else LaunchShellChoice(row.Key);
        };
        void Add(string key,string title,string hint,string glyph,string group,string shortcut="")
        {
            _categoriesByKey[key]=group;
            _menuTools.Add(new(key,title,glyph,hint){Shortcut=shortcut});
        }
        Add("note","Scratchpad","Temporary notes","\uE70B","Tools","Ctrl+1");
        Add("calc","Calculator","Quick calculations","\uE8EF","Tools","Ctrl+2");
        Add("monitor","Performance","Daybreak and whole PC","\uE9D9","Tools","Ctrl+3");
        Add("files","Daybreak Files","Browse local folders","\uE8B7","Tools","Ctrl+4");
        if(_replacement)Add("system-tools","System tools","Services, processes, settings, security and power","\uE90F","Tools");
        Add("controls","Control Centre","Sound, radios and displays","\uE713","Tools","Ctrl+8");
        Add("tasks","Task Manager","Inspect running processes","\uE950","Tools","Ctrl+9");
        Add("activity","Agent Activity","Sources, timeline and rules","\uE9D2","Agents","Ctrl+0");
        Add("sessions","Sessions","Layouts and tabs","\uE81C","Tools","Ctrl+Shift+S");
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
        StartChoices.Categories(_replacement ? ["All","Apps","Chats","Pinned","Recent","Agents","Tools"] :
            ["All","Chats","Pinned","Recent","Agents","Tools"],
            key=>{ _category=key; FilterShellStart(); ShellQuery.Focus(); });
        ShellQuery.TextChanged+=(_,_)=>FilterShellStart();
        PinsChanged+=()=>{ if (StartPanel.IsVisible) FilterShellStart(); };
    }

    private void ShowToolMenu(string key)
    {
        if (_appButtons.TryGetValue(key,out var app) && app.Dock.Menu() is {} actions)
        {
            MenuRows.ShowMenu(actions);
            return;
        }
        if (!Keys.Contains(key) && !ExtraKeys.Contains(key))return;
        _startStyles??=new() { Source=new Uri("pack://application:,,,/Views/JumpStyles.xaml") };
        var menu=new ContextMenu { Style=(Style)_startStyles["JumpMenu"] };
        var item=new MenuItem { Style=(Style)_startStyles["JumpCommand"] };
        menu.Items.Add(item);
        menu.Opened+=(_,_)=>item.Header=IsPinned(key)?"Unpin from taskbar":"Pin to taskbar";
        item.Click+=(_,_)=>TogglePin(key);
        if(IsPinned(key))PinEditor.Actions(menu,()=>{
            string? name=PinEditor.Ask(this,_shellGroups.GroupOf(key));
            if(name!=null){_shellGroups=(_shellGroups with {Pins=_pinned.ToArray()}).GroupPin(key,name);FilterShellStart();}
        },delta=>{
            var sorted=(_shellGroups with {Pins=_pinned.ToArray()}).ShiftPin(key,delta);
            _pinned.Clear();_pinned.AddRange(sorted.Pins);FilterShellStart();
        });
        MenuRows.ShowMenu(menu);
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
        _category="All";
        ShellQuery.Clear();
        FilterShellStart();
    }

    private void FilterShellStart()
    {
        string query=ShellQuery.Text.Trim();
        MenuArea.Visibility=_category=="Chats"?Visibility.Collapsed:Visibility.Visible;
        QueryHint.Text=_category=="Chats" ? "Search all local Codex conversations…" : "Find tools, apps, files and chats";
        ShellChats.Show(_category,ShellAgentProfile.PulsePrivate);
        QueryHint.Visibility=query.Length==0?Visibility.Visible:Visibility.Collapsed;
        StartChoices.SelectCategory(_category);
        int score(StartRow b)
        {
            string key=b.Key;
            bool ok=_category switch
            {
                "Pinned"=>IsPinned(key),"Recent"=>_recentTools.Contains(key),"All"=>true,
                _=>_categoriesByKey.GetValueOrDefault(key,"Tools")==_category
            };
            if (!ok) return -1;
            if (query.Length==0) return _category=="Recent"?100-_recentTools.IndexOf(key):1;
            if (key=="apps" && _category is "All" or "Apps") return _category=="Apps" ? int.MaxValue : 1;
            string label=(b.Title+" "+_shellGroups.GroupOf(key)).Trim();
            if (label.Equals(query,StringComparison.OrdinalIgnoreCase)) return int.MaxValue;
            return FileMatcher.NameScore(label,query);
        }
        var rows=_menuTools.Concat(_appButtons.Values.Select(a=>a.Start))
            .Select(b=>(Row:b,Score:score(b))).Where(x=>x.Score>0)
            .OrderByDescending(x=>x.Score)
            .ThenBy(x=>_category=="Pinned"?_shellGroups.GroupOf(x.Row.Key):"",StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x=>_category=="Pinned"?_pinned.IndexOf(x.Row.Key):0)
            .Select(x=>_category=="Pinned" && x.Row is ToolRow t && _shellGroups.GroupOf(t.Key) is {Length:>0} g?
                new ToolRow(t.Id,t.TitleText,t.Glyph,g+" · "+t.Description){Shortcut=t.Shortcut}:x.Row).ToArray();
        MenuRows.SetItems(rows,Array.FindIndex(rows,b=>b.Enabled));
        NoMatches.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
        NoMatches.Text=query.Length>0?"No matching tools":_category=="Pinned"?"Right-click a tool in All to pin it here.":"No recent tools in this session.";
        FindInFiles.Visibility=query.Length!=0&&!ShellAgentProfile.PulsePrivate ? Visibility.Visible:Visibility.Collapsed;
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
            (_category=="Chats" || _category=="All" && MenuRows.Items.Count==0 && ShellChats.HasResults))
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
                if(!args.IsRepeat && MenuRows.SelectedItem is {Enabled:true})
                {
                    if(key==Key.Enter)MenuRows.Invoke(MenuRows.Current);
                    else MenuRows.FocusRow(MenuRows.Current);
                }
                else if(!args.IsRepeat && FindInFiles.IsVisible)
                {
                    if(key==Key.Enter)LaunchShellChoice("search");
                    else FindInFiles.Focus();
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
