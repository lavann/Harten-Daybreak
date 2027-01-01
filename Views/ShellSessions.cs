using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class ShellHome
{
    private bool _restoringShellSession;

    internal ShellSession? CaptureShellSession(bool includeLook = false)
    {
        if (_closing || _restoringShellSession) return null;
        var screens = ArrangeScreens();
        if (screens.Count == 0) return null;
        var windows = new List<ShellSessionWindow>();
        FilesSession? files = null;
        void Add(string key, WindowPose pose, bool maximized = false)
        {
            var screen = SnapLayout.Current(pose.Bounds, screens);
            windows.Add(new(key, screen.Device, screen.Area, pose.Bounds, pose.State, maximized));
        }
        // Explicit slots exclude the session picker and every modal surface.
        foreach (string key in Keys.Concat(ExtraKeys.Where(k=>k is not ("sessions" or "apps" or "disk-usage" or "system-tools"))))
        {
            if (Tool(key) is not { } tool || SessionTool(key, tool).Inspect() is not { } pose) continue;
            if (tool is FilesWindow browser)
            {
                if (browser.SessionBusy || browser.CaptureSession() is not { Valid: true } tabs) continue;
                files = tabs;
            }
            Add(key, pose, pose.State == "Minimized" && _restore.GetValueOrDefault(key) == WindowState.Maximized);
        }
        if (_trial && _apps is { } apps)
        {
            foreach (var row in apps.Arrangeable())
            {
                bool Owns() => !_closing && apps.CanArrange(row.Key, row.Handle, row.Pid);
                if (WindowPlacement.Inspect(row.Handle, Owns) is { } pose) Add(row.Key, pose);
            }
        }
        var snapshot = new ShellSession(windows.OrderByDescending(w => w.Key == _front).ToArray(), files)
        {
            Look = includeLook ? new(DesktopPreferences.Shell, _shellWorkspace)
                { Pins=_pinned.Where(k=>k is not ("apps" or "system-tools")).ToArray(),Sidebar=AgentSidebarVisible,SidebarLeft=_sidebarLeft } : null
        };
        return snapshot.Valid ? snapshot : null;
    }

    private ArrangeItem SessionTool(string key, Window tool) =>
        ArrangeItem.Owned(tool, ToolName(key), () => !_closing && Tool(key) == tool, () => OpenTool(key));

    internal async Task<string> RestoreShellSessionAsync(ShellSession session, CancellationToken token = default)
    {
        if (_closing || _restoringShellSession || _arrange?.Busy == true) return "Wait for the current action to finish.";
        if (!session.Valid) return "This shell session is unavailable.";
        token.ThrowIfCancellationRequested();
        _restoringShellSession = true;
        try
        {
            int restored = 0;
            string? tabs = null;
            var skipped = new List<string>();
            if (session.Look is { } look)
            {
                DesktopPreferences.Shell = look.Preferences;
                _shellWorkspace = look.Workspace;
                if (look.Pins!=null)
                {
                    _pinned.Clear();
                    _pinned.AddRange(look.Pins.Where(k=>Keys.Contains(k)||ExtraKeys.Contains(k)||_appButtons.ContainsKey(k)));
                    _dockOrder.Clear();
                    _dockOrder.AddRange(_pinned);
                    RefreshSwitcher();
                }
                if (look.Sidebar != AgentSidebarVisible)
                {
                    _sidebarLeft = look.SidebarLeft;
                    ToggleAgentSidebar();
                }
                else SetAgentEdge(look.SidebarLeft);
                ApplyShellBarStyle();
                RefreshShellDesktop();
            }
            // The last active window is first in the template and restored last.
            // Unlisted tools, including unsaved Scratchpads, stay untouched.
            foreach (var item in session.Windows.Reverse())
            {
                token.ThrowIfCancellationRequested();
                if (_closing) return "Shell closed during restore.";
                bool confirmed = false;
                try
                {
                    if (item.External)
                        confirmed = await RestoreTrialApp(item, token);
                    else
                    {
                        var tool = Tool(item.Key);
                        if (tool is FilesWindow { SessionBusy: true } || tool is { IsEnabled: false })
                        {
                            skipped.Add(item.Name);
                            continue;
                        }
                        if (item.Key == "files" && session.Files is { } state)
                        {
                            if (tool == null)
                            {
                                var prepared = new FilesWindow(true, state.StartFolder) { SessionStart = true };
                                OpenTool("files", state.StartFolder, null, prepared);
                            }
                            else OpenTool(item.Key);
                            if (Tool(item.Key) is FilesWindow browser)
                            {
                                tabs = await browser.RestoreSessionAsync(state);
                                tool = browser;
                            }
                        }
                        else
                        {
                            OpenTool(item.Key);
                            tool = Tool(item.Key);
                        }
                        token.ThrowIfCancellationRequested();
                        if (!_closing && tool != null && Tool(item.Key) == tool)
                            confirmed = await RestoreSlot(item, SessionTool(item.Key, tool), token);
                    }
                }
                catch (Exception e) when (FilesWindow.Expected(e)) { /* One unavailable slot must not block the others. */ }
                if (confirmed) restored++;
                else skipped.Add(item.Name);
            }
            var parts = new List<string>();
            if (session.Count > 0) parts.Add($"Restored {restored} of {session.Count} shell windows");
            if (skipped.Count != 0) parts.Add("Check " + string.Join(", ", skipped));
            if (!string.IsNullOrWhiteSpace(tabs)) parts.Add(tabs);
            if (session.Look != null) parts.Add("Shell look applied");
            return string.Join(" · ", parts);
        }
        finally { _restoringShellSession = false; }
    }

    private async Task<bool> RestoreTrialApp(ShellSessionWindow saved, CancellationToken token)
    {
        // No generic Windows launcher here. TrialApps also checks its active
        // desktop, job membership and window ownership on every operation.
        if (_apps is not { } apps || !saved.External ||
            !saved.Allowed(_trial, apps.Catalogue.Any(s => s.Key == saved.Key))) return false;
        apps.Poll();
        if (apps.State(saved.Key) == TrialAppState.Closed) apps.Open(saved.Key);
        int pid = apps.ProcessId(saved.Key);
        if (pid <= 0) return false;
        for (int pass = 0; pass < 50; pass++)
        {
            if (_closing || _apps != apps || apps.ProcessId(saved.Key) != pid) return false;
            token.ThrowIfCancellationRequested();
            var row = apps.Arrangeable().FirstOrDefault(a => a.Key == saved.Key && a.Pid == pid);
            if (row.Handle != 0)
            {
                var slot = new ArrangeItem(saved.Key, saved.Name, "Trial app", row.Handle,
                    () => !_closing && _apps == apps && apps.CanArrange(saved.Key, row.Handle, pid));
                return await RestoreSlot(saved, slot, token);
            }
            if (apps.State(saved.Key) != TrialAppState.Starting) break;
            await Task.Delay(100, token);
            if (_closing || _apps != apps) return false;
            apps.Poll();
        }
        return false;
    }

    private async Task<bool> RestoreSlot(ShellSessionWindow saved, ArrangeItem slot, CancellationToken token)
    {
        var screens = ArrangeScreens();
        if (screens.Count == 0 || slot.Inspect() is not { } pose) return false;
        var (bounds, state) = saved.Target(screens, _trial, pose.Resizable, pose.Bounds);
        bool Owns() => !_closing && !token.IsCancellationRequested && slot.Owns() &&
            (!_trial || ReferenceEquals(screens, ArrangeScreens()));
        if (slot.Tool is { } tool)
        {
            var area = SnapLayout.Current(bounds, screens).Area;
            var dpi = VisualTreeHelper.GetDpi(tool);
            bounds = SnapLayout.Fit(bounds with
            {
                Width = Math.Max(bounds.Width, (int)Math.Ceiling(tool.MinWidth * dpi.DpiScaleX)),
                Height = Math.Max(bounds.Height, (int)Math.Ceiling(tool.MinHeight * dpi.DpiScaleY))
            }, area);
            // These WPF tools hide when minimised. Position the normal
            // window first so selecting it in the dock restores the layout.
            if (state == "Minimized")
            {
                if (!await WindowPlacement.ApplyAsync(slot.Handle, Owns, bounds, "Normal") || !Owns()) return false;
                tool.WindowState = WindowState.Minimized;
                _restore[saved.Key] = !_trial && saved.RestoreMaximized ? WindowState.Maximized : WindowState.Normal;
                return slot.Inspect() is { } hidden && WindowPlacement.Matches(hidden, bounds, state);
            }
        }
        if (!await WindowPlacement.ApplyAsync(slot.Handle, Owns, bounds, state) || !Owns()) return false;
        if (state == "Normal") WindowPlacement.Reveal(slot.Handle, Owns);
        return true;
    }

    // Called only by the disposable VM after Arrange verifies its own undo.
    // Restore a closed tool and a moved Windows app, checking the latter
    // still belongs to the original trial job rather than a duplicate launch.
    internal async Task ExerciseShellSessionAsync()
    {
        if (!_trial || !ShellTrial.Hosted || _apps is not { } apps) throw new InvalidOperationException();
        int pid = apps.ProcessId("notepad");
        if (pid <= 0) throw new InvalidOperationException("Trial editor missing.");
        OpenTool("note");
        await Task.Delay(100);
        var saved = CaptureShellSession() ?? throw new InvalidOperationException("Empty shell session.");
        var editor = saved.Windows.Single(w => w.Key == "notepad");
        var note = saved.Windows.Single(w => w.Key == "note");
        Tool("note")!.Close();
        var row = apps.Arrangeable().Single(a => a.Key == editor.Key && a.Pid == pid);
        bool Owns() => !_closing && apps.CanArrange(row.Key, row.Handle, pid);
        // The tray exercise deliberately maximises Notepad. A session must
        // restore its usable desktop bounds without covering the return strip.
        var wanted = editor.State == "Maximized" ? editor.Area : SnapLayout.Fit(editor.Bounds, editor.Area);
        var target = SnapLayout.Target(editor.Area, SnapZone.Left);
        if (!await WindowPlacement.ApplyAsync(row.Handle, Owns, target, "Normal"))
            throw new InvalidOperationException("Could not move the VM test window.");
        var result = await RestoreShellSessionAsync(new([note, editor], null));
        if (apps.ProcessId(editor.Key) != pid || apps.Count != 1 ||
            WindowPlacement.Inspect(row.Handle, Owns) is not { } restored ||
            !WindowPlacement.Matches(restored, wanted, "Normal") ||
            Tool("note") is not { IsVisible: true } opened ||
            SessionTool("note", opened).Inspect() is not { } placed ||
            !WindowPlacement.Matches(placed, SnapLayout.Fit(note.Bounds,note.Area), note.State))
            throw new InvalidOperationException("Shell session restore failed. " + result);
        opened.Close();
    }
}
