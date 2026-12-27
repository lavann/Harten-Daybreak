using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Daybreak;

// A shell template names known slots, never a command, HWND, process or title.
// A VM-only slot must also be present in the current worker's live catalogue.
internal sealed record ShellSessionWindow(string Key, string Device, WorkspaceBounds Area, WorkspaceBounds Bounds,
    string State, bool RestoreMaximized = false)
{
    [JsonIgnore] public string Name => Key switch
    {
        "note" => "Scratchpad", "calc" => "Calculator", "monitor" => "Performance",
        "files" => "Daybreak Files", "tasks" => "Task Manager", "controls" => "Control Centre",
        "activity" => "Agent Activity", "notepad" => "Notepad", "charmap" => "Character Map",
        "winver" => "About Windows", _ => ""
    };
    [JsonIgnore] public bool External => Key is "notepad" or "charmap" or "winver";

    internal bool Valid => Name.Length != 0 && Device is { Length: > 0 and <= 256 } &&
        !Device.Any(char.IsControl) && !string.IsNullOrWhiteSpace(Device) && Area.Valid && Bounds.Valid &&
        State is "Minimized" or "Maximized" or "Normal" &&
        (!RestoreMaximized || (!External && State == "Minimized"));

    internal bool Allowed(bool trial, bool inCatalogue) => Valid && (!External || (trial && inCatalogue));

    internal (WorkspaceBounds Bounds, string State) Target(IReadOnlyList<WorkspaceScreen> screens, bool trial,
        bool resizable, WorkspaceBounds current)
    {
        var screen = screens.FirstOrDefault(s => s.Device.Equals(Device, StringComparison.OrdinalIgnoreCase))
            ?? screens.FirstOrDefault(s => s.Primary) ?? screens.First();
        // The trial's work area excludes the emergency return strip and its dock.
        // Keep true maximise confined to normal preview windows.
        if (trial && resizable && State == "Maximized") return (screen.Area, "Normal");
        var rect = SnapLayout.Move(Bounds, Area, screen.Area);
        if (!resizable)
            rect = SnapLayout.Fit(rect with { Width = current.Width, Height = current.Height }, screen.Area);
        return (rect, State);
    }
}

internal sealed record ShellLook(DesktopPreferences Preferences, string Workspace)
{
    internal bool Valid => Preferences is { Valid: true, Enabled: true } &&
        (Workspace is "" || Guid.TryParseExact(Workspace, "D", out _));
}

internal sealed record ShellSession(ShellSessionWindow[] Windows, FilesSession? Files)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ShellLook? Look { get; init; }
    [JsonIgnore] public int Count => Windows.Length;

    internal bool Valid => Windows is { Length: <= 10 } && (Windows.Length > 0 || Look != null) &&
        Windows.All(w => w is { Valid: true }) && Windows.DistinctBy(w => w.Key).Count() == Windows.Length &&
        Windows.Any(w => w.Key == "files") == (Files != null) && (Files == null || Files.Valid) &&
        (Look == null || Look.Valid);
}
