using System;
using System.Linq;

namespace Daybreak;

internal static class TaskbarGuardChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        expect(TaskbarGuardLink.VisibleHeight(52, 0, 52) && TaskbarGuardLink.VisibleHeight(6, 6, 6) &&
            TaskbarGuardLink.VisibleHeight(8, 8, 8) && !TaskbarGuardLink.VisibleHeight(6, 0, 6) &&
            !TaskbarGuardLink.VisibleHeight(6, 7, 6) && !TaskbarGuardLink.VisibleHeight(6, 6, 3) &&
            !TaskbarGuardLink.VisibleHeight(3, 3, 3) && !TaskbarGuardLink.VisibleHeight(52, 0, 1),
            "guard accepts only a full bar or an explicitly marked, completely visible reveal strip");
        expect(TaskbarGuard.Run(["--taskbar-guard"]) != 0 &&
            TaskbarGuard.Run(["--taskbar-guard", "invalid", "1"]) != 0 &&
            TaskbarGuard.Run(["--taskbar-guard", Guid.NewGuid().ToString("N"), Environment.ProcessId.ToString()]) != 0,
            "direct or malformed guard invocation cannot affect Windows");
        expect(!TaskbarGuardLink.ValidBars([]) && !TaskbarGuardLink.ValidBars([0]) &&
            !TaskbarGuardLink.ValidBars([10, 10]) && TaskbarGuardLink.ValidBars([10, 20]) &&
            !TaskbarGuardLink.ValidBars(Enumerable.Range(1, TaskbarGuardLink.MaxDisplays + 1).Select(i => (nint)i).ToArray()),
            "require a bounded set of unique replacement handles");
        expect(TaskbarGuardLink.TimedOut(100, 0) && TaskbarGuardLink.TimedOut(100, 101) &&
            !TaskbarGuardLink.TimedOut(9000, 1001) && TaskbarGuardLink.TimedOut(9000, 1000),
            "an expired, absent or invalid UI heartbeat requests recovery");
        if (!OperatingSystem.IsWindows()) return;

        // Exercise only anonymous test identities. No shell access or child processes.
        string id = Guid.NewGuid().ToString("N");
        using var parent = new TaskbarGuardLink(id, true);
        using var child = new TaskbarGuardLink(id, false);
        parent.ChildId = 91;
        expect(child.ChildId == 91 && !child.Stop && child.ReadBars().Length == 0 &&
            parent.Publish([10, 20]) && child.ReadBars().SequenceEqual(new nint[] { 10, 20 }),
            "guard sees the owner's replacement displays");
        child.State = TaskbarGuardLink.Ready;
        child.Track(0, 100);
        expect(parent.Publish([10]) && child.ReadBars().SequenceEqual(new nint[] { 10 }) &&
            parent.At(0) == 100 && parent.State == TaskbarGuardLink.Ready,
            "display removal preserves the recovery record for original windows");
        expect(!parent.Publish([]) && child.Stop, "losing the sole replacement requests restoration");
        child.State = TaskbarGuardLink.Releasing;
        expect(parent.State == TaskbarGuardLink.Releasing, "cleanup signal reaches the tray before release");
    }
}
