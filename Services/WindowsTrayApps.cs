using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace Daybreak;

internal sealed record WindowsTrayEntry(string Name, bool CanOpen, object? Token = null)
{
    // Keep transient labels out of diagnostic record formatting.
    public override string ToString() => "Windows tray icon";
}

// Explicit requests only. The caller uses an MTA worker and discards entries
// when the panel closes. Do not retain AutomationElements between operations.
internal static class WindowsTrayApps
{
    private sealed record Owner(nint Taskbar, int Pid, long Started);
    private sealed record IconId(Owner Owner, string Panel, string Icon, string Class, string AutomationId);
    private sealed record Area(Owner Owner, AutomationElement Panel, string RuntimeId, bool Legacy);

    internal static IReadOnlyList<WindowsTrayEntry> Read()
    {
        try
        {
            if (FindArea() is not { } area) return [];
            var result = new List<WindowsTrayEntry>();
            foreach (AutomationElement button in Icons(area))
            {
                if (result.Count == 64) break;
                if (Identity(area, button) is not { } id) continue;
                string name = button.Current.Name;
                if (string.IsNullOrWhiteSpace(name) || name.Length > 512) continue;
                result.Add(new(name, InvokeTarget(button) != null, id));
            }
            return OwnerOfTaskbar() == area.Owner ? result : [];
        }
        catch (Exception ex) when (Unavailable(ex)) { return []; }
    }

    internal static bool Open(WindowsTrayEntry entry) => Open(entry, CancellationToken.None);

    internal static bool Open(WindowsTrayEntry entry, CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested || entry is not { CanOpen: true, Token: IconId expected } ||
                FindArea() is not { } area || area.Owner != expected.Owner || area.RuntimeId != expected.Panel)
                return false;

            AutomationElement? match = null;
            foreach (AutomationElement button in Icons(area))
            {
                if (token.IsCancellationRequested) return false;
                if (Identity(area, button) != expected) continue;
                if (match != null) return false;
                match = button;
            }
            // Reacquire the actual pattern from the verified button. A renamed,
            // hidden or replaced icon must be selected again by the user.
            if (match == null || InvokeTarget(match) is not { } target || OwnerOfTaskbar() != expected.Owner ||
                Identity(area, match) != expected || match.Current.Name != entry.Name ||
                token.IsCancellationRequested) return false;
            target.Invoke();
            return true;
        }
        catch (Exception ex) when (Unavailable(ex)) { return false; }
    }

    private static Owner? OwnerOfTaskbar()
    {
        nint shell = GetShellWindow(), bar = FindWindowW("Shell_TrayWnd", null);
        if (shell == 0 || bar == 0 || GetWindowThreadProcessId(shell, out int pid) == 0 ||
            GetWindowThreadProcessId(bar, out int owner) == 0 || pid != owner || pid <= 0) return null;
        using var process = Process.GetProcessById(pid);
        using var self = Process.GetCurrentProcess();
        return process.SessionId == self.SessionId && process.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)
            ? new(bar, pid, process.StartTime.ToFileTimeUtc()) : null;
    }

    private static Area? FindArea()
    {
        if (!OperatingSystem.IsWindows() || Thread.CurrentThread.GetApartmentState() != ApartmentState.MTA ||
            OwnerOfTaskbar() is not { } owner) return null;
        var bar = AutomationElement.FromHandle(owner.Taskbar);
        if (bar.Current.ProcessId != owner.Pid || bar.Current.ClassName != "Shell_TrayWnd" ||
            bar.Current.IsOffscreen) return null;

        // Query only the notification icon list. Control Centre, the clock,
        // hidden-icons chevron, open apps and notification text are out of scope.
        var panel = bar.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "NotificationAreaIcons"));
        bool legacy = panel == null;
        if (legacy)
        {
            AutomationElement? Child(AutomationElement? parent, string kind) =>
                parent?.FindFirst(TreeScope.Children, new AndCondition(
                    new PropertyCondition(AutomationElement.ProcessIdProperty, owner.Pid),
                    new PropertyCondition(AutomationElement.ClassNameProperty, kind)));
            panel = Child(Child(Child(bar, "TrayNotifyWnd"), "SysPager"), "ToolbarWindow32");
        }
        if (panel == null || panel.Current.ProcessId != owner.Pid || panel.Current.IsOffscreen ||
            Runtime(panel) is not { } id) return null;
        return new(owner, panel, id, legacy);
    }

    private static AutomationElementCollection Icons(Area area)
    {
        var button = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
        if (area.Legacy) return area.Panel.FindAll(TreeScope.Children, button);
        return area.Panel.FindAll(TreeScope.Descendants, new AndCondition(button, new OrCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon"),
            new PropertyCondition(AutomationElement.ClassNameProperty, "SystemTray.NotifyIconView"),
            new PropertyCondition(AutomationElement.ClassNameProperty, "NotifyIconView"))));
    }

    private static IconId? Identity(Area area, AutomationElement button)
    {
        var info = button.Current;
        if (info.ProcessId != area.Owner.Pid || info.IsOffscreen || info.BoundingRectangle.IsEmpty ||
            info.ControlType != ControlType.Button || Runtime(button) is not { } id) return null;
        return new(area.Owner, area.RuntimeId, id, info.ClassName, info.AutomationId);
    }

    private static string? Runtime(AutomationElement element) =>
        element.GetRuntimeId() is { Length: > 0 and <= 64 } id ? string.Join(",", id) : null;

    private static InvokePattern? InvokeTarget(AutomationElement button) =>
        button.Current.IsEnabled && button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern)
            ? pattern as InvokePattern : null;

    private static bool Unavailable(Exception e) => e is ElementNotAvailableException or ElementNotEnabledException or
        InvalidOperationException or ArgumentException or NotSupportedException or TimeoutException or COMException or
        Win32Exception or UnauthorizedAccessException or System.Security.SecurityException;

    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindWindowW(string className, string? name);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
}
