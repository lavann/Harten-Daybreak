using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Daybreak;

internal sealed record ShellProjectTools(Func<bool> Private, Func<PulseSnapshot> Pulse,
    Func<AttentionSnapshot> Attention, Action<string> Open, Action<string,string?> Files,
    Func<string?> CurrentFolder, Func<DesktopSession[]> Sessions, Func<Guid,Task<string>> Restore,
    Func<Guid?,string> Summary);

internal sealed partial class ShellProjectsWindow : Window
{
    private readonly ShellProjects _projects;
    private readonly ShellProjectTools _tools;
    private readonly ResourceDictionary _menus = new() { Source = new Uri("pack://application:,,,/Views/JumpStyles.xaml") };
    private ShellProject? _draft;
    private bool _closed, _busy;
    private CancellationTokenSource? _scan;
    private ContextMenu? _menu;
    private string? _lastAgents;
    private static readonly WorkProfile[] Profiles=WorkProfile.Defaults;

    internal ShellProjectsWindow(ShellProjects projects, ShellProjectTools tools)
    {
        InitializeComponent();
        _projects=projects;
        _tools=tools;
        var area=SystemParameters.WorkArea;
        Width=Math.Min(Width,area.Width);
        Height=Math.Min(Height,area.Height);
        MinWidth=Math.Min(MinWidth,Width);
        MinHeight=Math.Min(MinHeight,Height);
        Loaded+=(_,_)=>ShowProject();
        IsVisibleChanged+=(_,_)=>{ if(!IsVisible) _scan?.Cancel(); else if(IsLoaded && Overview.IsVisible) ShowProject(); };
        Closed+=(_,_)=>{ _closed=true; _scan?.Cancel(); };
        PreviewKeyDown+=(_,e)=>
        {
            if (e.IsRepeat || _busy || _menu?.IsOpen==true) return;
            if (e.Key==Key.Escape)
            {
                if (_draft!=null || Saved.IsVisible) ShowProject(); else Close();
            }
            else if (e.Key==Key.F5 && Overview.IsVisible) ShowProject();
            else if (e.Key==Key.Enter && Keyboard.Modifiers==ModifierKeys.Control && _draft!=null) ConfirmClick(this,new());
            else return;
            e.Handled=true;
        };
        SizeChanged+=(_,_)=>{ Heading.FontSize=ActualWidth<555?18:24; };
    }

    private void Tell(string text,bool warning=false)
    {
        Status.Text=text;
        Status.ToolTip=text;
        Status.Foreground=warning?Theme.Warning:Theme.Muted;
    }

    private void Page(FrameworkElement page)
    {
        _scan?.Cancel();
        foreach(var pane in new FrameworkElement[]{ Overview,Editor,Saved,Private })
            pane.Visibility=pane==page?Visibility.Visible:Visibility.Collapsed;
        Pick.IsEnabled=New.IsEnabled=page==Overview;
        Other.Visibility=Visibility.Visible;
        Scroll.ScrollToHome();
    }

    private void ClearDraft()
    {
        _draft=null;
        DraftName.Clear(); DraftNote.Clear(); DraftFolders.Clear(); DraftReminders.Clear();
        AgentChoices.Children.Clear();
        SessionPicker.Content=null;
    }

    private void HidePrivate()
    {
        if(_menu!=null) _menu.IsOpen=false;
        Page(Private);
        ClearDraft();
        ActiveName.Text=Summary.Text=Note.Text=AppSummary.Text=FolderStatus.Text=AgentStatus.Text="";
        Reminders.Children.Clear();
        SavedList.Children.Clear();
        Agents.Children.Clear();
        FolderRows.Children.Clear();
        Heading.Text="Project Centre";
        Other.Visibility=Visibility.Collapsed;
        Confirm.Content="Close";
        Tell("Private display");
    }

