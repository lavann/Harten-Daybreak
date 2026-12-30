using System;

namespace Daybreak;

internal enum ViewActivity { Live, Idle, Covered }

// Reuse the caller's heartbeat. Only throttle presentation and sampling, never
// input, guard heartbeats, notices, or provider events.
internal sealed class RefreshSchedule
{
    private long? _last;
    private int _normal;
    private int _planned;
    internal int Seconds { get; private set; }
    internal int SampleSpacing { get; private set; }
    internal ViewActivity Activity { get; private set; }
    internal string Label => $"{Activity} · {Seconds} s";

    internal static ViewActivity Mode(bool covered, uint idleMilliseconds) =>
        covered ? ViewActivity.Covered : idleMilliseconds >= 60000 ? ViewActivity.Idle : ViewActivity.Live;

    internal bool Due(long now, int normal, ViewActivity activity)
    {
        int previous = Seconds;
        Seconds = activity switch
        {
            ViewActivity.Covered => Math.Max(12, normal * 3),
            ViewActivity.Idle => Math.Max(6, normal),
            _ => normal
        };
        Activity = activity;
        _planned = Math.Max(_planned, Seconds);
        if (_last is long last && now >= last && normal == _normal && Seconds >= previous &&
            now - last < 1000L * Seconds - 100) return false;
        // On reveal the previous gap can still be a planned slow interval.
        SampleSpacing = _planned;
        _planned = 0;
        _last = now;
        _normal = normal;
        return true;
    }

    internal void Reset()
    {
        _last = null;
        _planned = 0;
    }
}
