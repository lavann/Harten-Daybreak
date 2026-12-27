using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Daybreak;

internal partial class Launcher
{
    private WorkspaceStore _workspaces = new();
    private string? _workspaceError;
    private string? _workspaceMessage;
    internal bool InitialSave { get; set; }
    internal bool InitialWorkspaces { get; set; }
    internal Workspace? InitialRestore { get; set; }
    internal WorkspaceActivity Activity { get; set; } = new();
    internal Action<string>? Restored { get; set; }
    internal Action<string>? RestoreSessionTabs { get; set; }
    internal WorkspaceFocus AgentFocus { get; set; } = new();
    internal WorkSession Work { get; set; } = new();
    internal Action? FocusChanged { get; set; }

    private void ReadWorkspaces()
    {
        try
        {
            _workspaces = WorkspaceStore.Load(Profile.Folder);
            Activity.Reconcile(_workspaces);
            Work.ReconcileNames(_workspaces);
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _workspaceError = "Check workspaces.json in Daybreak’s local settings folder. The original is untouched.";
            SaveLayout.IsEnabled = false;
            Notice(_workspaceError);
        }
    }

    private IEnumerable<StartEntry> WorkspaceEntries()
    {
        if (!_profile.PulsePrivate && _workspaceError == null)
            yield return new("cmd:work-profiles", "Work profiles", "Manage automatic profiles for saved workspaces", "Tools", "\uE9E9");
        if (_workspaceError != null) yield break;
        yield return new("cmd:save-workspace", "Save current workspace", "Capture app windows and their positions", "Tools", "\uE74E");
        foreach (var workspace in _workspaces.Items)
        {
            string detail = workspace.Description(_profile.PulsePrivate);
            if (!_profile.PulsePrivate && _workspaces.FindProfile(workspace.WorkProfileId) is { } work)
                detail = $"{work.Name}  ·  {detail}";
            yield return new(workspace.Key, workspace.Name, detail,
                "Workspaces", "\uE7F4", workspace.ProjectItems.Length > 0 && !_profile.PulsePrivate ? "Open…" : "",
                workspace.Saved);
        }
    }

    private void UpdateWorkspaceStatus()
    {
        bool resetOnly = _profile.PulsePrivate || _workspaceError != null;
        WorkButton.Visibility = !resetOnly || Work.Active != null || Work.Pending != 0 ? Visibility.Visible : Visibility.Collapsed;
        WorkButton.Content = resetOnly ? "Reset work profile" : "Work profiles";
        WorkButton.ToolTip = resetOnly ? "Return to normal updates and release profile changes" :
            Work.Active is { } active ? $"Active · {active.Name}\n{WorkProfilesWindow.Summary(active)}" :
            "Create, apply or reset a work profile";
        WorkspaceInfo.Visibility = _scope == "Workspaces" && (_workspaces.Items.Length > 0 || WorkButton.Visibility == Visibility.Visible)
            ? Visibility.Visible : Visibility.Collapsed;
        UndoLayout.Visibility = WorkspaceRestore.CanUndo ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceHelp.Text = _workspaceMessage ?? (resetOnly ? "Work profile links are unavailable." :
            Work.Active != null ? $"Active profile · {Work.Active.Name}" : WorkspaceRestore.LastResult) ??
            "Use … on a workspace to link a work profile.";
    }

    private void SaveWorkspaceClick(object sender, RoutedEventArgs e) => EditWorkspace(null, true);

