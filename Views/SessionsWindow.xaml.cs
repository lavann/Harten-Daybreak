using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Daybreak;

internal sealed partial class SessionsWindow : Window
{
    private readonly SessionLibrary _library;
    private readonly Func<bool,Task<DesktopSession?>> _capture;
    private readonly Func<DesktopSession,bool,Task<string>> _restore;
    private readonly Func<string,Task<string>>? _configure;
    private readonly Action? _changed;
    private readonly Dictionary<string,CheckBox> _apps = new();
    private readonly Dictionary<int,CheckBox> _tabs = new();
    private readonly ResourceDictionary _styles = new() { Source = new Uri("pack://application:,,,/Views/JumpStyles.xaml") };
    private CheckBox? _look;
    private DesktopSession? _current;
    private Workspace[] _projects = [];
    private string? _workspace;
    private bool _editing, _options, _busy, _closed, _replace;
    internal bool Editing => _busy || _editing || _options;
    internal bool Working => _busy;
    internal bool Trial { get; init; }

    internal SessionsWindow(SessionLibrary library, Func<bool,Task<DesktopSession?>> capture,
        Func<DesktopSession,bool,Task<string>> restore, Func<string,Task<string>>? configure=null, Action? changed=null)
    {
        InitializeComponent();
        (_library,_capture,_restore,_configure,_changed)=(library,capture,restore,configure,changed);
        var area=SystemParameters.WorkArea;
        Width=Math.Min(Width,area.Width);
        Height=Math.Min(Height,area.Height);
        MinWidth=Math.Min(Width,MinWidth);
        MinHeight=Math.Min(Height,MinHeight);
        SizeChanged += (_,_) => Emblem.Visibility=ActualWidth<570 ? Visibility.Collapsed : Visibility.Visible;
        Closed += (_,_) => _closed=true;
        Closing += (_,e) => { if (_busy && !Application.Current.Dispatcher.HasShutdownStarted && !library.Shell)
            { e.Cancel=true; Report("Please wait for the current session operation."); } };
        PreviewKeyDown += (_,e) =>
        {
            if (e.Key!=Key.Escape || e.IsRepeat) return;
            e.Handled=true;
            if (!_busy) CancelClick(this,new());
        };
        ShowSelection(library.Book.All().FirstOrDefault());
    }

    internal void BringForward(bool options=false)
    {
        if (WindowState==WindowState.Minimized) WindowState=WindowState.Normal;
        Activate();
        if (_busy || _editing) return;
        if (options && _configure!=null) SignInClick(this,new());
    }

    internal void Reload()
    {
        if (Editing || _closed) return;
        ShowSelection(_library.Book.All().FirstOrDefault(s=>s.Id==_current?.Id) ?? _library.Book.All().FirstOrDefault());
    }

