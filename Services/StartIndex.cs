using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Daybreak;

// Project membership is explicit. No repository scan or prompt history is needed.
internal sealed record StartPlace(string Id, string Name, string Folder, bool Project, string? ThreadId)
{
    internal bool Valid => Guid.TryParseExact(Id, "D", out _) &&
        !string.IsNullOrWhiteSpace(Name) && Name.Length <= 100 &&
        !string.IsNullOrWhiteSpace(Folder) && Folder.Length <= 32767 &&
        Path.IsPathFullyQualified(Folder) && Folder.Length >= 3 && char.IsAsciiLetter(Folder[0]) &&
        Folder[1] == ':' && Folder[2] == '\\' && Folder.IndexOfAny(Path.GetInvalidPathChars()) < 0 &&
        (ThreadId == null || (Project && AgentEntry.ConversationUrl(ThreadId) != null));
    internal string Key => "place:" + Id;
    internal bool VisibleTo(Profile profile) =>
        ThreadId == null || (!profile.PulsePrivate && profile.PulseThreads.Contains(ThreadId));
}

internal sealed record StartLibrary
{
    public StartPlace[] Places { get; init; } = [];
    public string[] Pins { get; init; } = [];
    public Dictionary<string,string> Groups {get;init;}=[];
    internal string GroupOf(string key)=>Groups.GetValueOrDefault(key,"");
    internal StartLibrary GroupPin(string key,string text)
    {
        var group=text.Trim();
        if(group.Length>40 || group.Any(char.IsControl))throw new ArgumentException("Use up to 40 printable characters.");
        var updated=new Dictionary<string,string>(Groups);
        if(group.Length==0)updated.Remove(key);
        else if(Pins.Contains(key))updated[key]=group;
        return this with {Groups=updated};
    }
    internal StartLibrary ShiftPin(string key,int direction)
    {
        var copy=Pins.ToArray();
        int from=Array.IndexOf(copy,key);
        if(from<0 || direction is not (-1 or 1))return this;
        for(int to=from+direction;to>=0 && to<copy.Length;to+=direction)
        {
            if(!GroupOf(key).Equals(GroupOf(copy[to]),StringComparison.OrdinalIgnoreCase))continue;
            (copy[from],copy[to])=(copy[to],copy[from]);break;
        }
        return this with {Pins=copy};
    }
    public string[] Recent { get; init; } = [];

    internal StartLibrary Toggle(string key) => GroupPin(key,"") with
    {
        Pins = Pins.Contains(key) ? Pins.Where(id => id != key).ToArray() : [.. Pins, key]
    };
    internal StartLibrary Used(string key) => this with
    {
        Recent = Recent.Prepend(key).Distinct().Take(20).ToArray()
    };
    internal StartLibrary Forget(string key) => GroupPin(key,"") with
    {
        Places = Places.Where(x => x.Key != key).ToArray(),
        Recent = Recent.Where(x => x != key).ToArray(),
        Pins = Pins.Where(x => x != key).ToArray()
    };
    internal StartLibrary Put(StartPlace place)
    {
        if (!place.Valid) throw new InvalidDataException();
        var copy = Places.ToList();
        int index = copy.FindIndex(x => x.Id == place.Id);
        if (index >= 0) copy[index] = place;
        else copy.Add(place);
        return this with { Places = copy.ToArray() };
    }

    internal static StartLibrary Load(string folder)
    {
        var file = Path.Combine(folder, "start.json");
        if (!File.Exists(file)) return new();
        var library = JsonSerializer.Deserialize<StartLibrary>(File.ReadAllText(file));
        if (library?.Places == null || library.Groups==null || library.Groups.Any(pair=>pair.Value==null || pair.Value.Length>40 || pair.Value.Any(char.IsControl)) || library.Pins == null || library.Recent == null ||
            library.Places.Any(p => p == null || !p.Valid) ||
            library.Places.Select(x => x.Id).Distinct().Count() != library.Places.Length ||
            library.Pins.Concat(library.Recent).Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("Invalid Daybreak Start library.");
        return library with { Pins = library.Pins.Distinct().ToArray(), Recent = library.Recent.Distinct().Take(20).ToArray() };
    }

    internal void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        var tmp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, Path.Combine(folder, "start.json"), true);
        }
        finally { File.Delete(tmp); }
    }
}

