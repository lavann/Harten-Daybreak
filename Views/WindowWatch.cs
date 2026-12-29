using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Threading;

namespace Daybreak;

// One watch per visible window list. Coalesce events from the first change,
// rather than postponing indefinitely during a burst of window messages.
internal sealed class WindowWatch : IDisposable
{
    private readonly WindowSignals _signals;
    private readonly Action _refresh;
    private readonly DispatcherTimer _batch = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly DispatcherTimer _safety = new(DispatcherPriority.Background);
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private bool _closed, _busy;
    private bool _pending;
    private long _started;
    private long _events, _scans, _updates, _checks;
    private double _lastMs;

    internal WindowWatch(Action refresh)
    {
        _refresh = refresh;
        _batch.Tick += Batch;
        _safety.Tick += Safety;
        _signals = new WindowSignals(Changed);
        _safety.Interval = Interval;
        _dispatcher.ShutdownStarted += Shutdown;
        _safety.Start();
    }

    internal bool Listening => _signals.Listening;
    private TimeSpan Interval => TimeSpan.FromSeconds(Listening ? 30 : 1);
    internal long Scans => _scans;
    internal string Summary => (Listening ? "Windows events" : "Polling fallback") +
        $"   ·   {_events:N0} signals   ·   {_scans:N0} scans   ·   {_updates:N0} changes" +
        $"   ·   {_checks:N0} scheduled checks   ·   last scan and update {_lastMs:N1} ms";

    private void Changed()
    {
        _events++;
        Request();
    }

    internal void Request()
    {
        if (_closed || _pending) return;
        _pending = true;
        if (!_busy) _batch.Start();
    }

    private void Batch(object? sender, EventArgs e)
    {
        _batch.Stop();
        _pending = false;
        if (!_closed) _refresh();
    }

    private void Safety(object? sender, EventArgs e)
    {
        if (_closed || _busy || _pending) return;
        _safety.Interval = Interval;
        _checks++;
        _refresh();
    }

    internal void Retry()
    {
        if (!_closed) _safety.Interval = TimeSpan.FromSeconds(1);
    }

    internal void Begin(bool privacy)
    {
        _signals.Private = privacy;
        _signals.Scanning = true;
        _batch.Stop();
        _pending = false;
        _busy = true;
        _started = Stopwatch.GetTimestamp();
        _scans++;
    }

    internal void End(IReadOnlyList<SwitchGroup> groups, bool changed)
    {
        _busy = false;
        if (_closed) return;
        if (changed) _updates++;
        _signals.Track(groups);
        _signals.Scanning = false;
        _lastMs = Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
        if (_pending) _batch.Start();
    }

    private void Shutdown(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        if (_closed) return;
        _closed = true;
        _dispatcher.ShutdownStarted -= Shutdown;
        _batch.Stop();
        _safety.Stop();
        _signals.Dispose();
    }
}
