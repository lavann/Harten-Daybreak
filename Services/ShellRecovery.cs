using System;

namespace Daybreak;

// Keep release decisions independent from WPF and the visible desktop.
// Time comes from Stopwatch, including startup and UI heartbeat deadlines.
internal enum LabSignal { Waiting, Enter, Running, Return, Exited, Unresponsive, Expired, FailedStart }

internal sealed class ShellRecovery
{
    internal const int SessionSeconds = 180;
    internal const int StartSeconds = 20;
    internal const int HeartbeatSeconds = 6;
    private TimeSpan? _entered;
    private TimeSpan _lastBeat;
    private LabSignal? _terminal;

    internal LabSignal Observe(TimeSpan time, bool ready, bool heartbeat, bool requested, bool exited)
    {
        if (_terminal is { } ending) return ending;
        LabSignal Stop(LabSignal reason) { _terminal = reason; return reason; }
        if (exited) return Stop(LabSignal.Exited);
        if (requested) return Stop(LabSignal.Return);
        if (_entered is not { } entered)
        {
            if (time.TotalSeconds >= StartSeconds) return Stop(LabSignal.FailedStart);
            if (!ready) return LabSignal.Waiting;
            _entered = _lastBeat = time;
            return LabSignal.Enter;
        }
        if ((time - entered).TotalSeconds >= SessionSeconds) return Stop(LabSignal.Expired);
        if (heartbeat) _lastBeat = time;
        return (time - _lastBeat).TotalSeconds >= HeartbeatSeconds
            ? Stop(LabSignal.Unresponsive) : LabSignal.Running;
    }
}