internal sealed record StartEntry(string Key, string Name, string Detail, string Kind, string Icon,
    string Status = "", DateTimeOffset? Updated = null)
{
    internal FileHit? File { get; init; }
    internal bool Attention => Status is "Waiting" or "Error";
    internal string Alias { get; } = Kind == "Agents" ? Abbreviations(Name) : "";

    // A thread titled "Reviewer 12" is also searchable as "R12".
    private static string Abbreviations(string title) => string.Join(' ',
        Regex.Matches(title, @"\b(\p{L})\p{L}*\s+(\d+)\b", RegexOptions.NonBacktracking)
            .Select(x => x.Groups[1].Value + x.Groups[2].Value));
}

internal static class StartIndex
{
    internal static IEnumerable<StartEntry> Core(Profile profile, PulseSnapshot snapshot, StartLibrary library)
    {
        if (!profile.PulsePrivate && snapshot.Error == null)
        {
            foreach (var row in snapshot.Agents)
                if (profile.PulseThreads.Contains(row.Id) && AgentProviders.ValidId(row.Id) &&
                    !string.IsNullOrWhiteSpace(row.Name))
                    yield return new((row.CanOpen ? "thread:" : "status:") + row.Id, row.Name,
                        row.Summary, "Agents", row.CanOpen ? "\uE8BD" : "\uE9D9", row.Status, row.Updated);
        }
        foreach (var place in library.Places)
        {
            if (!place.VisibleTo(profile)) continue;
            var prefix = place.ThreadId != null ? "Folder + Codex  ·  " : "";
            yield return new(place.Key, place.Name, prefix + place.Folder, place.Project ? "Projects" : "Folders",
                place.Project ? "\uE943" : "\uE8B7");
        }
        if (!profile.PulsePrivate)
            yield return new("cmd:files", "Search files", "Search folders and choose where to look", "Tools", "\uE721");
        if (!profile.PulsePrivate)
            yield return new("cmd:agent-search", "Agent Search", "Find messages across Codex conversations", "Tools", "\uE8BD");
        yield return new("cmd:daybreak-files", "Daybreak Files", "File explorer, tabs, split view and favourites", "Tools", "\uE8B7");
        if (profile.CommandCentre)
            yield return new("cmd:arrange", "Arrange windows", "Snap, centre, minimise or move windows across displays", "Tools", "\uE89F");
        yield return new("cmd:daybreak-tray", "Daybreak tray", "System tray, battery, network, volume and brightness", "Tools", "\uE74A");
        yield return new("cmd:notifications", "Notifications", "Daybreak alerts, unread items and quiet mode", "Tools", "\uEA8F");
        yield return new("cmd:project-centre", "Project Centre", "Workspaces, agents, Git, files and project notes", "Tools", "\uE821");
        yield return new("cmd:briefing", "Daily briefing", "Overnight progress, blockers, decisions and where to resume", "Tools", "\uE8A1");
        yield return new("cmd:connections", "Agent connections", "Live updates and permission hooks for Codex and Claude Code", "Tools", "\uE774");
        yield return new("cmd:attention", "My Attention", "Decisions, errors and reports to review", "Tools", "\uEA8F");
        yield return new("cmd:pulse", "Agent Pulse", "View selected agents", "Tools", "\uE9D9");
        yield return new("cmd:note", "Quick note", "Read or edit your desktop note", "Tools", "\uE70B");
        yield return new("cmd:reminders", "Reminders", "Manage the desktop checklist", "Tools", "\uE8FD");
        yield return new("cmd:settings", "Daybreak settings", "Themes, desktop profiles and shortcuts", "Tools", "\uE713");
        yield return new("cmd:personalise", "Personalise desktop", "Wallpaper, desktop icons, taskbar and shortcuts", "Tools", "\uE771");
        yield return new("cmd:gallery", "Widget gallery", "Clocks, focus and custom desktop widgets", "Tools", "\uE80A");
        yield return new("cmd:tasks", "Daybreak Task Manager", "Live processes, CPU and memory", "Tools", "\uE950");
        yield return new("cmd:resources", "Resource Intelligence", "Coding focus, memory growth and Windows services", "Tools", "\uE9D9");
        yield return new("cmd:performance", "Performance", "Daybreak resource use, CPU, memory and search index", "Tools", "\uEC4A");
        yield return new("cmd:sessions", "Sessions", "Save and restore apps, window layouts and Files tabs", "Tools", "\uE81C");
        yield return new("cmd:session-signin", "Restore at sign-in", "Start Daybreak and recover your last session after a reboot", "Tools", "\uE823");
        yield return new("cmd:activity", "Agent Activity", "Codex, Claude Code, VS Code and local feeds", "Tools", "\uE9D2");
        yield return new("cmd:automation", "Local automation", "Activity rules, bookmarks and suggested actions", "Tools", "\uE945");
        yield return new("cmd:system-tools","System tools","Services, memory, Windows Update, security, startup, lock, sign out, restart, shutdown","Tools","\uE90F");
        yield return new("cmd:controls", "Control Centre", "Volume, mute, brightness, displays, network, Bluetooth, battery and power", "Tools", "\uE713");
        yield return new("cmd:osk", "On-Screen Keyboard", "Show or restore the Windows accessibility keyboard · OSK", "Tools", "\uE765");
        yield return new("cmd:shell-preview", "Daybreak Shell preview", "Try the prototype desktop in a window", "Tools", "\uE7F4");
        yield return new("cmd:taskmgr", "Windows Task Manager", "System activity", "Tools", "\uE950");
        yield return new("cmd:sound", "Sound settings", "Windows audio devices", "Tools", "\uE767");
        yield return new("cmd:network", "Network settings", "Windows network connections", "Tools", "\uE774");
    }

