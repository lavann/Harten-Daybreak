using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class ShellHome
{
    private DispatcherTimer? _installedClock;
    private IReadOnlyList<SwitchGroup> _installedGroups = [];
    private readonly HashSet<string> _installedPins = new(StringComparer.Ordinal);
    private nint _installedFront;
    private bool _installedBusy, _installedPrivate;
    private bool InstalledReady => _replacement && !_closing && ReplacementActive;
    internal IReadOnlyList<LiveWindow> InstalledWindows { get; private set; } = [];
    private SwitchIcons InstalledIcons { get; set; } = new();
    partial void InstalledWindowsChanged();
    partial void InstalledPinChanged(InstalledApp app, bool pinned);

    private void InitInstalledApps()
    {
        if (!_replacement || _closing || _installedClock != null) return;
        _installedClock = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _installedClock.Tick += (_, _) => RefreshInstalledApps();
        _installedClock.Start();
        RefreshInstalledApps();
    }

    private void DisposeInstalledApps()
    {
        _installedClock?.Stop();
        _installedClock = null;
        _installedPins.Clear();
        ClearInstalledWindows();
    }

    private void ClearInstalledWindows()
    {
        if (InstalledWindows.Count == 0) return;
        _installedGroups = [];
        InstalledWindows = [];
        InstalledIcons = new();
        _installedFront = 0;
        InstalledWindowsChanged();
    }

    internal async void RefreshInstalledApps()
    {
        if (_installedClock is not { } clock || _closing) return;
        bool privacy = _shellEvents.Private;
        if (!InstalledReady || privacy != _installedPrivate) ClearInstalledWindows();
        _installedPrivate = privacy;
        if (_installedBusy || !InstalledReady) return;
        _installedBusy = true;
        var prior = _installedGroups;
        var icons = InstalledIcons;
        try
        {
            var result = await Task.Run(() =>
            {
                var captured = WorkspaceWindows.CaptureInstalled(privacy);
                var groups = SwitchList.Build(captured, WorkspaceWindows.Foreground, privacy, prior);
                return (Groups: groups, Icons: SwitchIcons.Capture(groups, icons));
            });
            if (clock != _installedClock || !InstalledReady || privacy != _shellEvents.Private) return;
            var rows = result.Groups.SelectMany(group => group.Windows).ToArray();
            nint foreground = WorkspaceWindows.Foreground;
            bool changed = _installedFront != foreground || !InstalledWindows.SequenceEqual(rows);
            _installedGroups = result.Groups;
            _installedFront = foreground;
            InstalledWindows = rows;
            InstalledIcons = result.Icons;
            if (changed) InstalledWindowsChanged();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The desktop can become temporarily inaccessible during lock or sign-out.
            if (clock == _installedClock) ClearInstalledWindows();
        }
        finally { _installedBusy = false; }
    }

    private static string InstalledKey(LiveWindow row) => InstalledShell.Key(row);

    private IEnumerable<ShellTarget> InstalledTargets()
    {
        if (!InstalledReady) yield break;
        nint foreground = WorkspaceWindows.Foreground;
        foreach (var group in _installedGroups)
        {
            for (int i = 0; i < group.Windows.Count; i++)
            {
                var row = group.Windows[i];
                string state = row.Info.State == "Minimized" ? "Minimised" :
                    row.Handle == foreground ? "Active" : row.Info.State == "Maximized" ? "Maximised" : "Open";
                string name = group.Name;
                if (_shellEvents.Private)
                {
                    if (group.Windows.Count > 1) name += " · " + group.WindowNumbers[i];
                }
                else if (row.Title != group.Name) name += " · " + row.Title;
                yield return new(InstalledKey(row), name, state, row.Handle, row.ProcessId, null);
            }
        }
    }

    private LiveWindow? ResolveInstalled(ShellTarget target) => InstalledReady && target.Tool == null
        ? InstalledShell.Resolve(InstalledWindows, target.Key, target.Handle, target.Pid) : null;

    private bool IsInstalledTarget(ShellTarget target) =>
        ResolveInstalled(target) is { } row && WorkspaceWindows.CanSwitchInstalled(row);

    private bool IsInstalledTarget(LiveWindow row) => InstalledReady &&
        InstalledShell.Resolve(InstalledWindows, InstalledKey(row), row.Handle, row.ProcessId) != null &&
        WorkspaceWindows.CanArrangeInstalled(row);

    private async Task<bool> ActivateInstalled(ShellTarget target)
    {
        bool success = ResolveInstalled(target) is { } row &&
            await WorkspaceWindows.ActivateInstalledAsync(row, () => InstalledReady);
        if (!success && InstalledReady) ShowAppNotice("Windows couldn’t switch to that window.");
        RefreshInstalledApps();
        return success;
    }

    private bool MinimiseInstalled(ShellTarget target)
    {
        bool success = ResolveInstalled(target) is { } row && WorkspaceWindows.MinimiseInstalled(row);
        if (!success && InstalledReady) ShowAppNotice("Windows couldn’t minimise that window.");
        RefreshInstalledApps();
        return success;
    }

    private bool CloseInstalled(ShellTarget target)
    {
        bool success = ResolveInstalled(target) is { } row && WorkspaceWindows.RequestCloseInstalled(row);
        if (!success && InstalledReady) ShowAppNotice("Windows couldn’t ask that window to close.");
        RefreshInstalledApps();
        return success;
    }

    private Window CreateInstalledWindow() => new ShellInstalledView(_installedPins, LaunchInstalled,
        (app, pinned) => InstalledPinChanged(app, pinned));

    internal void OpenInstalled(string query)
    {
        if (!InstalledReady) return;
        OpenTool("apps");
        (Tool("apps") as ShellInstalledView)?.Find(query);
    }

    private bool LaunchInstalled(InstalledApp app)
    {
        if (!InstalledReady) return false;
        if (app.Id.StartsWith("system:", StringComparison.Ordinal))
            return LaunchInstalledUtility(app.Id["system:".Length..]);
        bool launched = AppCatalog.Launch(app, independent: true);
        if (launched) RefreshInstalledApps();
        return launched;
    }

    private Process? StartInstalledUtility(string id)
    {
        if (!InstalledReady) return null;
        var process = InstalledShell.LaunchUtility(id);
        if (process != null) RefreshInstalledApps();
        return process;
    }

    internal bool LaunchInstalledUtility(string id)
    {
        using var process = StartInstalledUtility(id);
        return process != null;
    }
}
