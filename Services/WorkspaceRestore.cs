using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

internal sealed record RestoreResult(int Total, int Restored, int Missing, int Ambiguous, int Unconfirmed)
{
    // A previous restore can still be undoable when this attempt moved nothing.
    internal bool LayoutApplied { get; init; }

    internal string Summary
    {
        get
        {
            var parts = new List<string> { $"Restored {Restored} of {Total} windows" };
            if (Missing != 0) parts.Add($"{Missing} not open");
            if (Ambiguous != 0) parts.Add($"{Ambiguous} uncertain");
            if (Unconfirmed != 0) parts.Add($"{Unconfirmed} not confirmed");
            return string.Join(" · ", parts);
        }
    }
}

internal static class WorkspaceRestore
{
    private static WorkspaceWindow[] _undo = [];
    internal static bool CanUndo => _undo.Length != 0;
    internal static string? LastResult { get; private set; }

    internal static async Task<LiveWindow[]> Snapshot(CancellationToken token)
    {
        // Capture before waiting for the app catalogue or showing an editor.
        var live = WorkspaceWindows.Capture();
        await AppCatalog.GetAsync(token);
        token.ThrowIfCancellationRequested();
        return live.Select(w => w with
        {
            Info = w.Info with { CatalogId = AppCatalog.ForWindow(w.Info.AppKey)?.Id }
        }).ToArray();
    }

    internal static Task<RestoreResult> Restore(Workspace workspace, CancellationToken token, ProjectLaunch? project = null) =>
        Apply(workspace.Windows, workspace.Reopen, false, token, project ?? ProjectLaunch.Empty);

    internal static Task<RestoreResult> Undo(CancellationToken token) =>
        Apply(_undo, false, true, token, ProjectLaunch.Empty);

    internal static void Report(string message) => LastResult = message;

    // A session key is required for undo. Do not move a replacement window that
    // appeared after the original restore.
    private static int[] Resolve(WorkspaceWindow[] saved, IReadOnlyList<LiveWindow> open, bool undo)
    {
        var matches = WorkspaceLayout.Match(saved, open.Select(x => x.Info).ToArray());
        if (undo)
            for (int i = 0; i < saved.Length; i++)
                if (matches[i] >= 0 && open[matches[i]].Info.SessionKey != saved[i].SessionKey) matches[i] = -1;
        return matches;
    }

    private static async Task PrepareWindows(WorkspaceWindow[] saved, bool reopen, ProjectLaunch project, CancellationToken token)
    {
        if (reopen) await AppCatalog.GetAsync(token);
        if (project.Sent.Length != 0) await Task.Delay(350, token);
        var open = WorkspaceWindows.Capture();
        for (int attempt = 0; attempt < 12 && project.Sent.Length != 0 &&
            project.AwaitBrowser(ChromeProfiles.Missing(saved, open.Select(w => w.Info))); attempt++)
        {
            await Task.Delay(250, token);
            open = WorkspaceWindows.Capture();
        }
        var pending = new HashSet<string>();
        var models = AppCatalog.ChromeModels();
        foreach (var chosen in ChromeProfiles.Missing(saved, open.Select(w => w.Info)))
        {
            token.ThrowIfCancellationRequested();
            if (project.Requested.Any(t => ProjectLaunch.Supplies(chosen, t)))
            {
                if (project.Sent.Any(t => ProjectLaunch.Supplies(chosen, t))) pending.Add(chosen.AppKey);
                continue;
            }
            if (!reopen) continue;
            if (chosen.App == ChromeProfiles.Browser)
            {
                // Launch only the exact saved Chrome profile, never generic Chrome.
                if (WorkspaceWindows.Capture().Any(w => w.Info.AppKey == chosen.AppKey)) continue;
                if (ChromeProfiles.Open(chosen, models)) pending.Add(chosen.AppKey);
                continue;
            }
            if (chosen.CatalogId == null || AppCatalog.ForWindow(chosen.AppKey) is not { } app ||
                chosen.CatalogId != app.Id) continue;
            // Only use the Windows app catalogue for ordinary missing windows.
            if (AppCatalog.Launch(app)) pending.Add(chosen.AppKey);
        }
        // Chrome may hand off to an existing process. Wait for a stable native
        // window with the requested profile, not just any new browser process.
        var previous = new HashSet<string>();
        for (int attempt = 0; attempt < 48 && pending.Count > 0; attempt++)
        {
            await Task.Delay(250, token);
            var visible = WorkspaceWindows.Capture().Select(w => w.Info).ToArray();
            foreach (var current in visible)
                if (previous.Contains(current.SessionKey)) pending.Remove(current.AppKey);
            previous = visible.Select(x => x.SessionKey).ToHashSet();
        }
    }