    internal static StartEntry[] Find(IEnumerable<StartEntry> source, StartLibrary library, string query, string section)
    {
        query = query.Trim();
        string[] words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        const StringComparison compare = StringComparison.OrdinalIgnoreCase;
        bool Filter(StartEntry e) => section switch
        {
            "All" => true,
            "Pinned" => library.Pins.Contains(e.Key),
            "Recent" => library.Recent.Contains(e.Key),
            _ => e.Kind == section
        };
        int Rank(StartEntry e)
        {
            if (query.Length == 0) return 0;
            if (e.Name.Equals(query, compare) || e.Alias.Split(' ').Contains(query, StringComparer.OrdinalIgnoreCase)) return 0;
            if (e.Name.StartsWith(query, compare)) return 1;
            string search = $"{e.Name} {e.Alias} {e.Status} {e.Kind} {library.GroupOf(e.Key)}";
            if (e.Kind is "Folders" or "Projects" or "Tools") search += " " + e.Detail;
            if (words.All(w => search.Contains(w, compare))) return 2;
            if (query.Length is >= 3 and <= 64 && query.IndexOfAny([':', '"', '\\', '/']) < 0)
            {
                int score = FileMatcher.NameScore(e.Name, query);
                if (score > 0) return int.MaxValue - Math.Min(score, int.MaxValue - 3);
            }
            return int.MaxValue;
        }
        int Priority(StartEntry e)
        {
            int pin = Array.IndexOf(library.Pins, e.Key), last = Array.IndexOf(library.Recent, e.Key);
            if (section == "Recent") return last;
            if (pin >= 0) return pin;
            if (e.Attention) return 10000;
            if (last >= 0) return 10001 + last;
            if (e.Status == "Active") return 10100;
            if (e.Kind == "Workspaces") return 10101;
            if (e.Kind is "Projects" or "Folders") return 10101;
            if (e.Kind == "Agents") return 10102;
            if (e.Kind == "Tools") return 10103;
            return 10104;
        }
        return source.Where(Filter).Select(entry => (entry, rank: Rank(entry))).Where(x => x.rank < int.MaxValue)
            .OrderBy(x => x.rank).ThenBy(x=>section=="Pinned"?library.GroupOf(x.entry.Key):"",StringComparer.CurrentCultureIgnoreCase).ThenBy(x => Priority(x.entry)).ThenByDescending(x => x.entry.Updated)
            .ThenBy(x => x.entry.Name, StringComparer.CurrentCultureIgnoreCase).Select(x => x.entry).ToArray();
    }
}
