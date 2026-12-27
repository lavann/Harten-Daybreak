using System;
using System.Globalization;
using System.Linq;

namespace Daybreak;

// The sidebar follows successful restores independently of Pulse filters or work profiles.
// Retain only the two labels needed for this session and its single layout undo.
internal sealed class WorkspaceActivity
{
    private readonly record struct Label(string Id, string Name);
    private Label? _current, _beforeLayout;
    private bool _hasUndo;

    internal string? Id => _current?.Id;
    internal string? Name => _current?.Name;
    internal Action? Changed { get; set; }

    internal void FromSession(Workspace? workspace)
    {
        _beforeLayout=null;
        _hasUndo=false;
        Set(workspace==null ? null : new Label(workspace.Id, workspace.Name));
    }

    internal void OnRestore(Workspace? workspace, bool complete, bool layoutApplied, bool itemsOpened)
    {
        if (workspace == null)
        {
            if (!layoutApplied || !_hasUndo) return;
            var previous = _beforeLayout;
            _beforeLayout = null;
            _hasUndo = false;
            Set(complete ? previous : null);
            return;
        }

        if (!workspace.Valid) return;
        if (layoutApplied && workspace.Windows.Length > 0)
        {
            // Even a partial move replaces the previous layout's undo record.
            _beforeLayout = _current;
            _hasUndo = true;
        }
        else if (!itemsOpened || workspace.ProjectItems.Length == 0) return;

        // Opening project items alone leaves the most recent layout undo intact.
        if (complete) Set(new Label(workspace.Id, workspace.Name));
    }

    internal void Reconcile(WorkspaceStore store)
    {
        Label? Refresh(Label? label)
        {
            if (label == null) return null;
            var saved = store.Items.FirstOrDefault(w => string.Equals(w.Id, label.Value.Id, StringComparison.OrdinalIgnoreCase));
            return saved == null ? null : new Label(saved.Id, saved.Name);
        }
        _beforeLayout = Refresh(_beforeLayout);
        Set(Refresh(_current));
    }

    private void Set(Label? next)
    {
        if (_current == next) return;
        _current = next;
        Changed?.Invoke();
    }

    internal static string Compact(string name)
    {
        var words = name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "WS";
        if (words.Length > 2)
        {
            var labels = words.Where(w => w != "&" && !w.Equals("and", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (labels.Length >= 2) words = labels;
        }
        if (words.Length > 1)
            return string.Concat(words.Take(4).Select(word => StringInfo.GetNextTextElement(word))).ToUpperInvariant();
        var starts = StringInfo.ParseCombiningCharacters(words[0]);
        return (starts.Length <= 4 ? words[0] : words[0][..starts[3]]).ToUpperInvariant();
    }
}
