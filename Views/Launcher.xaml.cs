using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

internal partial class Launcher : Window
{
    private sealed record Row(StartEntry Entry, bool Pinned) : StartRow(Entry.Key,Entry.Name,Entry.Icon,Entry.Detail)
    {
        internal override AppCatalog.IconKey? AppIcon => Entry.Kind == "Apps" ? AppCatalog.IconFor(Entry.Key) : null;
        internal override string? Excerpt => Entry.File?.Preview;
        internal override string PinIcon => Entry.File != null ? "\uE838" : Pinned ? "\uE735" : "\uE734";
        internal override Brush PinInk => Pinned || Entry.File != null ? Theme.Accent : Theme.Muted;
        internal override string PinLabel => Entry.File != null ? "Show in folder · " + Entry.Name : (Pinned ? "Unpin " : "Pin ") + Entry.Name;
        internal override string Hint => Entry.File is { } hit ? FileResults.Hint(hit) : (Entry.Kind == "Workspaces" ? (Entry.Status == "Open…" ? "Review and open " : "Restore ") : "") +
            Entry.Name + Environment.NewLine + Entry.Detail;
        internal override string OptionsText => Entry.File != null ? "File actions · " + Entry.Name :
            Entry.Kind == "Workspaces" ? "Manage workspace " + Entry.Name : Entry.Key.StartsWith("place:") ? "Edit or remove place" : "";
        internal override string Name=>Hint;
        internal override string Badge => Entry.Status != "" ? Entry.Status : Entry.Kind switch
        {
            "Workspaces" => "Restore", "Projects" => "Project", "Folders" => "Folder", "Tools" => "Tool", _ => "App"
        };
        internal override Brush StatusInk => Entry.Status switch
        {
            "Active" => Theme.Positive, "Waiting" or "Stale" => Theme.Warning, "Error" => Theme.Danger,
            _ => Entry.Kind is "Projects" or "Folders" or "Workspaces" or "Files" ? Theme.Accent : Theme.Muted
        };
    }

    private readonly Action<string> _dispatch;
    private readonly Profile _profile;
    private readonly string _shortcut;
    private readonly Func<bool> _overBar;
    private readonly CancellationTokenSource _stop = new();
    private PulseSnapshot _snapshot;
    private StartLibrary _library = new();
    private IReadOnlyList<InstalledApp> _apps = [];
    private string _scope = "All";
    private bool _loading, _busy, _closed, _readOnly, _navigated, _deferred;
    private ContextMenu? _menu;
    private string? _error;
    internal bool Busy => _busy;
    internal bool InitialChats { get; set; }
    internal void ConnectChats(AgentSearchSession session)
    {
        ChatSearch.Connect(session, Query, () => Choose("Chats"), Close);
        ChatSearch.ResultsChanged=PositionChatResults;
    }
    private void PositionChatResults()
    {
        if (_scope!="All") return;
        bool onlyChats=ChatSearch.HasResults && Results.Items.Count==0;
        ChatSearch.PositionPreview(onlyChats);
        RegularResults.Visibility=onlyChats?Visibility.Collapsed:Visibility.Visible;
        Caption.Visibility=onlyChats?Visibility.Collapsed:Visibility.Visible;
        if (onlyChats) Feedback.Text="↑ ↓   Select      Enter   Read";
    }
    private void SearchChats(bool force=false)
    {
        if (!SwitchingWork && !_closed) ChatSearch.Show(_scope,_profile.PulsePrivate,force);
    }