    private static async Task<RestoreResult> Apply(WorkspaceWindow[] saved, bool reopen, bool undo,
        CancellationToken token, ProjectLaunch project)
    {
        if (saved.Length == 0) throw new InvalidOperationException("No layout available.");
        if (reopen || project.Requested.Length > 0) await PrepareWindows(saved, reopen, project, token);
        var screens = WorkspaceWindows.Screens();
        var current = WorkspaceWindows.Capture();
        var matches = Resolve(saved, current, undo);
        var targets = saved.Select(w => WorkspaceLayout.Map(w, screens)).ToArray();
        int missing = 0, ambiguous = 0;
        var accepted = new List<int>();
        var confirmed = new HashSet<int>();
        token.ThrowIfCancellationRequested();
        // Respect the saved front-to-back order, without closing, hiding or
        // moving unrelated windows. Windows can decline a focus change.
        for (int i = saved.Length - 1; i >= 0; i--)
        {
            if (matches[i] < 0)
            {
                if (current.Any(w => w.Info.AppKey == saved[i].AppKey)) ambiguous++;
                else missing++;
                continue;
            }
            LiveWindow window = current[matches[i]];
            if (WorkspaceWindows.Place(window, targets[i], saved[i].State)) accepted.Add(i);
        }

        if (accepted.Count > 0)
        {
            var touched = accepted.Select(i => matches[i]).ToHashSet();
            _undo = undo ? [] : current.Where((_, i) => touched.Contains(i)).Select(w => w.Info).ToArray();
            // SetWindowPlacement may complete asynchronously in another UI thread.
            // Count only observed final states rather than accepted requests.
            for (int pass = 0; pass < 6; pass++)
            {
                await Task.Delay(pass == 0 ? 110 : 170, token);
                var after = WorkspaceWindows.Capture();
                confirmed.Clear();
                foreach (int i in accepted)
                {
                    var earlier = current[matches[i]];
                    var actual = after.FirstOrDefault(w => w.Handle == earlier.Handle &&
                        w.Info.AppKey == earlier.Info.AppKey && w.Info.SessionKey == earlier.Info.SessionKey);
                    if (actual != null && AtTarget(actual.Info, saved[i].State, targets[i])) confirmed.Add(i);
                }
                if (confirmed.Count == accepted.Count && ((!reopen && project.Sent.Length == 0) || pass > 0)) break;
            }
            var visible = accepted.Where(i => confirmed.Contains(i) && saved[i].State != "Minimized").ToList();
            foreach (int i in visible) WorkspaceWindows.Raise(current[matches[i]], i == visible[^1]);
        }
        var result = new RestoreResult(saved.Length, confirmed.Count, missing, ambiguous,
            saved.Length - missing - ambiguous - confirmed.Count) { LayoutApplied = accepted.Count != 0 };
        LastResult = result.Summary;
        return result;
    }

    internal static bool AtTarget(WorkspaceWindow current, string state, WorkspaceBounds target)
    {
        var b = current.Bounds;
        return state == current.State && Math.Abs(b.Left - target.Left) <= 2 && Math.Abs(b.Top - target.Top) <= 2 &&
               Math.Abs(b.Width - target.Width) <= 2 && Math.Abs(b.Height - target.Height) <= 2;
    }
}