    private async void EditWorkspace(Workspace? previous, bool capture)
    {
        if (_closed || _busy || _workspaceError != null) return;
        _busy = true;
        try
        {
            IReadOnlyList<LiveWindow> live = [];
            if (capture)
            {
                Feedback.Text = "Reading open app windows…";
                live = await WorkspaceRestore.Snapshot(_stop.Token);
            }
            else if (!_profile.PulsePrivate || previous?.Windows.Any(w => w.App == ChromeProfiles.Browser) == true)
                await AppCatalog.GetAsync(_stop.Token);
            if (_closed) return;
            var choices = _profile.PulsePrivate ? [] : _snapshot.Agents
                .Where(a => _profile.PulseThreads.Contains(a.Id))
                .Select(a => new ThreadChoice(a.Id, a.Name, a.Updated)).ToArray();
            var places = _profile.PulsePrivate ? [] : _library.Places.Where(p => p.VisibleTo(_profile)).ToArray();
            var editor = new WorkspaceEditor(this, live, previous, capture, _profile.PulsePrivate, choices, places, _workspaces.AvailableProfiles);
            editor.NameInUse = name => _workspaces.Items.Any(w =>
                w.Id != previous?.Id && w.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (editor.ShowDialog() != true || editor.Result is not { } workspace)
            {
                Refresh(true, true);
                return;
            }
            var next = _workspaces.Put(workspace);
            next.Save(Profile.Folder);
            _workspaces = next;
            Activity.Reconcile(next);
            AgentFocus.Updated(workspace.Id, workspace);
            FocusChanged?.Invoke();
            _workspaceMessage = $"Saved “{workspace.Name}”. Select it to open, or use … to make changes.";
            Choose("Workspaces");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or
                                   InvalidOperationException or COMException or Win32Exception)
        {
            Notice("Could not save this layout. Check window access and the workspace library.");
        }
        finally { _busy = false; if (!_closed) Query.Focus(); }
    }

    private void WorkspaceOptions(Button source, Workspace workspace)
    {
        var menu = new ContextMenu { PlacementTarget = source, Background = Theme.Card, Foreground = Theme.Ink };
        void Add(string label, Action action)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add(workspace.ProjectItems.Length > 0 && !_profile.PulsePrivate ? "Review and open…" : "Restore workspace",
            () => RestoreWorkspace(workspace));
        if (!_profile.PulsePrivate) Add("View in Project Centre", () => Dispatch("project-centre:" + workspace.Id));
        if (!_profile.PulsePrivate) Add("Work profile…", () => ManageProfiles(workspace));
        if ((workspace.ProjectItems.Length > 0 || workspace.WorkProfileId != null) && workspace.Windows.Length > 0 && !_profile.PulsePrivate)
            Add("Restore layout only", () => OpenWorkspace(workspace, layoutOnly: true));
        if (workspace.AgentIds.Length > 0 && _profile.PulseThreads.Length > 0)
            Add("Focus Agent Pulse only", () =>
            {
                AgentFocus.Select(workspace);
                FocusChanged?.Invoke();
                Dispatch("pulse");
            });
        Add("Rename or edit…", () => EditWorkspace(workspace, false));
        Add("Update from current windows…", () => EditWorkspace(workspace, true));
        menu.Items.Add(new Separator());
        Add("Remove workspace…", () => RemoveWorkspace(workspace));
        _menu = menu;
        menu.Closed += (_, _) => _menu = null;
        menu.IsOpen = true;
    }

    private void WorkProfilesClick(object sender, RoutedEventArgs e) => ManageProfiles(null);

    private async void ManageProfiles(Workspace? workspace)
    {
        if (_busy || _closed || Work.Busy) return;
        _busy = true;
        try
        {
            if (_profile.PulsePrivate || _workspaceError != null)
            {
                if (Work.Active != null || Work.Pending != 0) _workspaceMessage = await Work.SetAsync(null);
            }
            else
            {
                var view = new WorkProfilesWindow(this, _workspaces, workspace, Work, next =>
                {
                    next.Save(Profile.Folder);
                    _workspaces = next;
                    Work.ReconcileNames(next);
                });
                view.ShowDialog();
                _workspaceMessage = view.Message;
                if (view.Message != null) WorkspaceRestore.Report(view.Message);
            }
            if (!_closed) Refresh(true, true);
        }
        finally { _busy = false; if (!_closed) Query.Focus(); }
    }

    private void RemoveWorkspace(Workspace workspace)
    {
        if (_busy || _closed) return;
        _busy = true;
        try
        {
            if (MessageBox.Show(this, $"Remove “{workspace.Name}” from Daybreak? All windows will stay open.",
                "Remove saved layout", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                != MessageBoxResult.Yes) return;
            var next = _workspaces.Remove(workspace.Id);
            next.Save(Profile.Folder);
            _workspaces = next;
            Activity.Reconcile(next);
            AgentFocus.Updated(workspace.Id, null);
            FocusChanged?.Invoke();
            if (!_readOnly) Store(_library.Forget(workspace.Key));
            _workspaceMessage = "Layout removed.";
            Refresh(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Notice("Could not remove the layout. The original file is untouched."); }
        finally { _busy = false; }
    }

    private void UndoWorkspaceClick(object sender, RoutedEventArgs e) => RestoreWorkspace(null);

    private ProjectLaunch LaunchItems(Workspace workspace, WorkspaceTarget[] selection, string[] models)
    {
        var openKeys = selection.Any(t => t.ChromeKey != null)
            ? WorkspaceWindows.Capture().Select(w => w.Info.AppKey).ToHashSet(StringComparer.Ordinal) : [];
        return ProjectLaunch.Open(workspace, selection, _profile.PulsePrivate,
            target => ProjectLaunch.Start(target.StartInfo()),
            (key, pages) => ProjectLaunch.Start(ChromeProfiles.Pages(key, pages, models, !openKeys.Contains(key))),
            _stop.Token);
    }

    private void RestoreWorkspace(Workspace? workspace) => OpenWorkspace(workspace, layoutOnly: false);

    private async void OpenWorkspace(Workspace? workspace, bool layoutOnly)
    {
        if (_closed || _busy || Work.Busy) return;
        _busy = true;
        _workSwitcher?.SetBusy(true);
        try
        {
            var project = ProjectLaunch.Empty;
            bool hidden = workspace is { ProjectItems.Length: > 0 } && _profile.PulsePrivate;
            var linked = _workspaces.FindProfile(workspace?.WorkProfileId);
            if (workspace is { ProjectItems.Length: > 0 } && (hidden || layoutOnly))
            {
                if (workspace.Windows.Length == 0)
                {
                    Notice("Turn off Private display to open project items.");
                    return;
                }
                workspace = workspace.LayoutOnly();
            }
            else if (workspace is { ProjectItems.Length: > 0 })
            {
                var profiles = new Dictionary<string, string>();
                string[] models = [];
                if (workspace.ProjectItems.Any(t => t.ChromeKey != null))
                {
                    await AppCatalog.GetAsync(_stop.Token);
                    if (_closed) return;
                    models = AppCatalog.ChromeModels();
                    profiles = ChromeProfiles.Discover(models);
                }
                string? threadName = workspace.OpenThreadId is string id && _profile.PulseThreads.Contains(id) &&
                    _snapshot.Error == null ? _snapshot.Agents.FirstOrDefault(a => a.Id == id && a.Updated != null)?.Name : null;
                var review = new ProjectReview(this, workspace, profiles, threadName, workProfile: linked);
                if (review.ShowDialog() != true || _closed) return;
                IsHitTestVisible = false;
                Feedback.Text = "Opening project items…";
                project = LaunchItems(workspace, review.Selected, models);
                workspace = workspace with
                {
                    Windows = review.WithLayout ? workspace.Windows : [],
                    OpenThreadId = review.WithConversation ? workspace.OpenThreadId : null
                };
            }
            else if (layoutOnly && workspace != null) workspace = workspace.LayoutOnly();
            IsHitTestVisible = false;
            Feedback.Text = workspace == null ? "Undoing restore…" : "Restoring workspace…";
            _workSwitcher?.Notice(Feedback.Text);
            bool itemsOnly = workspace is { Windows.Length: 0 };
            var result = workspace == null
                ? await WorkspaceRestore.Undo(_stop.Token)
                : itemsOnly ? new RestoreResult(0, 0, 0, 0, 0)
                : await WorkspaceRestore.Restore(workspace, _stop.Token, project);
            if (_closed) return;
            if (workspace != null && (result.Restored != 0 || project.Sent.Length > 0) && !_readOnly)
                Store(_library.Used(workspace.Key));
            bool complete = result.Restored == result.Total && project.Complete;
            Activity.OnRestore(workspace, complete, result.LayoutApplied, project.Sent.Length > 0);
            var workResult = await Work.OnRestoreAsync(linked, workspace == null, complete, result.LayoutApplied,
                project.Sent.Length > 0, layoutOnly || hidden || _profile.PulsePrivate);
            if (_closed) return;
            if (_profile.PulsePrivate && workResult.Length > 0) workResult = "Work profile updated";
            var message = string.Join(" · ", new[] { itemsOnly ? "" : result.Summary, project.Summary,
                hidden ? "Project items hidden" : "", workResult }.Where(s => s.Length != 0));
            WorkspaceRestore.Report(_workspaceMessage = message);
            string? open = null;
            if (itemsOnly && complete && project.Sent.Length > 0)
            {
                open = AgentFocus.OnProject(workspace!, _profile, _snapshot);
                FocusChanged?.Invoke();
            }
            else if (result.LayoutApplied && (hidden || layoutOnly))
                AgentFocus.RememberLayout();
            else if (result.LayoutApplied)
            {
                open = AgentFocus.OnRestore(workspace, complete, _profile, _snapshot);
                FocusChanged?.Invoke();
            }
            if (!complete)
            {
                if (SwitchingWork) RefreshWorkSwitcher();
                else Choose("Workspaces");
                Activate();
                Notice(!project.Complete ? "Check the selected folders and browser profiles. No automatic retry." :
                    result.Missing == 0 ? result.Summary :
                    workspace?.Reopen == false ? "Use … → Rename or edit to enable reopening missing apps." :
                    "Open the missing app or profile manually, then try again.");
            }
            else
            {
                Close();
                if (workspace?.OpenThreadId != null && (open == null || !CodexLink.Open(open)))
                    message += " · Conversation not opened";
                WorkspaceRestore.Report(message);
                Restored?.Invoke(message);
                if (workspace!=null && !layoutOnly && !itemsOnly && !_profile.PrivateWindows)
                    RestoreSessionTabs?.Invoke(workspace.Id);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or InvalidDataException or
                                   ArgumentException or IOException or COMException or Win32Exception)
        {
            Notice("Could not verify the whole layout. Check open windows and displays.");
            UpdateWorkspaceStatus();
        }
        finally
        {
            _busy = false;
            IsHitTestVisible = true;
            if (!_closed) _workSwitcher?.SetBusy(false);
        }
    }
}