    private void ShowProject()
    {
        if(_closed) return;
        if (_tools.Private()) { HidePrivate(); return; }
        ClearDraft();
        SavedList.Children.Clear();
        Page(Overview);
        Heading.Text="Project Centre";
        var project=_projects.Current;
        Confirm.Content=project==null?"Close":"Edit project";
        Other.Content=project==null?"Open saved…":"Save to PC…";
        More.Visibility=Restore.Visibility=AgentCard.Visibility=JournalCard.Visibility=FolderCard.Visibility=
            project==null?Visibility.Collapsed:Visibility.Visible;
        ActiveName.Text=project?.Name ?? "Start a shell workspace";
        static string Count(int n,string noun) => $"{n} {noun}" + (n==1?"":"s");
        Summary.Text=project==null?
            "Create a project or open one you saved here. You can use a work profile even without a project." :
            string.Join("   ·   ",Count(project.Journal.Folders.Length,"folder"),Count(project.Agents.Length,"agent"),
                Count(project.Journal.Reminders.Length,"reminder"));
        var profile=_projects.Active;
        ChangeProfile.Content=(profile?.Name??"Default")+"   ▾";
        Cadence.Text=CadenceFor(profile)+(profile?.Id==project?.ProfileId || project==null ? "" : "   ·   Temporary override");
        Restore.Visibility=project?.LayoutId==null?Visibility.Collapsed:Visibility.Visible;
        AppSummary.Text=_tools.Summary(project?.LayoutId);
        Tell("Changes stay in this shell until you save to PC.");
        if (project==null) return;
        Note.Text=string.IsNullOrWhiteSpace(project.Journal.Note)?"Use Edit project to add notes.":project.Journal.Note;
        Reminders.Children.Clear();
        foreach(var text in project.Journal.Reminders)
        {
            var item=ActionButton("✓   "+text,"Mark reminder done · "+text,()=>
            {
                if(_projects.Current!=project) return;
                var remaining=project.Journal.Reminders.ToList();
                remaining.Remove(text);
                var profileId=_projects.Active?.Id;
                _projects.Select(project with {Journal=project.Journal with {Reminders=remaining.ToArray()}});
                if(_projects.Active?.Id!=profileId) _projects.UseProfile(profileId);
                ShowProject();
                Tell("Reminder removed in this session. Save to PC to keep the change.");
            });
            Reminders.Children.Add(item);
        }
        _lastAgents=null;
        RefreshAgents();
        LoadFolders(project);
    }

    private static string CadenceFor(WorkProfile? profile)=>
        $"Meters {profile?.MeterSeconds??1}s   ·   Pulse {profile?.PulseSeconds??5}s   ·   Weather {(profile?.PauseWeather==true?"paused":"normal")}";

    private Button ActionButton(string title,string hint,Action click)
    {
        var button=new Button { Style=(Style)FindResource("Flat"), Padding=new(9,7,9,7), Margin=new(0,5,0,0),
            Background=Theme.Soft, ToolTip=hint, Content=new TextBlock{Text=title,TextTrimming=TextTrimming.CharacterEllipsis} };
        AutomationProperties.SetName(button,hint);
        button.Click+=(_,_)=>{ if(!_closed && !_busy && !_tools.Private()) click(); };
        return button;
    }

    internal void RefreshAgents()
    {
        if(_closed) return;
        if(_tools.Private()) { HidePrivate(); return; }
        if(Private.Visibility==Visibility.Visible) { ShowProject(); return; }
        if(!Overview.IsVisible || _projects.Current is not {} project) return;
        var agents=ProjectActivity.Agents(project.Agents,_tools.Pulse(),_tools.Attention(),false);
        string state=agents.Linked==0?"Choose sources in Agent Pulse and link them in Edit project." :
            $"{agents.Active} active   ·   {agents.Waiting} waiting   ·   {agents.Idle} idle   ·   {agents.Attention} need attention   ·   {agents.Unavailable} unavailable";
        var rows=agents.Rows.OrderByDescending(a=>agents.AttentionIds.Contains(a.Id)).ThenByDescending(a=>a.Updated)
            .Take(12).Select(row=>row.Name+"   ·   "+row.Status).ToArray();
        string stamp=state+string.Join("\n",rows);
        if(_lastAgents==stamp) return;
        AgentStatus.Text=state;
        _lastAgents=stamp;
        Agents.Children.Clear();
        foreach(var text in rows)
            Agents.Children.Add(ActionButton(text,"See Agent Activity · "+text,()=>_tools.Open("activity")));
    }

