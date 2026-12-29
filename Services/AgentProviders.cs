using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Daybreak;

// Providers are compiled into Daybreak. The registry owns ID qualification,
// selection and ordering. A provider sees and returns only its own bare IDs.
internal interface IAgentProvider
{
    string Prefix { get; }
    IReadOnlyList<ThreadChoice> Choices();
    PulseSnapshot Read(IReadOnlyList<string> selected, bool privacy, DateTimeOffset now);
}

internal sealed class AgentProviders
{
    private readonly Dictionary<string, IAgentProvider> _providers = new(StringComparer.Ordinal);

    // Explicit registration only. No extension directory, dynamic loading or executable configuration.
    internal AgentProviders(string? home = null, string? folder = null, bool shell = false)
        : this([new CodexProvider(home, shell ? null : folder ?? (home == null ? Profile.Folder : null)),
            new LocalJsonProvider(folder ?? Profile.Folder),
            new ClaudeCodeProvider(home == null ? null : Path.Combine(home, ".claude")),
            new VsCodeProvider(folder ?? Profile.Folder)]) { }

    internal AgentProviders(IEnumerable<IAgentProvider> providers)
    {
        foreach (var provider in providers)
        {
            string key = provider.Prefix;
            if ((key != "" && !ValidPrefix(key)) || !_providers.TryAdd(key, provider))
                throw new ArgumentException("Each agent provider needs a unique, valid prefix.", nameof(providers));
        }
    }

    internal void InvalidateCodex()
    {
        if (_providers.GetValueOrDefault("") is CodexProvider codex) codex.Invalidate();
    }

