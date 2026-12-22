using System;
using System.Collections.Generic;
using System.IO;

namespace Daybreak;

internal static class TaskbarSessionChecks
{
    private const string Record = """{"version":1,"previousAutoHide":false}""";

    private enum Outcome { Confirmed, Rejected, Unconfirmed }

    private sealed class FakeTaskbar : ITaskbarState
    {
        internal bool Hidden;
        public TaskbarEdge Edge { get; set; } = TaskbarEdge.Bottom;
        internal bool Readable = true;
        internal int Reads;
        internal readonly List<bool> Requests = [];
        internal Outcome Next;
        internal Action? BeforeWrite;

        public bool? ReadAutoHide()
        {
            Reads++;
            return Readable ? Hidden : null;
        }

        public bool SetAutoHide(bool enabled)
        {
            BeforeWrite?.Invoke();
            Requests.Add(enabled);
            var outcome = Next;
            Next = Outcome.Confirmed;
            // Windows can apply a request even when the follow-up verification fails.
            if (outcome != Outcome.Rejected) Hidden = enabled;
            return outcome == Outcome.Confirmed;
        }
    }

    internal static void Run(string folder, Action<bool, string> expect)
    {
        string root = Directory.CreateDirectory(Path.Combine(folder, "taskbar-" + Guid.NewGuid().ToString("N"))).FullName;
        string marker = Path.Combine(root, TaskbarSession.FileName);
        string blocked = Path.Combine(root, "not-a-directory");
        bool Recorded() => File.Exists(marker) && File.ReadAllText(marker) == Record;
        static bool UnexpectedPrompt() => throw new InvalidOperationException("Unexpected taskbar recovery prompt.");

        try
        {
            var windows = new FakeTaskbar { BeforeWrite = () => expect(Recorded(), "persist recovery before a taskbar write") };
            var session = new TaskbarSession(windows, root);
            expect(!session.Active && !session.RecoveryPending && !session.ChangedInWindows() &&
                session.Recover(UnexpectedPrompt) == null && session.Release() == null &&
                windows.Reads == 0 && windows.Requests.Count == 0, "taskbar management is inert before opt-in");
            expect(session.Enable() == null && session.Active && windows.Hidden && Recorded() &&
                !session.RecoveryPending, "enable auto-hide and own the restore marker");
            expect(session.Enable() == null && session.Recover(UnexpectedPrompt) == null &&
                windows.Requests is [true] && Recorded(), "rebuilding the toolbar keeps the original session");
            expect(session.Release() == null && session.Release() == null && !session.Active && !windows.Hidden &&
                windows.Requests is [true, false] && !File.Exists(marker), "restore exactly once when opting out");
            expect(session.Enable() == null && session.Release() == null && windows.Requests is [true, false, true, false],
                "a later opt-in starts a fresh session");

            windows = new FakeTaskbar { Hidden = true };
            session = new TaskbarSession(windows, root);
            expect(!session.Status.CanChange(false) && session.Status.CanChange(true) &&
                session.Status.Description(false).Contains("already") && session.Status.MenuText(false).Contains("on in Windows"),
                "Windows-owned auto-hide is identified and cannot be accidentally toggled off");
            expect(session.Enable() == null && session.Active && session.Release() == null &&
                session.Enable() == null && session.Release() == null && windows.Hidden &&
                windows.Requests.Count == 0 && !File.Exists(marker), "pre-existing auto-hide remains user-owned on re-entry");

            windows.Hidden = false;
            expect(session.Enable() == null && !session.ChangedInWindows(), "observe the opted-in taskbar state");
            windows.Hidden = false;
            expect(session.ChangedInWindows() && session.Enable() == null && !windows.Hidden &&
                session.Release() == null && windows.Requests is [true] && !File.Exists(marker),
                "respect an external override during refresh and release");

            File.WriteAllText(blocked, "fixture");
            windows = new FakeTaskbar();
            expect(new TaskbarSession(windows, blocked).Enable() != null && windows.Requests.Count == 0 &&
                File.ReadAllText(blocked) == "fixture", "failed recovery storage prevents changing Windows");
            windows.Readable = false;
            session = new TaskbarSession(windows, root);
            expect(!session.Status.CanChange(false) && session.Status.CanChange(true),
                "unknown Windows setting allows opting out only");
            expect(session.Enable() != null && !session.Active && windows.Requests.Count == 0 && !File.Exists(marker),
                "an unknown original preference cannot be changed");
            windows.Readable = true;
            windows.Next = Outcome.Rejected;
            windows.Edge = TaskbarEdge.Left;
            expect(session.Status.Description(false).Contains("left") && session.Status.CanChange(false),
                "sidebar position guidance is advisory for Windows builds that support the feature");
            string? rejected = session.Enable();
            expect(rejected != null && rejected.Contains("left") && rejected.Contains("bottom") &&
                rejected.Contains("unchanged") && !session.Active && !windows.Hidden && windows.Requests is [true] &&
                !File.Exists(marker), "rejected enable needs no compensating write");
            foreach (var edge in new[] { TaskbarEdge.Right, TaskbarEdge.Top })
                expect(new TaskbarStatus(false, edge).Rejected.Contains(edge.ToString().ToLowerInvariant()),
                    "failed toggle names the actual Windows edge");
            expect(!new TaskbarStatus(false, TaskbarEdge.Bottom).Rejected.Contains("bottom"),
                "no incorrect move-to-bottom warning for an already bottom-positioned taskbar");

            windows = new FakeTaskbar { Next = Outcome.Unconfirmed };
            session = new TaskbarSession(windows, root);
            expect(session.Enable() != null && !session.Active && !windows.Hidden && windows.Requests is [true, false] &&
                !File.Exists(marker), "undo an unconfirmed enable that actually took effect");

            windows = new FakeTaskbar { Next = Outcome.Unconfirmed };
            windows.BeforeWrite = () => windows.Readable = false;
            session = new TaskbarSession(windows, root);
            expect(session.Enable() != null && !session.Active && Recorded() && windows.Hidden && windows.Requests is [true],
                "keep recovery when the result of an unconfirmed enable cannot be read");
            windows.BeforeWrite = null;
            windows.Readable = true;
            expect(session.Enable() == null && session.Active && windows.Requests is [true] && Recorded(),
                "already-on retry retains ownership after failed rollback");
            windows.Readable = false;
            expect(!session.ChangedInWindows() && session.Release() != null && Recorded() && windows.Requests is [true],
                "an unavailable read is neither an override nor a successful restore");
            windows.Readable = true;
            windows.Next = Outcome.Unconfirmed;
            expect(session.Release() != null && Recorded() && !windows.Hidden, "keep the marker after unconfirmed restore");
            expect(session.Release() == null && windows.Requests is [true, false] && !File.Exists(marker),
                "retry verifies an applied restore without another write");

            windows = new FakeTaskbar();
            session = new TaskbarSession(windows, root);
            expect(session.Enable() == null, "prepare failed restore");
            windows.Next = Outcome.Rejected;
            expect(session.Release() != null && windows.Hidden && Recorded(), "failed restore survives restart");
            var restart = new TaskbarSession(windows, root);
            expect(restart.RecoveryPending && restart.Enable() != null && Recorded() && windows.Requests is [true, false],
                "a fresh session cannot overwrite pending recovery");
            windows.Readable = false;
            expect(restart.Recover(UnexpectedPrompt) != null && restart.RecoveryPending && Recorded(),
                "do not prompt when Windows cannot report the current setting");
            windows.Readable = true;
            int prompts = 0;
            expect(restart.Recover(() => { prompts++; return true; }) == null && !windows.Hidden &&
                restart.Recover(UnexpectedPrompt) == null && !restart.RecoveryPending && prompts == 1 &&
                windows.Requests is [true, false, false], "approved recovery restores once and consumes the marker");

            windows = new FakeTaskbar { Hidden = true };
            File.WriteAllText(marker, Record);
            session = new TaskbarSession(windows, root);
            expect(session.Recover(() => { prompts++; return false; }) == null && prompts == 2 &&
                session.Recover(UnexpectedPrompt) == null && windows.Hidden && windows.Requests.Count == 0 &&
                !File.Exists(marker), "declining recovery keeps auto-hide and prevents another prompt");
            File.WriteAllText(marker, Record);
            windows.Hidden = false;
            expect(session.Recover(UnexpectedPrompt) == null && !File.Exists(marker) && windows.Requests.Count == 0,
                "a setting restored outside Daybreak needs no confirmation or write");
            File.WriteAllText(marker, Record);
            windows.Hidden = true;
            expect(session.Recover(() => { windows.Hidden = false; return true; }) == null &&
                windows.Requests.Count == 0 && !File.Exists(marker), "respect a manual restore while confirmation is open");

            File.WriteAllText(marker, Record);
            windows.Hidden = true;
            windows.Next = Outcome.Rejected;
            expect(session.Recover(() => true) != null && Recorded() && windows.Hidden && windows.Requests is [false],
                "failed approved recovery preserves the record");
            expect(session.Release() == null && !windows.Hidden && !File.Exists(marker) && windows.Requests is [false, false],
                "release can retry the approved restoration");

            expect(session.Enable() == null, "prepare a changed marker during an active session");
            File.WriteAllText(marker, "foreign");
            expect(session.Release() != null && File.ReadAllText(marker) == "foreign",
                "cleanup never deletes a marker replaced by another writer");

            windows = new FakeTaskbar { Hidden = true };
            foreach (string foreign in new[] { "{", Record.Replace("1", "2"), Record.Replace("false", "true ") })
            {
                File.WriteAllText(marker, foreign);
                session = new TaskbarSession(windows, root);
                expect(session.Recover(UnexpectedPrompt) != null && session.Enable() != null && session.Release() == null &&
                    session.RecoveryPending && windows.Requests.Count == 0 && windows.Hidden &&
                    File.ReadAllText(marker) == foreign, "preserve damaged and foreign markers, including same-length records");
            }
        }
        finally
        {
            File.Delete(marker);
            File.Delete(blocked);
            Directory.Delete(root);
        }
    }
}