    private async void LoadFolders(ShellProject project)
    {
        using var job = _scan = new CancellationTokenSource();
        var roots=project.Journal.Folders;
        FolderRows.Children.Clear();
        FolderStatus.Text=roots.Length==0?"Add a local project folder in Edit project.":"Checking local folders…";
        try
        {
            if(roots.Length==0) return;
            var data=await ProjectFolders.ReadAsync(roots,job.Token,allowGit:false);
            if(job.IsCancellationRequested || _closed || _projects.Current!=project || _tools.Private()) return;
            foreach(var root in roots)
            {
                var repo=data.Repositories.FirstOrDefault(r=>r.Folder==root);
                string branch=repo==null?"":"   ·   Git  "+repo.Branch;
                FolderRows.Children.Add(ActionButton(root+branch,root+branch,()=>Reveal(root,null)));
            }
            if(data.Recent.Count>0)
                FolderRows.Children.Add(new TextBlock {Text="Recently modified",Style=(Style)FindResource("Detail"),Margin=new(0,12,0,0)});
            foreach(var row in data.Recent)
            {
                string label=$"{row.Modified.LocalDateTime:g}    {row.RelativePath}";
                FolderRows.Children.Add(ActionButton(label,"Show in Daybreak Files · "+label,()=>Reveal(row.Folder,row)));
            }
            FolderStatus.Text=data.Warning ?? "Select a row to reveal it in Files. Branch names are read locally.";
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) when(SessionLibrary.Expected(ex))
        { if(!job.IsCancellationRequested) FolderStatus.Text="Some locations are unavailable."; }
        finally { if(_scan==job) _scan=null; }
    }

    private async void Reveal(string root,ProjectFile? file)
    {
        var project=_projects.Current;
        if(project==null || !project.Journal.Folders.Contains(root)) return;
        try
        {
            string? path=await Task.Run(()=> file==null ? ProjectFolders.SafeDirectory(root)?root:null :
                ProjectSource.ResolveFile(file,project.Journal.Folders));
            if(_closed || _tools.Private() || _projects.Current!=project) return;
            if(path==null) { Tell("Location unavailable. Refresh the project.",true); return; }
            _tools.Files(file==null?root:Path.GetDirectoryName(path)!,file==null?null:path);
        }
        catch(Exception ex) when(SessionLibrary.Expected(ex)) { Tell("Couldn’t open that location.",true); }
    }

    private void Menu(Button owner,IEnumerable<(string Text,Action Action)> items)
    {
        var menu=_menu=new ContextMenu { Style=(Style)_menus["JumpMenu"], PlacementTarget=owner,
            Placement=PlacementMode.Bottom, MaxHeight=Math.Min(350,SystemParameters.WorkArea.Height*.65) };
        foreach(var (text,callback) in items)
        {
            var option=new MenuItem{Style=(Style)_menus["JumpCommand"],Header=text.Replace("_","__")};
            option.Click+=(_,_)=>{ if(!_closed && !_busy && !_tools.Private()) callback(); };
            menu.Items.Add(option);
        }
        menu.IsOpen=true;
    }

    private void PickClick(object sender,RoutedEventArgs args)
    {
        var options=_projects.Items.Select(p=>(p.Name,(Action)(()=>{_projects.Select(p);ShowProject();}))).ToList();
        options.Add(("Open saved projects…",ShowSaved));
        if(_projects.Current!=null) options.Add(("Leave project",()=>{_projects.Select(null);ShowProject();}));
        Menu(Pick,options);
    }

    private void MoreClick(object sender,RoutedEventArgs args)=>Menu(More,
        [("Remove from session",()=>{_projects.Remove();ShowProject();}),("Open saved projects…",ShowSaved)]);

    private void ProfileMenu(Button owner,Action<WorkProfile?> set)
    {
        var options=new List<(string,Action)>{("Default",()=>set(null))};
        foreach(var profile in Profiles)
            options.Add((profile.Name+"  ·  "+CadenceFor(profile),()=>set(profile)));
        Menu(owner,options);
    }

    private void ChangeProfileClick(object sender,RoutedEventArgs args)=>ProfileMenu(ChangeProfile,profile=>
    {
        _projects.UseProfile(profile?.Id);
        ShowProject();
        Tell("Temporary profile. Edit the project to change its linked profile.");
    });
    private void NewClick(object sender,RoutedEventArgs args)=>Edit(ShellProject.New(""));
    private void RefreshClick(object sender,RoutedEventArgs args)=>ShowProject();
    private void SessionsClick(object sender,RoutedEventArgs args)=>_tools.Open("sessions");
    private void UsageClick(object sender,RoutedEventArgs args)=>_tools.Open("monitor");
    private void PulseClick(object sender,RoutedEventArgs args)=>_tools.Open("pulse");
    private void AttentionClick(object sender,RoutedEventArgs args)=>_tools.Open("attention");