    internal void Report(string message)
    {
        Notice.Text=message; Notice.ToolTip=message;
        Notice.Visibility=string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Setup()
    {
        bool ready=_library.Error==null && !_busy;
        New.IsEnabled=ready && !Editing;
        SignIn.Visibility=_library.Shell ? Visibility.Collapsed : Visibility.Visible;
        SignIn.IsEnabled=!_busy && !_editing && _configure!=null;
        SignIn.Content=_library.Book.Mode switch { "Automatic"=>"Sign-in · Auto", "Review"=>"Sign-in · Review", _=>"Sign-in" };
        Cancel.Content=_editing || _options ? "Back" : "Close";
        Cancel.IsEnabled=Body.IsEnabled=!_busy;
        Overview.Visibility=_options ? Visibility.Collapsed : Visibility.Visible;
        Options.Visibility=_options ? Visibility.Visible : Visibility.Collapsed;
        TitleText.Text=_editing ? "Save session" : _options ? "Sign-in" : _library.Shell ? "Shell sessions" : "Sessions";
        Commit.Content=_options ? "Apply" : _editing ? _replace ? "Replace" : "Save" : "Restore selected";
        int chosen=_apps.Values.Concat(_tabs.Values).Count(b=>b.IsChecked==true && b.IsEnabled);
        bool look=_look?.IsChecked==true;
        Commit.IsEnabled=ready && (_options || _current!=null && (chosen>0 || look));
        All.Content=chosen>0 ? "Clear selection" : "Select all";
        Counter.Text=_busy ? "Working…" : _options ? "This Windows account" : _current==null ?
            "No saved sessions" : $"{chosen} selected" + (look ? "  ·  Appearance" : "");
    }

    private void ShowSelection(DesktopSession? item,bool edit=false,bool replace=false)
    {
        _current=item; _editing=edit; _replace=replace; _options=false;
        _apps.Clear(); _tabs.Clear(); _look=null; Rows.Children.Clear();
        Report(_library.Error??"");
        Scroll.ScrollToHome();
        Editor.Visibility=edit ? Visibility.Visible : Visibility.Collapsed;
        SessionChoice.Visibility=item!=null && !edit ? Visibility.Visible : Visibility.Collapsed;
        Checklist.Visibility=item==null ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility=item==null ? Visibility.Visible : Visibility.Collapsed;
        Reopen.Visibility=_library.Shell || edit ? Visibility.Collapsed : Visibility.Visible;
        EmptyHint.Text=_library.Shell ?
            "Open the tools you need, then choose Save current. Only named sessions are stored. Scratchpad text and other unsaved content stay out of the file." :
            "Arrange your apps and open a few tabs in Daybreak Files. Save current keeps a named session, or choose Sign-in to remember this desktop automatically.";
        if (item==null) { Setup(); return; }
        _workspace=item.WorkspaceId;
        if (!_library.Shell)
        {
            try { _projects=WorkspaceStore.Load(Profile.Folder).Items; }
            catch (Exception ex) when (SessionLibrary.Expected(ex)) { _projects=[]; }
        }
        SavedName.Text=item.Name;
        string? project=_projects.FirstOrDefault(w=>w.Id==_workspace)?.Name;
        int count=item.Tabs?.Tabs.Length ?? 0;
        Meta.Text=$"{item.Saved.LocalDateTime:g}    ·    {item.Count} {(item.Count==1?"window":"windows")}    ·    {count} Files {(count==1?"tab":"tabs")}" +
            (project==null ? "" : "    ·    "+project);
        if (edit)
        {
            SessionName.Text=replace ? item.Name : "";
            LinkSection.Visibility=_library.Shell ? Visibility.Collapsed : Visibility.Visible;
            SaveHint.Text=_library.Shell ? "Saved only when you choose Save. No Scratchpad text, agent history or document contents." :
                "Includes app identities and layout, plus local folder paths. Browser tabs and document contents are managed by each app.";
            Separate.IsChecked=item.Personalise;
            ShowLink();
        }
        CheckTitle.Text=edit ? "Include in this session" : "Restore on this desktop";
        RestoreHint.Text=_library.Shell ?
            "The shell restores built-in tools and local folders. Native trial apps can reopen only on the supervised desktop." :
            "Already open windows are reused. Use Win+Tab to choose a virtual desktop before restoring. Other windows stay open.";
        if (item.Apps!=null)
            foreach (var app in item.Apps.Items)
                _apps[app.Key]=AddRow(app.Name,app.Detail,"\uE7F4",true);
        if (item.Shell!=null)
        {
            foreach (var win in item.Shell.Windows.Where(w=>w.Key!="files"))
            {
                bool available=!win.External || Trial || edit;
                _apps[win.Key]=AddRow(win.Name,available ? win.State : "Available in the VM trial", "\uE7F4", available);
            }
            if (item.Shell.Look!=null)
                _look=AddRow("Shell appearance","Include wallpaper, widget positions, sidebar, custom shortcuts and pins.","\uE790",true,!edit);
        }
        if (item.Tabs is { } files)
            for(int i=0;i<files.Tabs.Length;i++)
            {
                var tab=files.Tabs[i];
                string detail=tab.Left.Folder+(tab.Right==null?"":"   |   "+tab.Right.Folder);
                string name=$"Files · Tab {i+1}"+(tab.Right==null?"":"   ·   Split view")+
                    (files.ActiveTab==i?"   ·   Active":"");
                _tabs[i]=AddRow(name,detail,"\uE8B7",true);
            }
        Setup();
        if (edit) Dispatcher.InvokeAsync(()=>{SessionName.Focus(); SessionName.SelectAll();});
    }

    private CheckBox AddRow(string title,string note,string glyph,bool enabled,bool tick=true)
    {
        var text=new StackPanel();
        text.Children.Add(new TextBlock {Text=title,TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold});
        text.Children.Add(new TextBlock {Text=note,TextTrimming=TextTrimming.CharacterEllipsis,Foreground=Theme.Muted,
            FontSize=13,Margin=new(0,3,0,0)});
        var dock=new DockPanel();
        dock.Children.Add(new TextBlock { Text=glyph,FontFamily=new("Segoe MDL2 Assets"),Foreground=Theme.Accent,
            FontSize=19,VerticalAlignment=VerticalAlignment.Center,Margin=new(3,0,14,0) });
        dock.Children.Add(text);
        var box=new CheckBox {Content=dock,IsChecked=tick && enabled,IsEnabled=enabled,ToolTip=note,
            HorizontalContentAlignment=HorizontalAlignment.Stretch};
        AutomationProperties.SetName(box,title+" · "+note);
        box.Click+=(_,_)=>Setup();
        Rows.Children.Add(new Border { Child=box,Background=Theme.Card,CornerRadius=new(9),Margin=new(0,0,0,6),Padding=new(13,9,13,9) });
        return box;
    }

    private void Menu(Button button,IEnumerable<(string Caption,Action Click)> choices)
    {
        var menu=new ContextMenu { Style=(Style)_styles["JumpMenu"],PlacementTarget=button,Placement=PlacementMode.Bottom,MaxHeight=360 };
        foreach (var (caption,click) in choices)
        {
            var item=new MenuItem { Style=(Style)_styles["JumpCommand"],Header=caption.Replace("_","__") };
            item.Click+=(_,_)=>{ if (!_busy && !_closed) click(); };
            menu.Items.Add(item);
        }
        menu.IsOpen=true;
    }

    private void PickClick(object sender,RoutedEventArgs e) =>
        Menu(Pick,_library.Book.All().Select(s=>($"{s.Name}   ·   {s.Saved.LocalDateTime:g}",(Action)(()=>ShowSelection(s)))));
    private void ShowLink()
    {
        var selected=_projects.FirstOrDefault(w=>w.Id==_workspace);
        if (selected==null) _workspace=null;
        Link.Content=(selected?.Name ?? "No workspace")+"    ▾";
        Separate.IsEnabled=selected!=null;
        if (selected==null) Separate.IsChecked=false;
        LinkHint.Text=selected==null ? "A linked workspace can bring back these Files tabs when you restore it." :
            "Restoring this workspace also restores the selected Files tabs. The workspace keeps its own app launch rules.";
    }

    private void LinkClick(object sender,RoutedEventArgs e)
    {
        var choices=new List<(string,Action)> { ("No workspace",()=>{ _workspace=null; ShowLink(); }) };
        foreach(var workspace in _projects)
            choices.Add((workspace.Name,()=>{_workspace=workspace.Id;ShowLink();}));
        Menu(Link,choices);
    }

    private void MoreClick(object sender,RoutedEventArgs e)
    {
        if (_current is not { } item) return;
        var commands=new List<(string,Action)>();
        bool named=_library.Book.Named.Contains(item);
        if (named)
        {
            commands.Add(("Edit session…",()=>ShowSelection(item,true,true)));
            commands.Add(("Replace with current windows…",()=>StartSave(item)));
        }
        commands.Add(("Save a copy…",()=>ShowSelection(item with {Id=Guid.NewGuid(),WorkspaceId=null,Personalise=false},true)));
        commands.Add(("Forget session…",()=>
        {
            if (MessageBox.Show(this,"Forget “"+item.Name+"”? Open windows and files will stay in place.",
                "Sessions",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            try
            {
                _library.Save(_library.Book.Forget(item.Id));
                _changed?.Invoke();
                ShowSelection(_library.Book.All().FirstOrDefault());
            }
            catch(Exception ex) when(SessionLibrary.Expected(ex)) { Report("Couldn’t remove this session."); }
        }));
        Menu(More,commands);
    }

    private void NewClick(object sender,RoutedEventArgs e) => StartSave(null);
    private async void StartSave(DesktopSession? replace)
    {
        if (_busy) return;
        _busy=true; Setup(); Report("Checking open windows and local folders…");
        try
        {
            var item=await _capture(true);
            if (_closed) return;
            if (item==null) { Report("No eligible windows or local tabs yet. Open an app or folder and try again."); return; }
            if (replace!=null) item=item with {Id=replace.Id,Name=replace.Name,WorkspaceId=replace.WorkspaceId,Personalise=replace.Personalise};
            ShowSelection(item,true,replace!=null);
        }
        catch(Exception ex) when(SessionLibrary.Expected(ex) || ex is OperationCanceledException)
        { Report("Couldn’t capture the session. Finish active work in Files and try again."); }
        finally { _busy=false; Setup(); }
    }

    private void SignInClick(object sender,RoutedEventArgs e)
    {
        if (_busy || _configure==null) return;
        if (_options) { CancelClick(sender,e); return; }
        _editing=false; _options=true;
        (_library.Book.Mode switch { "Automatic"=>Auto, "Review"=>Review, _=>Off }).IsChecked=true;
        try
        {
            var startup=SessionStartup.Local();
            Registration.Text=startup.Disabled ? "Windows has disabled this entry in Startup Apps." :
                startup.Registered ? "Registered for this account. Keep the Daybreak executable at its current location." :
                "Daybreak is not registered at this location.";
        }
        catch(Exception ex) when(SessionLibrary.Expected(ex)) { Registration.Text="Startup status unavailable."; }
        Report(""); Setup(); Scroll.ScrollToHome();
    }

    private void AllClick(object sender,RoutedEventArgs e)
    {
        var list=_apps.Values.Concat(_tabs.Values).Where(b=>b.IsEnabled).ToArray();
        bool next=!list.Any(b=>b.IsChecked==true);
        foreach (var row in list) row.IsChecked=next;
        Setup();
    }

    private void CancelClick(object sender,RoutedEventArgs e)
    {
        if (_busy) return;
        if (!Editing) { Close(); return; }
        ShowSelection(_library.Book.All().FirstOrDefault(s=>s.Id==_current?.Id) ?? _library.Book.All().FirstOrDefault());
    }

    private async void CommitClick(object sender,RoutedEventArgs e)
    {
        if (_busy || !Commit.IsEnabled) return;
        _busy=true; Setup();
        try
        {
            if (_options && _configure!=null)
            {
                Report("Checking sign-in settings…");
                string result=await _configure(Auto.IsChecked==true?"Automatic":Review.IsChecked==true?"Review":"Off");
                if (_closed) return;
                ShowSelection(_library.Book.All().FirstOrDefault());
                Report(result);
                return;
            }
            if (_current==null) return;
            var selected=_current.Select(_apps.Where(k=>k.Value.IsChecked==true).Select(k=>k.Key).ToHashSet(),
                _tabs.Where(k=>k.Value.IsChecked==true).Select(k=>k.Key).ToHashSet(),_look?.IsChecked==true);
            if (_editing)
            {
                selected=selected with { Name=SessionName.Text.Trim(),WorkspaceId=_workspace,
                    Personalise=_workspace!=null && Separate.IsChecked==true };
                if (!_replace) selected=selected with { Id=Guid.NewGuid() };
                _library.Save(_library.Book.Put(selected));
                _changed?.Invoke();
                ShowSelection(selected); Report("Saved on this PC.");
                return;
            }
            Report("Restoring the selected windows and tabs…");
            Report(await _restore(selected,Reopen.IsChecked==true));
        }
        catch(InvalidDataException ex) { Report(ex.Message); }
        catch(InvalidOperationException ex) { Report(ex.Message); }
        catch(Exception ex) when(SessionLibrary.Expected(ex) || ex is OperationCanceledException)
        { Report("Daybreak couldn’t finish. Check open windows and access to your settings, then retry."); }
        finally { _busy=false; Setup(); }
    }
}