    private static bool ValidPrefix(string key) => key.Length is > 0 and <= 32 &&
        char.IsAsciiLetterLower(key[0]) && key.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    internal static bool ValidSlug(string id) => id.Length is > 0 and <= 64 && char.IsAsciiLetterOrDigit(id[0]) &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    // Keep selections from currently unavailable providers. Only bare, canonical
    // nonempty GUIDs are eligible for the Codex conversation link.
    internal static bool ValidId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 97) return false;
        int colon = id.IndexOf(':');
        return colon < 0 ? AgentEntry.ConversationUrl(id) != null :
            ValidPrefix(id[..colon]) && ValidSlug(id[(colon + 1)..]);
    }

    private static string PrefixOf(string id)
    {
        int index = id.IndexOf(':');
        return index < 0 ? "" : id[..index];
    }

    private static string Bare(string id) => id[(id.IndexOf(':') + 1)..];

    internal static string Source(string id) => PrefixOf(id) switch
    {
        "" => "Codex", "claude" => "Claude Code", "vscode" => "VS Code", "local" => "Local",
        var other => other
    };

    internal IReadOnlyList<ThreadChoice> Choices()
    {
        var choices = new List<ThreadChoice>();
        foreach (var (prefix, provider) in _providers)
        {
            try
            {
                foreach (var item in provider.Choices())
                {
                    string id = prefix == "" ? item.Id : prefix + ":" + item.Id;
                    if (ValidId(id) && PrefixOf(id) == prefix && !string.IsNullOrWhiteSpace(item.Name))
                        choices.Add(item with { Id = id });
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Discovery failure in one adapter must leave other choices available.
            }
        }
        return choices.DistinctBy(x => x.Id).OrderByDescending(x => x.Updated).ToArray();
    }

    internal PulseSnapshot Read(IReadOnlyList<string> selected, bool privacy, DateTimeOffset now)
    {
        using var cpuScope = DaybreakCpu.Measure(CpuArea.Agents);
        var rows = new List<AgentEntry>();
        var recent = new List<AgentEntry>();
        bool available = false;
        string? error = null;
        foreach (var group in selected.Where(ValidId).Distinct().GroupBy(PrefixOf))
        {
            var found = new Dictionary<string, AgentEntry>(
                group.Key == "" ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            string? problem = "Agent provider unavailable.";
            if (_providers.TryGetValue(group.Key, out var provider))
            {
                try
                {
                    var ids = group.Select(Bare).ToArray();
                    var snapshot = provider.Read(ids, privacy, now);
                    foreach (var row in snapshot.Agents) found.TryAdd(row.Id, row);
                    problem = privacy && snapshot.Error != null ? "Agent source unavailable." : snapshot.Error;
                    if (problem == null) available = true;
                    if (!privacy && provider is VsCodeProvider editor && problem == null)
                        foreach (string id in ids)
                            foreach (var item in editor.Recent(now,id).Take(64))
                                if (item.Id == id && item.Updated <= now && recent.Count < 512)
                                    recent.Add(item with { Id = "vscode:" + id, Questions = [], QuestionCheckIncomplete = false });
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    found.Clear();
                    problem = "Could not read the selected agent source.";
                }
            }
            error ??= problem;
            // Ignore unsolicited rows. Redact again at the boundary, including errors.
            foreach (string id in group)
            {
                var row = found.GetValueOrDefault(Bare(id)) ??
                    new AgentEntry(id, "Unavailable agent", "Unknown", problem ?? "No current activity record.", null);
                if (group.Key != "") row = row with { Questions = [], QuestionCheckIncomplete = false };
                if (privacy && row.Questions.Any(q => q.Text.Length != 0))
                    row = row with { Questions = row.Questions.Select(q => q with { Text = "" }).ToArray() };
                rows.Add(privacy ? row with { Id = id, Name = "", Summary = "" } : row with { Id = id });
            }
        }
        static int Priority(AgentEntry entry) => entry.Status switch
        {
            "Waiting" => 0, "Error" => 1, "Active" => 2, "Stale" => 3, "Unknown" => 4, _ => 5
        };
        return new PulseSnapshot(rows.OrderBy(Priority).ThenByDescending(x => x.Updated).ThenBy(x => x.Name).ToArray(),
            now, available ? null : error) { Recent = recent };
    }
}

internal sealed class CodexProvider(string? home, string? folder) : IAgentProvider
{
    private readonly AgentPulse _reader = new(home, folder);
    internal void Invalidate() => _reader.Invalidate();
    public string Prefix => "";
    public IReadOnlyList<ThreadChoice> Choices() => _reader.Choices();
    public PulseSnapshot Read(IReadOnlyList<string> selected, bool privacy, DateTimeOffset now) =>
        _reader.Read(selected.Select(id => id.ToLowerInvariant()).ToArray(), privacy, now);
}

internal sealed class LocalJsonProvider(string folder) : IAgentProvider
{
    private const int MaxBytes = 256 * 1024, MaxAgents = 100;
    public string Prefix => "local";

    public IReadOnlyList<ThreadChoice> Choices() => Load(privacy: false, null).Values
        .Select(row => new ThreadChoice(row.Id, row.Name, row.Updated)).ToArray();

    public PulseSnapshot Read(IReadOnlyList<string> selected, bool privacy, DateTimeOffset now)
    {
        var items = Load(privacy, selected.ToHashSet(StringComparer.Ordinal));
        var rows = new List<AgentEntry>();
        foreach (string id in selected)
        {
            if (!items.TryGetValue(id, out var row))
            {
                rows.Add(new AgentEntry(id, privacy ? "" : "Local · Unavailable", "Unknown",
                    privacy ? "" : "Check the local agent feed.", null));
                continue;
            }
            if (row.Updated - now > TimeSpan.FromMinutes(2))
                row = row with { Status = "Unknown", Completed = false, PendingInput = false };
            else if (row.Status is "Active" or "Waiting" && now - row.Updated > TimeSpan.FromMinutes(10))
                row = row with { Status = "Stale" };
            rows.Add(row);
        }
        return new PulseSnapshot(rows, now, null);
    }

    private Dictionary<string, AgentEntry> Load(bool privacy, HashSet<string>? selected)
    {
        var result = new Dictionary<string, AgentEntry>(StringComparer.Ordinal);
        string path = Path.Combine(folder, "agents.json");
        if (!IsLocalFile(path)) return result;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long length = stream.Length;
        if (length is < 1 or > MaxBytes) throw new InvalidDataException();
        byte[] data = new byte[length];
        stream.ReadExactly(data);
        if (stream.Length != length) throw new InvalidDataException();
        int start = data.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        using var json = JsonDocument.Parse(data.AsMemory(start), new JsonDocumentOptions { MaxDepth = 8 });
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number) || number != 1 ||
            !root.TryGetProperty("agents", out var agents) || agents.ValueKind != JsonValueKind.Array ||
            agents.GetArrayLength() > MaxAgents) throw new InvalidDataException();

        foreach (var item in agents.EnumerateArray())
        {
            string id = TurnSample.Field(item, "id");
            if (!AgentProviders.ValidSlug(id) || (selected != null && !selected.Contains(id))) continue;
            string status = TurnSample.Field(item, "status");
            if (status is not ("Active" or "Waiting" or "Idle" or "Error" or "Stale" or "Unknown") ||
                !item.TryGetProperty("updated", out var stamp) || !Timestamp(stamp, out var updated) ||
                !item.TryGetProperty("name", out var title) || title.ValueKind != JsonValueKind.String) continue;
            string name = TurnSample.Clean(title.GetString() ?? "", 130);
            if (name.Length == 0) continue;
            bool declared = status == "Idle" && item.TryGetProperty("completed", out var flag) &&
                flag.ValueKind == JsonValueKind.True;
            string summary = selected == null || (privacy && !declared)
                ? "" : TurnSample.Clean(TurnSample.Field(item, "summary"), 240);
            var row = new AgentEntry(id, privacy ? "" : "Local · " + name, status, privacy ? "" : summary, updated)
            {
                Completed = declared && TurnSample.HasReport(summary),
                PendingInput = status == "Waiting"
            };
            if (!result.TryAdd(id, row))
                throw new InvalidDataException("The feed contains duplicate agent IDs.");
        }
        return result;
    }

    private static bool Timestamp(JsonElement stamp, out DateTimeOffset updated)
    {
        updated = default;
        if (stamp.ValueKind != JsonValueKind.String || stamp.GetString() is not { Length: >= 17 } text) return false;
        bool offset = text.EndsWith('Z') || (text[^6] is '+' or '-' && text[^3] == ':');
        return offset && stamp.TryGetDateTimeOffset(out updated);
    }

    private static bool IsLocalFile(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed) return false;
        var file = new FileInfo(path);
        var chain = new Stack<DirectoryInfo>();
        for (var dir = file.Directory; dir != null; dir = dir.Parent) chain.Push(dir);
        foreach (var dir in chain)
            if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        return file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0;
    }
}
