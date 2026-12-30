using System;
using System.Collections.Generic;
using System.Linq;

namespace Daybreak;

internal enum ResourceKind { Optional, Review, Keep, Service, Other }

internal sealed record ResourceLine(string Key, string Title, ResourceKind Kind, string Reason, string Names,
    long? Ram, long? Commit, double? Cpu, long? Change, int Seconds, bool Growing, ProcessRow[] Eligible, int Count)
{
    internal const long MiB = 1024 * 1024;
    internal long? RamChange { get; init; }
    internal long? PeakRam { get; init; }
    internal long? PeakCommit { get; init; }
    internal bool RamRising { get; init; }
    internal bool CanTrack { get; init; }
    internal static string Delta(long? value) => value is not long delta ? "—" :
        delta == 0 ? "Stable" : (delta > 0 ? "+" : "−") + Size(Math.Abs(delta));
    internal static string Size(long? value) => value switch
    {
        null => "—", >= 1024 * MiB => $"{value / (1024d * MiB):N2} GiB",
        > 0 and < MiB => "<1 MiB", _ => $"{value / (double)MiB:N0} MiB"
    };
    public string Label => Count > 1 ? $"{Title}  ·  {Count}" : Title;
    public string Detail => Names;
    public string Memory => Size(Ram);
    public string Committed => Size(Commit);
    public string Processor => ProcessLine.Percent(Cpu);
    public string Trend => Delta(Change);
    public string TrendHint => Change == null ? "Collecting a baseline for the same processes" :
        $"Change in private commit over {Seconds} seconds. Growth alone does not establish a leak.";
    public string Advice => Reason;
    public bool Rising => Growing || RamRising;
    public string Type => Kind switch
    {
        ResourceKind.Optional => "Optional", ResourceKind.Keep => "Keep", ResourceKind.Service => "Service",
        ResourceKind.Review => "Review", _ => "Inspect"
    };
    public string Description => $"{Label}, {Type}, private RAM {Memory}, commit {Committed}, CPU {Processor}, {Trend}, {Reason}";
}

internal sealed record ResourceReport(ResourceLine[] Lines, MemoryBudget? Memory, bool ServicesAvailable, DateTimeOffset At)
{
    internal long? OptionalRam => ResourceAdvice.Total(Lines.Where(x => x.Kind == ResourceKind.Optional).Select(x => x.Ram));
}

internal sealed class ResourceAdvice
{
    private sealed record Rule(string Title, ResourceKind Kind, string Hint);
    private static readonly Dictionary<string, Rule> Rules = CreateRules();