    private void Edit(ShellProject project)
    {
        if(_tools.Private()) return;
        _draft=project;
        Page(Editor);
        Heading.Text=project.Name==""?"New project":"Edit project";
        DraftName.Text=project.Name;
        DraftNote.Text=project.Journal.Note;
        DraftReminders.Text=string.Join(Environment.NewLine,project.Journal.Reminders);
        DraftFolders.Text=string.Join(Environment.NewLine,project.Journal.Folders);
        ProfilePicker.Content=(project.Profile?.Name??"Default")+"   ▾";
        SessionPicker.Content=project.LayoutId!=null?"Linked shell session   ▾":"No session   ▾";
        Confirm.Content="Apply";
        Other.Content="Cancel";
        AgentChoices.Children.Clear();
        var selected=project.Agents.ToHashSet(StringComparer.Ordinal);
        foreach(var agent in _tools.Pulse().Agents.Where(a=>AgentProviders.ValidId(a.Id)).Take(100))
            AgentChoices.Children.Add(new CheckBox { Tag=agent.Id,IsChecked=selected.Contains(agent.Id),
                Content=new TextBlock{ Text=agent.Name,TextTrimming=TextTrimming.CharacterEllipsis},
                Foreground=Theme.Ink,Padding=new(6,2,0,2),VerticalContentAlignment=VerticalAlignment.Center });
        if(project.Agents.Any(id=>!_tools.Pulse().Agents.Any(a=>a.Id==id)))
            AgentChoices.Children.Add(new TextBlock { Style=(Style)FindResource("Detail"),Text="Applying removes unavailable agent links." });
        Tell("Apply to this shell only. Use Save to PC to keep the project.");
        Dispatcher.InvokeAsync(()=>{ if(!_closed && _draft!=null) DraftName.Focus(); });
    }

    private void ProfileClick(object sender,RoutedEventArgs args)=>ProfileMenu(ProfilePicker,profile=>
    {
        if(_draft==null) return;
        _draft=_draft with { ProfileId=profile?.Id };
        ProfilePicker.Content=(profile?.Name??"Default")+"   ▾";
    });

    private void SessionClick(object sender,RoutedEventArgs args)
    {
        try
        {
            var choices=new List<(string,Action)>();
            void Choose(Guid? id,string name)
            {
                if(_draft==null) return;
                _draft=_draft with { LayoutId=id };
                SessionPicker.Content=name+"   ▾";
            }
            choices.Add(("No session",()=>Choose(null,"No session")));
            foreach(var item in _tools.Sessions()) choices.Add((item.Name,()=>Choose(item.Id,item.Name)));
            if(choices.Count==1) Tell("Save a layout in Sessions first.");
            Menu(SessionPicker,choices);
        }
        catch(Exception ex) when(SessionLibrary.Expected(ex)) { Tell("Shell sessions unavailable.",true); }
    }

    private void UseFolderClick(object sender,RoutedEventArgs args)
    {
        if(_tools.CurrentFolder() is not string folder || !ProjectJournal.TryFolder(folder,out var path))
        { Tell("First open a folder below a fixed drive root in Files.",true); return; }
        var rows=Lines(DraftFolders.Text);
        if(rows.Contains(path,StringComparer.OrdinalIgnoreCase)) { Tell("Folder already added."); return; }
        if(rows.Length>=ProjectJournal.FolderLimit) { Tell("Up to eight folders per project.",true); return; }
        DraftFolders.Text=string.Join(Environment.NewLine,rows.Append(path));
    }

