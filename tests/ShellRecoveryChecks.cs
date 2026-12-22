using System;

namespace Daybreak;

internal static class ShellRecoveryChecks
{
    internal static void Run(Action<bool,string> expect)
    {
        static LabSignal Step(ShellRecovery state, int t, bool ready = false, bool beat = false,
            bool request = false, bool exit = false) =>
            state.Observe(TimeSpan.FromSeconds(t), ready, beat, request, exit);

        var slow = new ShellRecovery();
        expect(Step(slow, 0) == LabSignal.Waiting && Step(slow, 19) == LabSignal.Waiting,
            "never enter before the shell is ready");
        expect(Step(slow, 20, ready: true) == LabSignal.FailedStart &&
            Step(slow, 21, ready: true) == LabSignal.FailedStart, "late ready cannot switch an expired trial");
        expect(Step(new(), 0, ready: true, exit: true) == LabSignal.Exited, "exit wins the startup race");
        expect(Step(new(), 1, ready: true, request: true) == LabSignal.Return, "return before entrance");
        var unready = new ShellRecovery();
        expect(Step(unready, 20, beat: true) == LabSignal.FailedStart, "heartbeat alone never grants entry");
        var normal = new ShellRecovery();
        expect(Step(normal, 4, true) == LabSignal.Enter && Step(normal, 5, true) == LabSignal.Running,
            "enter once per session");
        expect(Step(normal, 6, request: true) == LabSignal.Return &&
            Step(normal, 7, beat: true) == LabSignal.Return, "a heartbeat never cancels a return");
        var stalled = new ShellRecovery();
        Step(stalled, 0, true);
        expect(Step(stalled, 3, beat: true) == LabSignal.Running &&
            Step(stalled, 8) == LabSignal.Running && Step(stalled, 9) == LabSignal.Unresponsive,
            "lost UI heartbeat requests recovery");
        var failed = new ShellRecovery();
        Step(failed, 0, true);
        expect(Step(failed, 1, exit: true) == LabSignal.Exited, "worker exit requests immediate recovery");
        var deadline = new ShellRecovery();
        Step(deadline, 10, true);
        for (int t=11; t<190; t++)
            if (Step(deadline, t, beat:true) != LabSignal.Running) throw new InvalidOperationException("Early timeout");
        expect(Step(deadline, 190, beat:true) == LabSignal.Expired,
            "the three-minute limit applies even with a responsive UI");
    }
}
