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
    internal Action<string>? Restored { get; set; }
    internal WorkspaceFocus AgentFocus { get; set; } = new();
    internal Action? FocusChanged { get; set; }

    private void ReadWorkspaces()
    {
        try { _workspaces = WorkspaceStore.Load(Profile.Folder); }
        catch (Exception e) when (e is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _workspaceError = "Check workspaces.json in Daybreak’s local settings folder. The original is untouched.";
            SaveLayout.IsEnabled = false;
            Notice(_workspaceError);
        }
    }

    private IEnumerable<StartEntry> WorkspaceEntries()
    {
        if (_workspaceError != null) yield break;
        yield return new("cmd:save-workspace", "Save current workspace", "Capture app windows and their positions", "Tools", "\uE74E");
        foreach (var workspace in _workspaces.Items)
            yield return new(workspace.Key, workspace.Name, workspace.Description(_profile.PulsePrivate),
                "Workspaces", "\uE7F4", Updated: workspace.Saved);
    }

    private void UpdateWorkspaceStatus()
    {
        WorkspaceInfo.Visibility = _scope == "Workspaces" && _workspaces.Items.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        UndoLayout.Visibility = WorkspaceRestore.CanUndo ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceHelp.Text = _workspaceMessage ?? WorkspaceRestore.LastResult ??
            "Select a layout to restore it. Use the … menu to rename, update or remove it.";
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
            else if (previous?.Windows.Any(w => w.App == ChromeProfiles.Browser) == true)
                await AppCatalog.GetAsync(_stop.Token);
            if (_closed) return;
            var choices = _profile.PulsePrivate ? [] : _snapshot.Agents
                .Where(a => _profile.PulseThreads.Contains(a.Id))
                .Select(a => new ThreadChoice(a.Id, a.Name, a.Updated)).ToArray();
            var editor = new WorkspaceEditor(this, live, previous, capture, _profile.PulsePrivate, choices);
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
            AgentFocus.Updated(workspace.Id, workspace);
            FocusChanged?.Invoke();
            _workspaceMessage = $"Saved “{workspace.Name}”. Select it to restore, or use … to make changes.";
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
        Add("Restore workspace", () => RestoreWorkspace(workspace));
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

    private async void RestoreWorkspace(Workspace? workspace)
    {
        if (_closed || _busy) return;
        _busy = true;
        IsHitTestVisible = false;
        Feedback.Text = workspace == null ? "Undoing restore…" : "Restoring windows…";
        try
        {
            var result = workspace == null
                ? await WorkspaceRestore.Undo(_stop.Token)
                : await WorkspaceRestore.Restore(workspace, _stop.Token);
            if (_closed) return;
            if (workspace != null && result.Restored != 0 && !_readOnly) Store(_library.Used(workspace.Key));
            _workspaceMessage = result.Summary;
            string? open = null;
            if (result.LayoutApplied)
            {
                open = AgentFocus.OnRestore(workspace, result.Restored == result.Total, _profile, _snapshot);
                FocusChanged?.Invoke();
            }
            if (result.Restored < result.Total)
            {
                Choose("Workspaces");
                Activate();
                Notice(result.Missing == 0 ? result.Summary :
                    workspace?.Reopen == false ? "Use … → Rename or edit to enable reopening missing apps." :
                    "Open the missing app or profile manually, then try again.");
            }
            else
            {
                Close();
                string message = result.Summary;
                if (workspace?.OpenThreadId != null && (open == null || !CodexLink.Open(open)))
                    message += " · Conversation not opened";
                Restored?.Invoke(message);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or
                                   ArgumentException or IOException or COMException or Win32Exception)
        {
            Notice("Could not verify the whole layout. Check open windows and displays.");
            UpdateWorkspaceStatus();
        }
        finally
        {
            _busy = false;
            IsHitTestVisible = true;
        }
    }
}