    private static string[] Lines(string text)=>text.ReplaceLineEndings("\n").Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);

    private async void ConfirmClick(object sender,RoutedEventArgs args)
    {
        if(_tools.Private()) { Close(); return; }
        if(_draft is { } project)
        {
            try
            {
                var journal=new ProjectJournal(DraftNote.Text,Lines(DraftReminders.Text),Lines(DraftFolders.Text)).Validate();
                var selected=AgentChoices.Children.OfType<CheckBox>().Where(c=>c.IsChecked==true).Select(c=>(string)c.Tag)
                    .Where(id=>_tools.Pulse().Agents.Any(agent=>agent.Id==id)).ToArray();
                var value=(project with { Name=DraftName.Text.Trim(),Journal=journal,Agents=selected }).Checked();
                _busy=true; Scroll.IsEnabled=Confirm.IsEnabled=Other.IsEnabled=false;
                var valid=await Task.Run(()=>journal.Folders.All(f=>project.Journal.Folders.Contains(f,StringComparer.OrdinalIgnoreCase)
                    || ProjectFolders.SafeDirectory(f)));
                if(_closed || _draft!=project || _tools.Private()) return;
                if(!valid) { Tell("Add existing local folders only. Drive roots, links and network locations are unavailable.",true); return; }
                _projects.Select(value);
                ShowProject();
            }
            catch(InvalidDataException ex) { Tell(ex.Message,true); }
            catch(Exception ex) when(SessionLibrary.Expected(ex)) { Tell("Check folder access, the project name and reminder lengths.",true); }
            finally { _busy=false; Scroll.IsEnabled=Confirm.IsEnabled=Other.IsEnabled=true; }
        }
        else if(Saved.IsVisible) ShowProject();
        else if(_projects.Current!=null) Edit(_projects.Current);
        else Close();
    }

    private async void RestoreClick(object sender,RoutedEventArgs args)
    {
        if(_busy || _projects.Current?.LayoutId is not Guid id || _tools.Private()) return;
        try
        {
            var saved=_tools.Sessions().FirstOrDefault(s=>s.Id==id)?.Shell;
            if(saved==null) { Tell("The linked shell session is unavailable.",true); return; }
            string windows=string.Join(", ",saved.Windows.Select(w=>w.Name));
            if(MessageBox.Show(this,$"Restore the linked shell session?\n\n{windows}\n{saved.Files?.Tabs.Length??0} Files tabs"+
                (saved.Look==null?"":" · Applies saved appearance"),"Restore linked session",MessageBoxButton.YesNo,
                MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes || _tools.Private()) return;
            _busy=true;
            IsEnabled=false;
            string result=await _tools.Restore(id);
            if(!_closed && !_tools.Private()) { ShowProject(); Tell(result); }
        }
        catch(Exception ex) when(SessionLibrary.Expected(ex) || ex is OperationCanceledException)
        { Tell("Couldn’t restore the linked session.",true); }
        finally { _busy=false; IsEnabled=true; }
    }

    private void OtherClick(object sender,RoutedEventArgs args)
    {
        if(_draft!=null) { ShowProject(); return; }
        if(_projects.Current is not {} project) { ShowSaved(); return; }
        if(_tools.Private()) return;
        try
        {
            var store=new ShellProjectStore(Profile.Folder);
            string action=store.Items.Any(p=>p.Id==project.Id)?"Replace":"Save";
            if(MessageBox.Show(this,$"{action} “{project.Name}” on this PC?\n\nDaybreak stores project notes, reminders, folder paths and linked IDs in shell-projects.json. This copy survives closing the shell.",
                "Save shell project",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes || _tools.Private()) return;
            store.Save(project);
            Tell("Saved this project to the shell library on this PC.");
        }
        catch(Exception ex) when(SessionLibrary.Expected(ex))
        { Tell("Couldn’t save. Check the project name, access and library on disk.",true); }
    }

    private void ShowSaved()
    {
        if(_tools.Private()) return;
        try
        {
            var store=new ShellProjectStore(Profile.Folder);
            SavedList.Children.Clear();
            foreach(var record in store.Items)
            {
                var row=new DockPanel();
                var forget=ActionButton("Forget","Forget "+record.Name,()=>
                {
                    if(MessageBox.Show(this,"Forget this saved shell project? The linked folders and session will remain.",
                        "Forget project",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                    try { store.Forget(record.Id); ShowSaved(); }
                    catch(Exception ex) when(SessionLibrary.Expected(ex)){ Tell("Saved projects changed or unavailable. Reopen the list.",true); }
                });
                DockPanel.SetDock(forget,Dock.Right);
                row.Children.Add(forget);
                row.Children.Add(ActionButton(record.Name,"Open "+record.Name,()=>
                {
                    var existing=_projects.Items.FirstOrDefault(p=>p.Id==record.Id);
                    if(existing!=null && MessageBox.Show(this,"Replace the in-memory copy with the saved project?",
                        "Reload project",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                    try { _projects.Select(record); ShowProject(); }
                    catch(InvalidDataException ex) { Tell(ex.Message,true); }
                }));
                SavedList.Children.Add(row);
            }
            Page(Saved);
            Heading.Text="Project Centre";
            Other.Visibility=Visibility.Collapsed;
            Confirm.Content="Back";
            Tell(store.Items.Length==0?"No shell projects saved on this PC.":"Only explicitly saved shell projects appear here.");
        }
        catch(Exception ex) when(SessionLibrary.Expected(ex)) { Tell("Saved projects unavailable. The local file is unchanged.",true); }
    }
}