    internal Launcher(Profile profile, PulseSnapshot snapshot, Action<string> dispatch, string shortcut,
        Func<bool> overBar)
    {
        InitializeComponent();
        _dispatch = dispatch;
        _profile = profile;
        _snapshot = snapshot;
        _shortcut = shortcut;
        _overBar = overBar;
        Scopes.Categories(["All", "Files", "Chats", "Workspaces", "Pinned", "Recent", "Apps", "Agents", "Projects", "Folders", "Tools"],Choose);
        Results.Action=ActivateResult;
        Query.TextChanged += (_, _) => { _navigated = false; SearchFiles(); SearchChats(); Refresh(false); };
        Results.LostMouseCapture += (_, _) =>
        {
            if (!_deferred) return;
            Dispatcher.InvokeAsync(() =>
            {
                if (_deferred && !_closed && !Results.IsMouseCaptureWithin) Refresh(_navigated);
            }, DispatcherPriority.Background);
        };
        PreviewKeyDown += HandleKeys;
        Loaded += async (_, _) =>
        {
            if (!SwitchingWork) Query.Focus();
            try { _library = StartLibrary.Load(Profile.Folder); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or JsonException or InvalidDataException)
            {
                _readOnly = true;
                AddPlace.IsEnabled = false;
                _error = "Could not read start.json. Saved places are unchanged.";
            }
            ReadWorkspaces();
            if (SwitchingWork)
            {
                RefreshWorkSwitcher();
                _workSwitcher?.FocusFirst();
                return;
            }
            Choose(InitialChats ? "Chats" : InitialFiles ? "Files" : InitialSave || InitialWorkspaces ? "Workspaces" : "All");
            if (InitialRestore is { } expected)
            {
                InitialRestore = null;
                if (!_profile.PulsePrivate && ProjectSource.Current(_workspaces, expected) is { } match)
                    _ = Dispatcher.InvokeAsync(() => RestoreWorkspace(match));
                else Notice("The workspace changed. Review it again before restoring.");
            }
            if (InitialSave) _ = Dispatcher.InvokeAsync(() => EditWorkspace(null, true));
            await LoadApps(false);
        };
        Deactivated += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (_closed || IsActive || _busy || _menu?.IsOpen == true) return;
            if (!_overBar()) Close();
            else CloseAfterBarClick();
        }, DispatcherPriority.Background);
        Closed += (_, _) =>
        {
            _closed = true;
            ChatSearch.Stop();
            StopFileSearch();
            Results.SetItems([]);
            _stop.Cancel();
            _stop.Dispose();
        };
    }

    private async void CloseAfterBarClick()
    {
        while (!_closed && !IsActive && _overBar() && Mouse.LeftButton == MouseButtonState.Pressed)
            await Task.Delay(75);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (!_closed && !IsActive && !_busy && _menu?.IsOpen != true) Close();
    }

    internal DesktopTaskbar? StartSource { get; private set; }

    internal void AnchorTo(DesktopTaskbar source)
    {
        StartSource = source;
        StartAnchor.Attach(this, source);
    }

    internal void Position(CommandBar? bar)
    {
        var area = SystemParameters.WorkArea;
        var margin = bar == null ? 18 : 8;
        double extra = bar?.AutoHide == true ? 54 : 0;
        Width = Math.Min(SwitchingWork ? 412 : 608, Math.Max(1, area.Width - 2 * margin - extra));
        Height = Math.Min(SwitchingWork ? 520 : 716, Math.Max(1, area.Height - 2 * margin));
        Left = bar == null ? area.X + (area.Width - Width) / 2
            : bar.Right ? area.Right - margin - extra - Width : area.Left + margin + extra;
        Top = bar == null ? area.Y + (area.Height - Height) / 2 : area.Y + margin;
    }

    internal void Update(PulseSnapshot data)
    {
        if (_closed || _busy || _profile.PulsePrivate || _snapshot == data) return;
        bool changed = _snapshot.Error != data.Error || !_snapshot.Agents.SequenceEqual(data.Agents);
        _snapshot = data;
        if (!SwitchingWork && changed && _scope is ("All" or "Agents" or "Pinned" or "Recent")) Refresh(true, true);
    }

    private async Task LoadApps(bool force)
    {
        if (_loading) return;
        _loading = true;
        Refresh(true);
        try
        {
            var apps = await AppCatalog.GetAsync(_stop.Token,force);
            if (!_closed) _apps = apps;
        }
        catch (OperationCanceledException) { }
        finally
        {
            _loading = false;
            if (!_closed) Refresh(_navigated);
        }
    }

    private void Choose(string scope)
    {
        bool keepQuery = scope is "Files" or "Chats" || (scope == "All" && _scope is "Files" or "Chats");
        _scope = scope;
        RegularResults.Visibility=Caption.Visibility=scope=="Chats" ? Visibility.Collapsed : Visibility.Visible;
        _navigated = false;
        Scopes.SelectCategory(scope);
        if (!keepQuery && Query.Text.Length != 0) Query.Clear();
        else { SearchFiles(); SearchChats(); }
        Refresh(false);
        Query.Focus();
    }

    private IEnumerable<StartEntry> Items() => StartIndex.Core(_profile, _snapshot, _library)
        .Concat(WorkspaceEntries())
        .Concat(_apps.Select(a => new StartEntry(a.Id, a.Name, a.Source, "Apps", a.Glyph)));

    private void Refresh(bool retain, bool keepScroll = false)
    {
        _deferred = Results.IsMouseCaptureWithin;
        if (_deferred) return;
        var previous = retain ? (Results.SelectedItem as Row)?.Entry.Key : null;
        var matches = FileResults.Merge(_scope is "Files" or "Chats" ? [] : StartIndex.Find(Items(), _library, Query.Text, _scope),
            _filePage?.Matches, Query.Text, _scope);
        var rows = matches.Select(t => new Row(_scope=="Pinned" && _library.GroupOf(t.Key) is {Length:>0} g?t with {Detail=g+" · "+t.Detail}:t, _library.Pins.Contains(t.Key))).ToArray();
        int found = Array.FindIndex(rows, r => r.Entry.Key == previous);
        Results.SetItems(rows,Math.Max(0,found),keepScroll);
        Prompt.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearText.Visibility = Query.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        PrivateState.Content = _profile.PulsePrivate ? "Private display" : "Agent Pulse";
        Prompt.Text = _scope == "Chats" ? "Search all local Codex conversations…" :
            _scope == "All" ? "Search apps, files, workspaces and chats" : _scope == "Files" ?
            FilePrompt : "Search " + _scope.ToLowerInvariant();
        UpdateWorkspaceStatus();
        ClearRecent.Visibility = _scope == "Recent" && _library.Recent.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Feedback.Foreground = _error != null ? Theme.Warning : Theme.Muted;
        Feedback.Text = _error ?? (_loading ? "Loading Windows apps…" :
            (_shortcut == "" && _profile.StartShortcut != "Off") ? "Shortcut in use · change it in Settings" :
            _scope=="Chats" ? "↑ ↓   Select      Enter   Read      Esc   Back" : "↑ ↓   Select      Enter   Open      Ctrl+D   Pin");
        Caption.Text = Query.Text.Trim() != "" ? $"{rows.Length} matching" :
            _scope == "All" ? $"Quick access    ·    {_apps.Count} apps    ·    " +
                (_profile.PulsePrivate ? "Agents hidden" : $"{_snapshot.Agents.Count} agents") :
                $"{_scope}    ·    {rows.Length}";
        Results.Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowFileStatus(rows.Length);
        PositionChatResults();
        if (rows.Length > 0) return;
        if (ShowFileEmpty()) return;
        var empty = Query.Text.Trim() != "" ? ("No matching items", "Try another name or a shorter search.", "Clear search") :
            _scope switch
            {
                "Workspaces" => _workspaceError != null
                    ? ("Workspace library unavailable", _workspaceError, "Browse all")
                    : ("Start a workspace", "Keep your window layout, websites, folders and terminals together.", "Save current workspace"),
                "Projects" or "Folders" => ("Keep a place here", "Choose a folder. Projects can also open a Codex conversation.", "Add place"),
                "Agents" when _profile.PulsePrivate => ("Private display", "Agent names and linked projects are hidden.", "Privacy settings"),
                "Agents" => ("No visible agents", "Choose Codex threads or local agents in Pulse.", "Choose agents"),
                "Pinned" => ("No pins yet", "Use the star on any result to pin it here.", "Browse all"),
                "Recent" => ("No recent items", "Items opened from Daybreak Start appear here.", "Browse all"),
                _ => (_loading ? "Loading apps…" : "No items found", "Check the Windows app catalogue.", "Refresh apps")
            };
        EmptyTitle.Text = empty.Item1; EmptyHint.Text = empty.Item2; EmptyAction.Content = empty.Item3;
    }

    private void EmptyClick(object sender, RoutedEventArgs args)
    {
        if (_scope == "Files" && _profile.PulsePrivate) { Dispatch("settings"); return; }
        if (_scope == "Files" && !_profile.PulsePrivate && _fileFolders?.Roots.Length == 0) { EditSearchFolders(); return; }
        if (Query.Text.Trim() != "") { ClearClick(sender, args); return; }
        switch (_scope)
        {
            case "Files":
                if (_fileError != null) SearchFiles(true);
                else EditSearchFolders();
                break;
            case "Workspaces":
                if (_workspaceError == null) EditWorkspace(null, true);
                else Choose("All");
                break;
            case "Projects": case "Folders": Edit(null); break;
            case "Agents": Dispatch("choose"); break;
            case "Apps": RefreshClick(sender,args); break;
            default: Choose("All"); break;
        }
    }

    private void HandleKeys(object sender, KeyEventArgs e)
    {
        if (_busy) { e.Handled = true; return; }
        if (SwitchingWork)
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            return;
        }
        if (e.Key == Key.S && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            if (!e.IsRepeat) EditWorkspace(null, true);
            return;
        }
        if (Keyboard.Modifiers==ModifierKeys.None && (_scope=="Chats" || Results.Items.Count==0) &&
            ChatSearch.Navigate(e)) { e.Handled=true; return; }
        if (Query.IsKeyboardFocused && (e.Key==Key.Apps || e.Key==Key.F10 && Keyboard.Modifiers==ModifierKeys.Shift) &&
            Results.IsVisible && Results.SelectedItem!=null) Results.Invoke(new(Results.SelectedIndex,StartPart.Context));
        else if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.F && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        { if (!e.IsRepeat) Choose("Files"); }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && Results.SelectedItem is Row { Entry.File: { } hit })
        { if (!e.IsRepeat) FileAction(hit, FileIntent.Reveal); }
        else if(Results.SelectedItem is Row {Pinned:true} r && Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.G)
            EditPin(r.Entry.Key);
        else if(Results.SelectedItem is Row {Pinned:true} p && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift) && e.Key is Key.Up or Key.Down)
            ShiftPin(p.Entry.Key,e.Key==Key.Up?-1:1);
        else if (e.Key == Key.F5) RefreshClick(sender,e);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.D && Results.SelectedItem is Row { Entry.File: null } pin)
            Pin(pin);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
        { Query.Focus(); Query.SelectAll(); }
        else if (Keyboard.Modifiers != ModifierKeys.None) return;
        else if (e.Key == Key.Enter && Query.IsKeyboardFocused && Results.SelectedItem is Row current)
        {
            if (!e.IsRepeat && (_scope == "Files" || !_loading || _navigated) &&
                (!_findingFiles || _navigated || FileResults.Exact(current.Entry, Query.Text))) Open(current);
        }
        else if (Results.IsVisible && !Scopes.IsKeyboardFocused && Results.Items.Count > 0 && e.Key is Key.Down or Key.Up or Key.PageDown or Key.PageUp)
        {
            int height = Results.SelectedItem is Row { Excerpt: not null } ? 78 : 61;
            int step = e.Key is Key.PageDown or Key.PageUp ? Math.Max(1, (int)(Results.ActualHeight / height)) : 1;
            if (e.Key is Key.Up or Key.PageUp) step = -step;
            Query.Focus();
            _navigated = true;
            Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + step, 0, Results.Items.Count - 1);
            Results.Reveal();
        }
        else return;
        e.Handled = true;
    }

    private void ActivateResult(StartRow entry,StartPart part)
    {
        if (_busy || _closed || entry is not Row row || !ReferenceEquals(entry,Results.SelectedItem)) return;
        if (part == StartPart.Open) Open(row);
        else if (part == StartPart.Pin) Pin(row);
        else if (row.Entry.File is {} hit) FileMenu(hit);
        else if (row.Entry.Kind=="Workspaces")
        {
            if (_workspaces.Items.FirstOrDefault(w=>w.Key==entry.Key) is {} named) WorkspaceOptions(named);
        }
        else if (_library.Places.FirstOrDefault(p=>p.Key==entry.Key) is {} place) PlaceMenu(place);
        else
        {
            var menu=new ContextMenu {Background=Theme.Card,Foreground=Theme.Ink};
            var pin=new MenuItem {Header=row.Pinned?"Unpin from Start":"Pin to Start"};
            pin.Click+=(_,_)=>Pin(row);
            menu.Items.Add(pin);
            PinActions(menu,entry.Key);
            menu.Closed+=(_,_)=>_menu=null;
            _menu=menu;
            Results.ShowMenu(menu);
        }
    }

    private void Open(Row row)
    {
        if (_busy || _closed || !Results.Items.Contains(row)) return;
        if (row.Entry.File is { } hit) { FileAction(hit, FileIntent.Open); return; }
        if (row.Entry.Key == "cmd:files") { Query.Clear(); Choose("Files"); return; }
        if (row.Entry.Key == "cmd:agent-search") { Query.Clear(); Choose("Chats"); return; }
        if (row.Entry.Key.StartsWith("status:", StringComparison.Ordinal))
        {
            var agentId = row.Entry.Key[7..];
            if (_profile.PulsePrivate || !_profile.PulseThreads.Contains(agentId) ||
                _snapshot.Agents.FirstOrDefault(a => a.Id == agentId && !a.CanOpen) is not { } status) return;
            _busy = true;
            try
            {
                var view = new PulseDetails(this, false, () => Dispatch("choose"));
                view.Update(new PulseSnapshot([status], _snapshot.Checked, null));
                view.ApplySize(500, 450);
                view.ShowDialog();
            }
            finally { _busy = false; }
            return;
        }
        if (row.Entry.Key == "cmd:save-workspace") { EditWorkspace(null, true); return; }
        if (row.Entry.Key == "cmd:work-profiles") { ManageProfiles(null); return; }
        if (row.Entry.Kind == "Workspaces")
        {
            if (_workspaces.Items.FirstOrDefault(w => w.Key == row.Entry.Key) is { } named)
                RestoreWorkspace(named);
            return;
        }
        _busy = true;
        bool success = false;
        string id = row.Entry.Key;
        try
        {
            if (id.StartsWith("cmd:", StringComparison.Ordinal))
            {
                if (!_readOnly) Store(_library.Used(id));
                Dispatch(id[4..]);
                return;
            }
            if (id.StartsWith("thread:", StringComparison.Ordinal))
                success = !_profile.PulsePrivate && _profile.PulseThreads.Contains(id[7..]) && CodexLink.Open(id[7..]);
            else if (_apps.FirstOrDefault(x => x.Id == id) is { } app)
                success = AppCatalog.Launch(app);
            else if (_library.Places.FirstOrDefault(p => p.Key == id) is { Valid: true } place &&
                     Directory.Exists(place.Folder) &&
                     (place.ThreadId == null || (!_profile.PulsePrivate && _profile.PulseThreads.Contains(place.ThreadId))))
            {
                using var process = Process.Start(new ProcessStartInfo(place.Folder) { UseShellExecute = true, Verb = "open" });
                success = place.ThreadId == null || CodexLink.Open(place.ThreadId);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        { success = false; }
        finally { _busy = false; }
        if (success)
        {
            if (!_readOnly) Store(_library.Used(id));
            if (!_closed) Close();
        }
        else Notice("Couldn’t open the selection. Check the target or refresh with F5.");
    }

    private void PinActions(ContextMenu menu,string key)
    {
        if(!_library.Pins.Contains(key))return;
        PinEditor.Actions(menu,()=>EditPin(key),n=>ShiftPin(key,n));
    }
    private void EditPin(string key)
    {
        if(_busy || _closed || _readOnly)return;
        _busy=true;
        try
        {
            var name=PinEditor.Ask(this,_library.GroupOf(key));
            if(name!=null && Store(_library.GroupPin(key,name)))Refresh(true,true);
        }
        finally{_busy=false;Query.Focus();}
    }
    private void ShiftPin(string key,int step)
    {
        if(Store(_library.ShiftPin(key,step)))Refresh(true,true);
    }
    private void Pin(Row row)
    {
        if (row.Entry.File is { } hit) { FileAction(hit, FileIntent.Reveal); return; }
        if (Store(_library.Toggle(row.Entry.Key))) Refresh(true, true);
        Query.Focus();
    }
    private void AddClick(object sender, RoutedEventArgs e) => Edit(null);

    private void Edit(StartPlace? current)
    {
        if (_busy || _closed || _readOnly) return;
        _busy = true;
        try
        {
            var editor = new PlaceEditor(this, _profile, _snapshot, current);
            if (editor.ShowDialog() != true || editor.Result is not { } result) return;
            var next = _library.Put(result);
            if (current == null) next = next.Toggle(result.Key);
            if (Store(next)) Choose(result.Project ? "Projects" : "Folders");
        }
        finally { _busy = false; Query.Focus(); }
    }

    private void PlaceMenu(StartPlace place)
    {
        var menu = new ContextMenu { Background = Theme.Card, Foreground = Theme.Ink };
        var edit = new MenuItem {Header = "Edit place"};
        var remove = new MenuItem {Header = "Remove from Daybreak", ToolTip = "Keep the folder and all its contents"};
        edit.Click += (_,_) => Edit(place);
        remove.Click += (_,_) => { if (Store(_library.Forget(place.Key))) Refresh(true); };
        menu.Items.Add(edit); menu.Items.Add(remove);
        PinActions(menu,place.Key);
        menu.Closed += (_,_) => _menu = null;
        _menu = menu;
        Results.ShowMenu(menu);
    }

    private void ForgetHistory(object sender, RoutedEventArgs e)
    {
        if (Store(_library with { Recent = [] })) Refresh(false);
    }

    private bool Store(StartLibrary library)
    {
        if (_readOnly) { Notice("Could not read start.json. Saved items are unchanged."); return false; }
        try { library.Save(Profile.Folder); _library = library; _error = null; return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { Notice("Cannot save Start items. Check access to local app data."); return false; }
    }

    private void Notice(string text)
    {
        _error = Feedback.Text = text;
        Feedback.Foreground = Theme.Warning;
        _workSwitcher?.Notice(text, warning: true);
    }
    private void Dispatch(string key) { Close(); Dispatcher.InvokeAsync(() => _dispatch(key)); }
    private void Dismiss(object sender, RoutedEventArgs e) => Close();
    private void PulseClick(object sender, RoutedEventArgs e) => Dispatch("pulse");
    private void AttentionClick(object sender, RoutedEventArgs e) => Dispatch("attention");
    internal void UpdateAttention(AttentionSnapshot data)
    {
        AttentionButton.Content = data.Items.Count == 0 ? "My Attention" : $"My Attention · {data.Items.Count}";
    }
    private void SettingsClick(object sender, RoutedEventArgs e) => Dispatch("settings");
    private void ClearClick(object sender, RoutedEventArgs e) { Query.Clear(); Query.Focus(); }
    private async void RefreshClick(object sender, RoutedEventArgs e)
    {
        SearchChats(true);
        if (_scope=="Chats") return;
        if (WantsFiles)
        {
            _error = null;
            SearchFiles(force: true);
            Refresh(false);
        }
        if (_scope != "Files") await LoadApps(true);
    }
}
