using System;
using System.Linq;

namespace Daybreak;

// Focusing a layout is a view filter, never permission to read more agents.
// Selection, activity history and privacy settings remain owned by the user.
internal sealed class WorkspaceFocus
{
    internal Workspace? Current { get; private set; }
    private Workspace? _beforeRestore;

    internal void RememberLayout() => _beforeRestore = Current;

    internal void Select(Workspace? workspace) =>
        Current = workspace is { AgentIds.Length: > 0 } ? workspace : null;

    internal void Reset()
    {
        Current = null;
        _beforeRestore = null;
    }

    internal void Updated(string id, Workspace? replacement)
    {
        if (Current?.Id == id) Select(replacement);
        if (_beforeRestore?.Id == id) _beforeRestore = replacement;
    }

    // A partial restore may have an undo record, but cannot trigger navigation.
    internal string? OnRestore(Workspace? workspace, bool complete, Profile profile, PulseSnapshot all)
    {
        if (workspace == null)
        {
            Select(_beforeRestore);
            _beforeRestore = null;
            return null;
        }
        RememberLayout();
        if (!complete) return null;
        return OnProject(workspace, profile, all);
    }

    // An items-only launch changes the current focus without replacing the
    // saved undo state of the last actual window layout.
    internal string? OnProject(Workspace workspace, Profile profile, PulseSnapshot all)
    {
        Select(workspace);
        if (profile.PulsePrivate || workspace.OpenThreadId is not string id ||
            !workspace.AgentIds.Contains(id) || !profile.PulseThreads.Contains(id) ||
            AgentEntry.ConversationUrl(id) == null || all.Error != null) return null;
        return all.Agents.Any(a => a.Id == id && a.Updated != null) ? id : null;
    }

    internal PulseSnapshot Filter(Profile profile, PulseSnapshot all)
    {
        if (Current == null) return all;
        var ids = Current.AgentIds.Intersect(profile.PulseThreads, StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);
        var rows = all.Agents.Where(a => ids.Contains(a.Id)).ToArray();
        return all with
        {
            Scope = profile.PulsePrivate ? "Workspace" : Current.Name,
            Agents = rows,
            Error = ids.Count == 0 ? "No linked agents are selected in Pulse." : all.Error
        };
    }
}
