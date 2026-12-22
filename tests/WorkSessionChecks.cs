using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Daybreak;

internal static class WorkSessionChecks
{
    internal static async Task Run(Action<bool, string> expect)
    {
        var presets = WorkProfile.Defaults;
        var coding = presets[0];
        var gaming = presets[1];
        var deep = presets[2];
        var calls = new List<string>();
        var session = new WorkSession(profile =>
        {
            calls.Add(profile?.Name ?? "reset");
            return new WorkPriorityResult(0, 0, 0, 0);
        });
        int notifications = 0;
        session.Changed = () => notifications++;
        Task<string> Restore(WorkProfile? link, bool complete = true, bool layout = true, bool project = false, bool skip = false) =>
            session.OnRestoreAsync(link, false, complete, layout, project, skip);
        Task<string> Undo(bool moved = true) => session.OnRestoreAsync(null, true, moved, moved, false, false);

        expect(session.Active == null && !session.PauseWeather && session.PulseSeconds == 5 &&
            session.MeterSeconds == 2, "no implicit work profile");
        await Restore(null);
        await Restore(gaming, complete: false);
        await Restore(gaming, skip: true);
        await Restore(gaming, layout: false);
        expect(calls.Count == 0, "unlinked, partial, layout-only and no-op restores do not apply a profile");
        await Restore(gaming);
        expect(session.Active == gaming && session.PauseWeather && session.PulseSeconds == 30 && session.MeterSeconds == 10,
            "a completed restore applies all work settings");
        await Undo(false);
        expect(session.Active == gaming, "no moves leave the undo slot intact");
        await Restore(deep, complete: false, layout: false);
        await Undo();
        expect(session.Active == null && notifications == 2, "undo restores the original unprofiled state once");
        await Undo();
        expect(notifications == 2, "repeated undo cannot change work settings");
        await session.SetAsync(coding);
        await Restore(gaming);
        await Undo();
        expect(session.Active == coding, "layout undo reinstates the previous profile");
        await Restore(gaming);
        await Restore(deep, complete: false);
        await Undo();
        expect(session.Active == gaming, "new partial layout cannot retain the older profile undo");
        await Restore(coding);
        await session.SetAsync(deep);
        await Undo();
        expect(session.Active == deep, "manual choices take precedence over earlier layout undo");
        await Restore(coding);
        await Restore(gaming, layout: false, project: true);
        await Undo();
        expect(session.Active == gaming, "items-only project profiles supersede an older layout change");
        await Restore(deep);
        session.ForgetProfile(gaming.Id);
        await Undo();
        expect(session.Active == deep, "undo cannot activate a deleted profile");
        await Restore(coding);
        await Restore(null);
        await Undo();
        expect(session.Active == coding, "unlinked restore and its undo leave the current profile alone");
        await session.SetAsync(null);
        expect(session.Active == null && !session.PauseWeather && session.MeterSeconds == 2 && notifications == calls.Count,
            "reset clears the active work settings");
        await session.SetAsync(coding);
        int changes = calls.Count;
        var renamed = new WorkspaceStore().PutProfile(coding with { Name = "Development", MeterSeconds = 10 });
        session.ReconcileNames(renamed);
        expect(session.Active?.Name == "Development" && session.MeterSeconds == 2 && calls.Count == changes,
            "a profile rename updates the current label without applying new settings");
        await Restore(deep);
        session.ReconcileNames(renamed.PutProfile(coding with { Name = "Projects" }));
        await Undo();
        expect(session.Active?.Name == "Projects" && session.MeterSeconds == 2, "undo restores settings with current profile name");
        await session.SetAsync(null);
        session.Shutdown();
        await Restore(gaming);
        expect(session.Active == null, "shutdown prevents a late apply");

        var pending = new WorkSession(profile => profile == null ? new(0, 0, 1, 0) : new(1, 2, 0, 1));
        string report = await pending.SetAsync(coding);
        expect(report.Contains("1 lowered") && report.Contains("2 skipped") && report.Contains("pending") &&
            pending.Pending == 1, "partial changes are visible and retriable");
        await pending.SetAsync(null);
        expect(pending.Pending == 0, "retry clears the pending indicator");
        var now = DateTimeOffset.UtcNow;
        foreach (var seconds in new[] { 2, 5, 10, 15, 30 })
        {
            var next = now.AddSeconds(seconds);
            expect(!WorkSession.Due(now, next, seconds) && !WorkSession.Due(next.AddSeconds(-1), next, seconds) &&
                WorkSession.Due(next, next, seconds), "profile clock waits for the requested interval");
        }
        expect(WorkSession.Due(now, now.AddMinutes(1), 30), "recover from a clock change");
    }
}