    // Only this small explicit set can be considered for Coding focus. A label
    // is advice, never authority to act on an executable by name.
    private static Dictionary<string, Rule> CreateRules()
    {
        var map = new Dictionary<string, Rule>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, ResourceKind kind, string hint, params string[] images)
        {
            foreach (string image in images) map.Add(image, new(name, kind, hint));
        }
        Add("Steam", ResourceKind.Optional, "Exit Steam from its menu after games, downloads and cloud sync finish.",
            "steam.exe", "steamwebhelper.exe");
        Add("NVIDIA overlay", ResourceKind.Optional, "Turn off the in-game overlay in NVIDIA App if you do not record or stream. Leave drivers running.", "NVIDIA Overlay.exe");
        Add("Epic Games", ResourceKind.Optional, "Exit the launcher after games, downloads and cloud sync finish.", "EpicGamesLauncher.exe", "EpicWebHelper.exe");
        Add("Spotify", ResourceKind.Optional, "Quit Spotify if you are finished listening and downloading.", "Spotify.exe");
        Add("Battle.net", ResourceKind.Optional, "Exit the launcher after games and updates finish.", "Battle.net.exe");
        const string browser = "Close unused tabs after saving work. Keep browser sessions used by agents, tests or remote desktops.";
        Add("Google Chrome", ResourceKind.Review, browser, "chrome.exe");
        Add("Firefox", ResourceKind.Review, browser, "firefox.exe");
        Add("Microsoft Edge", ResourceKind.Review, browser, "msedge.exe");
        Add("Codex", ResourceKind.Keep, "Keep open for conversations, running agents and pending decisions.", "codex.exe", "codex-app-server.exe");
        Add("ChatGPT", ResourceKind.Keep, "May host your active work and conversations.", "ChatGPT.exe");
        Add("Daybreak", ResourceKind.Keep, "Desktop and recovery processes.", "Harten.Daybreak.exe", "Daybreak.Shell.exe", "Daybreak.Guard.exe");
        Add("WSL virtual machine", ResourceKind.Keep, "Linux jobs, containers or development servers may depend on this machine.", "vmmemWSL", "vmmemWSL.exe", "vmmem");
        Add("Docker", ResourceKind.Keep, "May be running development services or builds.", "Docker Desktop.exe", "com.docker.backend.exe", "com.docker.build.exe");
        foreach (var image in new[] { "node", "python", "pythonw", "dotnet", "pwsh", "powershell", "cmd", "git", "Code", "devenv", "claude", "wsl", "WindowsTerminal" })
            Add(image, ResourceKind.Keep, "May be running an agent, terminal, build or development tool.", image + ".exe");
        return map;
    }

    internal static bool Optional(string name) => Rules.TryGetValue(name, out var rule) && rule.Kind == ResourceKind.Optional;

    internal static long? Total(IEnumerable<long?> values)
    {
        long sum = 0;
        foreach (var number in values)
        {
            if (number is not long value || value < 0 || value > long.MaxValue - sum) return null;
            sum += value;
        }
        return sum;
    }

    // Keep at most 61 observations per current group. Never bridge gaps, a
    // recycled PID, a missing counter or a change of group membership.
    private sealed record History((int Id, long? Started)[] Members, Queue<(DateTimeOffset Time, long Bytes, long? Ram)> Points);
    private Dictionary<string, History> _history = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _last;

    internal ResourceReport Read(ResourceSample sample, int sampleSeconds = 10)
    {
        var now = sample.Snapshot.Timestamp;
        if (now <= _last || (now - _last).TotalSeconds > (sampleSeconds == 30 ? 35 : 15)) _history.Clear();
        _last = now;
        var next = new Dictionary<string, History>(StringComparer.OrdinalIgnoreCase);
        var lines = new List<ResourceLine>();
        var services = sample.Services;
        string Key(ProcessRow row) => services?.ContainsKey(row.Id) == true ? "service:" + row.Id :
            Rules.TryGetValue(row.Name, out var rule) ? "app:" + rule.Title : "other:" + row.Name;
        foreach (var group in sample.Snapshot.Processes.DistinctBy(p => p.Id).GroupBy(Key, StringComparer.OrdinalIgnoreCase))
        {
            var rows = group.OrderBy(p => p.Id).ToArray();
            var first = rows[0];
            var rule = services?.GetValueOrDefault(first.Id) is string service ?
                new Rule(service, ResourceKind.Service, "Service host · read only. Shared services use one combined measurement.") :
                Rules.GetValueOrDefault(first.Name) ?? new Rule(first.Name, ResourceKind.Other, "Unknown dependency. Check the owning app before changing anything.");
            string labels = string.Join(" · ", rows.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase));
            if (rule.Kind == ResourceKind.Service) labels += "  ·  PID " + first.Id;
            long? ram = Total(rows.Select(p => p.PrivateRam)), commit = Total(rows.Select(p => p.Commit));
            double? cpu = rows.All(p => p.Cpu.HasValue) ? rows.Sum(p => p.Cpu) : null;
            long? change = null;
            long? ramChange = null, peakRam = ram, peakCommit = commit;
            bool ramRising = false;
            int seconds = 0;
            bool rising = false;
            bool canTrack = commit.HasValue && rows.All(p => p.Started > 0);
            if (canTrack && commit is long bytes)
            {
                var members = rows.Select(p => (p.Id, p.Started)).ToArray();
                if (!_history.TryGetValue(group.Key, out var history) || !history.Members.SequenceEqual(members))
                    history = new(members, new());
                var points = history.Points;
                points.Enqueue((now, bytes, ram));
                while (points.Count > 61 || (now - points.Peek().Time).TotalMinutes > 5) points.Dequeue();
                next[group.Key] = history;
                if (points.Count > 1)
                {
                    change = bytes - points.Peek().Bytes;
                    seconds = (int)(now - points.Peek().Time).TotalSeconds;
                    int increases = 0, ramIncreases = 0;
                    bool continuous = true;
                    var prior = points.Peek();
                    foreach (var point in points)
                    {
                        if (point.Bytes > prior.Bytes) increases++;
                        if (point.Ram > prior.Ram) ramIncreases++;
                        if (point.Bytes > peakCommit) peakCommit = point.Bytes;
                        if (point.Ram > peakRam) peakRam = point.Ram;
                        if (point.Ram == null) continuous = false;
                        prior = point;
                    }
                    if (continuous) ramChange = ram - points.Peek().Ram;
                    rising = seconds >= 60 && change >= 64 * ResourceLine.MiB && increases >= 3;
                    ramRising = seconds >= 60 && ramChange >= 64 * ResourceLine.MiB && ramIncreases >= 3;
                }
            }
            var eligible = rule.Kind == ResourceKind.Optional && services != null
                ? rows.Where(p => p.IsBackground && p.Priority == 0x20 && p.Started > 0).ToArray() : [];
            lines.Add(new(group.Key, rule.Title, rule.Kind, rule.Hint, labels, ram, commit, cpu, change, seconds,
                rising, eligible, rows.Length)
                { RamChange = ramChange, PeakRam = peakRam, PeakCommit = peakCommit, RamRising = ramRising, CanTrack = canTrack });
        }
        _history = next;
        return new(lines.OrderByDescending(l => l.Ram).ThenBy(l => l.Title).ToArray(), sample.Memory, services != null, now);
    }
}
