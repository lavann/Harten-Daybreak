using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Interop;

namespace Daybreak;

internal sealed partial class CommandBar
{
    private SnapSession? _arrange;
    internal Action<bool, bool>? SaveDrag { get; set; }
    internal Action<string>? ReportSnap { get; set; }

    private void ConfigureArrange()
    {
        _arrange?.Dispose();
        if (_closing) return;
        _arrange = new SnapSession(Arrangeable, WorkspaceWindows.Screens, text => ReportSnap?.Invoke(text));
        _arrange.Closed = DelayHide;
        _arrange.SaveEdge = (enabled, sides) => SaveDrag?.Invoke(enabled, sides);
        RestoreSnapSetting();
    }

    internal void RestoreSnapSetting() => _arrange?.EnableEdge(_profile.ShiftSnap, sides: _profile.SnapSidesWithoutShift);

    internal void ShowArrange() => Queue("arrange");

    private IReadOnlyList<ArrangeItem> Arrangeable()
    {
        var result = new List<ArrangeItem>();
        if (_closing) return result;
        var groups = _groups;
        if (!ShowAppLists && _profile.ShowRunningApps && _arrange?.EdgeEnabled == true)
        {
            // During a title-bar drag the auto-hidden sidebar may have
            // released its cache. Keep background scans paused otherwise.
            try
            {
                var privacy = _profile.PrivateWindows;
                groups = SwitchList.Build(WorkspaceWindows.CaptureForSwitching(privacy), WorkspaceWindows.Foreground, privacy);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { groups = []; }
        }
        foreach (var group in groups)
        {
            foreach (var row in group.Windows)
            {
                // Use the switcher's privacy-filtered label. Never save the window title.
                string detail = row.Title == group.Name || row.Title.Length == 0 ? row.Info.State : row.Title;
                result.Add(new ArrangeItem(row.Info.SessionKey, group.Name, detail, row.Handle,
                    () => !_closing && _profile.ShowRunningApps && WorkspaceWindows.CanArrange(row)));
            }
        }
        // The ordinary external window scan deliberately excludes all Daybreak surfaces.
        // Admit just these modeless tools, never bars, popups or modal editors.
        foreach (Window view in Application.Current.Windows)
        {
            if (view.Owner is ShellHome || view.Owner?.Owner is ShellHome) continue;
            string? label = view switch
            {
                FilesWindow => "Daybreak Files",
                DiskWindow => "Disk usage",
                FolderSearchWindow => "Search in folder",
                ControlCentre => "Control Centre",
                TaskManagerWindow => "Daybreak Task Manager",
                ProjectCentre => "Project Centre",
                AttentionDetails => "My Attention",
                _ => null
            };
            if (label != null && view.IsVisible && view.IsEnabled)
                result.Add(ArrangeItem.Owned(view, label, () => !_closing && view.IsVisible));
        }
        return result;
    }

    private void OpenArrange(string? device = null, nint preferred = 0)
    {
        if (_closing || AllowPanelOpening?.Invoke() == false) return;
        ClosePanel();
        Reveal(true);
        ResumeSwitching();
        RefreshRunningApps();
        _arrange?.Show(preferred != 0 ? preferred : ExternalWindow(), device);
        if (!_profile.ShowRunningApps && _arrange?.Panel != null)
            _arrange.Panel.Status.Text = "Enable running apps in Settings to include other Windows applications.";
    }
}

internal sealed partial class ShellHome
{
    private SnapSession? _arrange;
    internal ArrangeWindow? ArrangePanel => _arrange?.Panel;

    private IReadOnlyList<ArrangeItem> Arrangeable()
    {
        var result = new List<ArrangeItem>();
        if (_closing) return result;
        if (_apps is { } apps)
        {
            foreach (var row in apps.Arrangeable())
            {
                result.Add(new ArrangeItem($"app:{row.Pid}:{row.Handle}", row.Name, "Windows app", row.Handle,
                    () => !_closing && apps.CanArrange(row.Key, row.Handle, row.Pid)));
            }
        }
        if (_replacement && ReplacementActive)
        {
            var rows = InstalledWindows.ToDictionary(InstalledKey);
            foreach (var target in InstalledTargets())
                if (rows.TryGetValue(target.Key, out var row))
                    result.Add(new ArrangeItem(target.Key, target.Name, target.State, row.Handle,
                        () => !_closing && ReplacementActive && IsInstalledTarget(row)));
        }
        foreach (var (key, tool) in _tools)
        {
            result.Add(ArrangeItem.Owned(tool, ToolName(key),
                () => !_closing && ReferenceEquals(Tool(key), tool), () => OpenTool(key)));
            if (tool is FilesWindow)
                foreach (Window child in tool.OwnedWindows)
                    if (child is DiskWindow or FolderSearchWindow && child.IsVisible && child.IsEnabled)
                        result.Add(ArrangeItem.Owned(child, child is DiskWindow ? "Disk usage" : "Search in folder",
                            () => !_closing && child.IsVisible && child.Owner == tool && ReferenceEquals(Tool(key), tool)));
        }
        return result;
    }

    private SnapSession ShellArrange() => _arrange ??= new SnapSession(Arrangeable, ArrangeScreens,
        message => PostShellNotice("arrange", "Arrange windows", message), _trial);

    private void OpenArrange(string? device = null)
    {
        if (_closing) return;
        CloseTray();
        CloseStart();
        var session = ShellArrange();
        nint preferred = WorkspaceWindows.Foreground;
        if (_front != null)
        {
            if (Tool(_front) is { } tool) preferred = new WindowInteropHelper(tool).Handle;
            else if (_apps != null) preferred = _apps.Arrangeable().FirstOrDefault(a => a.Key == _front).Handle;
            else if (_replacement) preferred = InstalledWindows.FirstOrDefault(row => InstalledKey(row) == _front)?.Handle ?? preferred;
        }
        session.Show(preferred, device);
    }

    private void DisposeArrange()
    {
        _arrange?.Dispose();
        _arrange = null;
    }

    // Only trial-owned apps are recovered automatically. Never reposition
    // other desktop apps just because a display was unplugged.
    private async void RecoverDetachedApps()
    {
        if (!_trial || _closing || _apps == null) return;
        var screens = ArrangeScreens();
        if (screens.Count == 0) return;
        foreach (var row in _apps.Arrangeable())
        {
            bool Owns() => !_closing && _apps.CanArrange(row.Key, row.Handle, row.Pid);
            if (WindowPlacement.Inspect(row.Handle, Owns) is not { State: "Normal" } pose) continue;
            var rect = pose.Bounds;
            if (screens.Any(s => Math.Min(s.Area.Right, rect.Right) - Math.Max(s.Area.Left, rect.Left) >= 48 &&
                rect.Top >= s.Area.Top - 10 && rect.Top + 30 <= s.Area.Bottom)) continue;
            var nearest = SnapLayout.Current(rect, screens);
            await WindowPlacement.ApplyAsync(row.Handle, Owns, SnapLayout.Fit(rect, nearest.Area), "Normal");
            if (_closing || !ReferenceEquals(screens, ArrangeScreens())) return;
        }
        _arrange?.Panel?.Refresh();
    }
}
