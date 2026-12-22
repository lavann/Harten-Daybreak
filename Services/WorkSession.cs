using System;
using System.Threading.Tasks;

namespace Daybreak;

// One session follows the Daybreak process, not the lifetime of a Start menu.
// A layout undo has a paired profile only while that restore owns the change.
internal sealed class WorkSession
{
    private readonly Func<WorkProfile?, WorkPriorityResult> _change;
    private readonly Action? _shutdown;
    private WorkProfile? _before;
    private bool _hasUndo, _stopping;

    internal WorkProfile? Active { get; private set; }
    internal int Pending { get; private set; }
    internal bool Busy { get; private set; }
    internal Action? Changed { get; set; }
    internal int MeterSeconds => Active?.MeterSeconds ?? 2;
    internal int PulseSeconds => Active?.PulseSeconds ?? 5;
    internal bool PauseWeather => Active?.PauseWeather == true;

    internal WorkSession()
    {
        var priorities = new WorkPriorities();
        _change = profile => profile is { BackgroundApps.Length: > 0 }
            ? priorities.Apply(profile.BackgroundApps) : priorities.Clear();
        _shutdown = () => priorities.Shutdown();
    }

    internal WorkSession(Func<WorkProfile?, WorkPriorityResult> change) => _change = change;

    internal static bool Due(DateTimeOffset now, DateTimeOffset next, int interval) =>
        next - now <= TimeSpan.FromMilliseconds(100) || next - now > TimeSpan.FromSeconds(interval + 1);

    internal async Task<string> SetAsync(WorkProfile? profile)
    {
        if (Busy || _stopping) return "Profile change unavailable.";
        ForgetUndo();
        return await SwitchAsync(profile);
    }

    internal async Task<string> OnRestoreAsync(WorkProfile? linked, bool undo, bool complete,
        bool layoutApplied, bool itemsOpened, bool skip)
    {
        if (Busy || _stopping) return "";
        if (undo)
        {
            if (!layoutApplied || !_hasUndo) return "";
            var previous = _before;
            ForgetUndo();
            return await SwitchAsync(previous);
        }
        // Each accepted layout replaces the window undo slot, including partial
        // layouts. A failed attempt with no moves must keep the older slot intact.
        if (layoutApplied) ForgetUndo();
        if (skip || linked == null) return "";
        if (!complete || (!layoutApplied && !itemsOpened)) return "Work profile skipped";
        ForgetUndo();
        if (layoutApplied)
        {
            _before = Active;
            _hasUndo = true;
        }
        return await SwitchAsync(linked);
    }

    private void ForgetUndo()
    {
        _before = null;
        _hasUndo = false;
    }

    internal void ForgetProfile(string id)
    {
        if (string.Equals(_before?.Id, id, StringComparison.OrdinalIgnoreCase)) ForgetUndo();
    }

    // Rename the label without applying an edited profile's new settings or rules.
    internal void ReconcileNames(WorkspaceStore store)
    {
        if (_before != null && store.FindProfile(_before.Id) is { } old)
            _before = _before with { Name = old.Name };
        if (Active != null && store.FindProfile(Active.Id) is { } current && current.Name != Active.Name)
        {
            Active = Active with { Name = current.Name };
            Changed?.Invoke();
        }
    }

    private async Task<string> SwitchAsync(WorkProfile? profile)
    {
        Busy = true;
        try
        {
            var changed = await Task.Run(() => _change(profile));
            if (_stopping) return "";
            Pending = changed.Pending;
            Active = profile;
            Changed?.Invoke();
            string message = profile == null ? "Default settings restored" : $"Work profile · {profile.Name}";
            if (changed.Lowered > 0) message += $" · {changed.Lowered} lowered";
            if (changed.Restored > 0) message += $" · {changed.Restored} restored";
            if (changed.Skipped > 0) message += $" · {changed.Skipped} skipped";
            if (changed.Pending > 0) message += $" · {changed.Pending} pending. Retry Reset in Work profiles.";
            return message;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Pending = Math.Max(1, Pending);
            return "Couldn’t verify app priorities. Retry Reset in Work profiles.";
        }
        finally { Busy = false; }
    }

    internal void Shutdown()
    {
        _stopping = true;
        _shutdown?.Invoke();
    }
}
