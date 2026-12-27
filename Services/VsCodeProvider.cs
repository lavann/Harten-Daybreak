using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Daybreak;

// One file per VS Code window. The random workspace key is the only
// identifier retained by Daybreak. Never accept names, commands or links.
internal sealed class VsCodeProvider(string folder) : IAgentProvider
{
    private const int WindowLimit = 64, FileLimit = 16 * 1024;
    private const string All = "all";
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);
    private static readonly JsonSerializerOptions Format = new()
    {
        MaxDepth = 5, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private sealed record Activity(string Kind, DateTimeOffset At);
    private sealed record WindowState(string Publisher, int Version, string Workspace, DateTimeOffset Heartbeat,
        bool Closed, bool Focused, int Tasks, int Debug, Activity[] Events);
    private sealed record Sample(DateTimeOffset Checked, List<WindowState> Windows);
    private volatile Sample? _last;

    public string Prefix => "vscode";
    private static bool Token(string value) => value.Length == 32 && value.All(char.IsAsciiHexDigitLower);
    private static bool Workspace(string? id) => id != null && id.StartsWith("ws-", StringComparison.Ordinal) && Token(id[3..]);
    private static string Label(string id) => id == All ? "VS Code · All windows" : "VS Code · Workspace " + id[3..11];
    private static bool Live(WindowState item, DateTimeOffset now) => !item.Closed && now - item.Heartbeat <= Timeout;

    public IReadOnlyList<ThreadChoice> Choices()
    {
        var now = DateTimeOffset.UtcNow;
        var windows = Load(now);
        var choices = new List<ThreadChoice> { new(All, Label(All), windows.Max(w => (DateTimeOffset?)w.Heartbeat)) };
        foreach (var group in windows.GroupBy(w => w.Workspace).OrderByDescending(g => g.Max(w => w.Heartbeat)))
        {
            bool focused = group.Any(w => Live(w, now) && w.Focused);
            choices.Add(new(group.Key, Label(group.Key) + (focused ? " · Focused" : ""), group.Max(w => w.Heartbeat)));
        }
        return choices;
    }

    public PulseSnapshot Read(IReadOnlyList<string> selected, bool privacy, DateTimeOffset now)
    {
        var windows = Load(now);
        _last = privacy ? null : new(now, windows);
        var entries = new List<AgentEntry>();
        foreach (string id in selected.Distinct())
        {
            if (id != All && !Workspace(id)) continue;
            var source = windows.Where(w => id == All || w.Workspace == id).ToArray();
            var live = source.Where(w => Live(w, now)).ToArray();
            int tasks = live.Sum(w => w.Tasks), debug = live.Sum(w => w.Debug);
            var last = live.SelectMany(w => w.Events).MaxBy(e => e.At);
            var latest = live.SelectMany(w => w.Events).Where(e => e.Kind != "ready").MaxBy(e => e.At);
            var status = "Unknown";
            var summary = "Install Daybreak Activity in VS Code or open the editor.";
            DateTimeOffset? at = null;
            bool completed = false;
            if (last != null)
            {
                at = latest?.At ?? last.At;
                status = tasks + debug > 0 ? "Active" : "Idle";
                summary = $"{live.Length} window{(live.Length == 1 ? "" : "s")} · {tasks} running task{(tasks == 1 ? "" : "s")} · " +
                    $"{debug} debug session{(debug == 1 ? "" : "s")}";
                if (latest != null)
                {
                    if (latest.Kind == "task-error") status = "Error";
                    completed = latest.Kind == "task-ok" && status == "Idle";
                    summary = Describe(latest.Kind) + " · " + summary;
                }
            }
            else if (source.Length > 0)
            {
                bool stopped = source.All(w => w.Closed);
                status = stopped ? "Idle" : "Stale";
                at = source.Max(w => w.Heartbeat);
                summary = stopped ? "VS Code disconnected." : "No recent heartbeat from VS Code.";
            }
            entries.Add(new AgentEntry(id, privacy ? "" : Label(id), status, privacy ? "" : summary, at)
                { Completed = completed });
        }
        return new(entries, now, null);
    }

    // Include short-lived activities that ended between Pulse ticks. Stable
    // timestamps allow the timeline to deduplicate successive snapshots.
    internal IReadOnlyList<AgentEntry> Recent(DateTimeOffset now, string id = All)
    {
        if (id != All && !Workspace(id)) return [];
        var windows = _last is { } cached && cached.Checked == now ? cached.Windows : Load(now);
        return windows.Where(w => id == All || w.Workspace == id)
            .SelectMany(w => w.Events.Where(e => e.Kind != "ready" && now - e.At <= Lifetime)
                .Select(e => new AgentEntry(id, Label(w.Workspace), e.Kind switch
                {
                    "task-start" or "debug-start" => "Active", "task-error" => "Error", _ => "Idle"
                }, Describe(e.Kind), e.At) { Completed = e.Kind == "task-ok" }))
            .OrderByDescending(e => e.Updated).Take(128).ToArray();
    }

    private static string Describe(string kind) => kind switch
    {
        "ready" => "Connected",
        "task-start" => "Task started",
        "task-ok" => "Task completed successfully",
        "task-error" => "Task exited with an error",
        "task-stop" => "Task ended without a reported exit code",
        "debug-start" => "Debug session started",
        "debug-stop" => "Debug session ended",
        _ => ""
    };

    private static bool Valid(WindowState? item, DateTimeOffset now) =>
        item is { Publisher: "harten.daybreak-activity", Version: 1, Tasks: >= 0 and <= 10000,
            Debug: >= 0 and <= 10000, Events.Length: >= 1 and <= 48 } && Workspace(item.Workspace) &&
        item.Heartbeat.Offset == TimeSpan.Zero && item.Heartbeat <= now.AddMinutes(2) && now - item.Heartbeat <= Lifetime &&
        item.Events.All(e => e != null && Describe(e.Kind).Length != 0 && e.At != default &&
            e.At.Offset == TimeSpan.Zero && e.At <= item.Heartbeat.AddMinutes(1));

    private static bool Unavailable(Exception ex) => ex is IOException or UnauthorizedAccessException or
        InvalidDataException or ArgumentException or NotSupportedException or JsonException or System.Security.SecurityException;

    private List<WindowState> Load(DateTimeOffset now)
    {
        var result = new List<WindowState>();
        try
        {
            if (string.IsNullOrEmpty(folder) || !Path.IsPathFullyQualified(folder) ||
                !char.IsAsciiLetter(folder[0]) || folder[1] != ':' ||
                new DriveInfo(folder[..3]).DriveType != DriveType.Fixed) return result;
            var root = new DirectoryInfo(Path.Combine(folder, "vscode"));
            var parents = new Stack<DirectoryInfo>();
            for (var dir = root; dir != null; dir = dir.Parent) parents.Push(dir);
            foreach (var dir in parents)
                if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return result;
            foreach (var file in root.EnumerateFiles("window-*.json").Take(512)
                .Where(f => f.Name.Length == 44 && Token(f.Name[7..39]) && f.Length is > 0 and <= FileLimit &&
                    !FileInventory.ExcludedAttributes(f.Attributes))
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(WindowLimit))
            {
                try
                {
                    var item = FileOperations.Pick(file.FullName);
                    if (item.IsFolder || item.Size is < 1 or > FileLimit) continue;
                    var bytes = new byte[item.Size];
                    if (!FileOperations.CheckCurrent(item, bytes, default, FileLimit)) continue;
                    var state = JsonSerializer.Deserialize<WindowState>(bytes, Format);
                    if (Valid(state, now)) result.Add(state!);
                }
                catch (Exception ex) when (Unavailable(ex) || ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                { /* One malformed or replaced window must not suppress the others. */ }
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { }
        return result;
    }
}
