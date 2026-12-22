using System;

namespace Daybreak;

internal static class WorkspaceActivityChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        var area = new WorkspaceBounds(0, 0, 1200, 780);
        var window = new WorkspaceWindow("app", "Example", "session", "opaque", "display", area, area, "Normal");
        var first = new Workspace("aaaaaaaa-0000-4000-8000-000000000001", "Studio", DateTimeOffset.UnixEpoch, [window]);
        var second = first with { Id = "bbbbbbbb-0000-4000-8000-000000000002", Name = "Design review" };
        var project = first with
        {
            Id = "cccccccc-0000-4000-8000-000000000003", Name = "Example project",
            Windows = [], ProjectItems = [new("Web", "https://example.test/")]
        };
        var mixed = second with { ProjectItems = project.ProjectItems, Reopen = true };
        int changes = 0;
        var active = new WorkspaceActivity { Changed = () => changes++ };
        void Restore(Workspace item, bool complete = true, bool moved = true, bool opened = false) =>
            active.OnRestore(item, complete, moved, opened);
        void Undo(bool complete = true, bool moved = true) => active.OnRestore(null, complete, moved, false);

        expect(active.Id == null && active.Name == null, "activity starts empty");
        Restore(first, false, false);
        Restore(first, moved: false);
        Restore(project, false, false, true);
        Restore(project, moved: false);
        Restore(project.LayoutOnly());
        expect(changes == 0 && active.Id == null, "no selection from failed, empty or incomplete attempts");

        Restore(first);
        expect(active.Id == first.Id && active.Name == first.Name && changes == 1,
            "a successful layout is active even with no linked agents");
        Restore(second, false, false);
        Undo(false, false);
        expect(active.Id == first.Id && changes == 1, "failed attempts leave the displayed workspace unchanged");
        Undo();
        Undo();
        expect(active.Id == null && changes == 2, "first layout can undo to no workspace exactly once");

        Restore(project, moved: false, opened: true);
        expect(active.Id == project.Id && changes == 3, "project items alone can activate a workspace");
        Restore(mixed.LayoutOnly());
        expect(active.Id == second.Id, "layout-only restore with actual windows counts");
        Restore(first, false, false);
        Restore(first with { ProjectItems = project.ProjectItems }, moved: false, opened: true);
        Undo();
        expect(active.Id == project.Id, "an items-only launch preserves the previous layout pairing");

        Restore(first);
        Restore(second, complete: false);
        expect(active.Id == first.Id, "an incomplete layout never claims its target");
        Restore(project, moved: false, opened: true);
        Undo();
        expect(active.Id == first.Id, "an accepted partial move replaced the older undo pairing");
        Restore(second);
        Undo(complete: false);
        Undo();
        expect(active.Name == null && active.Id == null, "an incomplete applied undo clears the label and consumes the slot");

        Restore(first);
        Restore(second);
        var renamed = first with { Id = first.Id.ToUpperInvariant(), Name = "New studio" };
        var store = new WorkspaceStore { Items = [renamed, second with { Name = "Review" }] };
        int before = changes;
        active.Reconcile(store);
        active.Reconcile(store);
        expect(active.Name == "Review" && changes == before + 1, "notify once for a visible rename");
        Undo();
        expect(active.Name == renamed.Name && active.Id == renamed.Id, "undo follows a renamed prior workspace by ID");
        Restore(second);
        active.Reconcile(store.Remove(first.Id));
        Undo();
        expect(active.Id == null, "undo cannot resurrect a deleted prior workspace");

        Restore(first);
        Restore(second);
        active.Reconcile(store.Remove(second.Id));
        expect(active.Id == null, "forget the deleted current workspace");
        Undo();
        expect(active.Name == renamed.Name, "deleting the current workspace retains a surviving undo target");
        active.Reconcile(new WorkspaceStore());
        active.Reconcile(store);
        expect(active.Name == null, "reintroducing an ID cannot silently reactivate it");

        expect(WorkspaceActivity.Compact("  design   review  ") == "DR" &&
            WorkspaceActivity.Compact("One Two Three Four Five") == "OTTF", "compact initials fit the strip");
        expect(WorkspaceActivity.Compact("Product Design and Research") == "PDR" &&
            WorkspaceActivity.Compact("Plan & Review") == "PR", "leave room for meaningful initials");
        expect(WorkspaceActivity.Compact("api") == "API" && WorkspaceActivity.Compact("Code") == "CODE" &&
            WorkspaceActivity.Compact("Coding") == "COD" && WorkspaceActivity.Compact("   ") == "WS",
            "preserve short names and abbreviate long ones");
        expect(WorkspaceActivity.Compact("e\u0301quipe de test") == "E\u0301DT" &&
            WorkspaceActivity.Compact("ab👩‍💻cd") == "AB👩‍💻" &&
            WorkspaceActivity.Compact("🗺️ plans") == "🗺️P", "never split graphemes, joined emoji or variation selectors");
    }
}
