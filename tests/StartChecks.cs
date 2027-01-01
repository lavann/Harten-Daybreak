using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

// Synthetic entries only. No application discovery, launch or real Codex history.
internal static class StartChecks
{
    private const string Agent = "aaaaaaaa-0000-4000-8000-000000000017";
    private const string Other = "bbbbbbbb-0000-4000-8000-000000000018";

    internal static void Run(string folder, Action<bool, string> expect)
    {
        var project = new StartPlace("cccccccc-0000-4000-8000-000000000001",
            "Example project", Path.Combine(folder, "project"), true, Agent);
        var files = new StartPlace("dddddddd-0000-4000-8000-000000000002",
            "Example files", Path.Combine(folder, "files"), false, null);
        var library = new StartLibrary().Put(project).Put(files)
            .Toggle(project.Key).Toggle("thread:" + Agent).Toggle(files.Key)
            .Used(files.Key).Used("thread:" + Agent).Used(project.Key);
        var groups=library.GroupPin(project.Key,"Build").GroupPin(files.Key,"Build");
        var reordered=groups.ShiftPin(files.Key,-1);
        expect(reordered.Pins[0]==files.Key && library.Pins[0]==project.Key,"move pins within groups");
        expect(reordered.Toggle(files.Key).GroupOf(files.Key)=="" && reordered.GroupOf(project.Key)=="Build","unpin removes membership");
        CheckSearch(expect);
        var tools = StartIndex.Core(new Profile(), new PulseSnapshot([], DateTimeOffset.Now, null), new StartLibrary()).ToArray();
        var centre = StartIndex.Core(new Profile { CommandCentre = true }, new PulseSnapshot([], DateTimeOffset.Now, null), new StartLibrary());
        expect(StartIndex.Find(centre, library, "snap", "Tools").Any(x => x.Key == "cmd:arrange") &&
            !tools.Any(x => x.Key == "cmd:arrange"), "Arrange windows is searchable in Command Centre");
        expect(StartIndex.Find(tools, library, "system tray", "Tools").First().Key == "cmd:daybreak-tray" &&
            StartIndex.Find(tools, library, "notifications", "Tools").First().Key == "cmd:notifications",
            "searchable tray and notifications");
        expect(StartIndex.Find(tools, library, "Daybreak Files", "Tools").First().Key == "cmd:daybreak-files" &&
            StartIndex.Find(tools, library, "Search files", "Tools").First().Key == "cmd:files",
            "the file manager and the scoped search keep distinct Start actions");
        expect(StartIndex.Find(tools,library,"System tools","Tools").First().Key=="cmd:system-tools","System tools opens from Start");
        expect(StartIndex.Find(tools, library, "Control Centre", "Tools").First().Key == "cmd:controls",
            "Control Centre is directly searchable in Start");
        expect(StartIndex.Find(tools, library, "Daily briefing", "Tools").First().Key == "cmd:briefing" &&
            StartIndex.Find(centre, library, "overnight", "All").First().Key == "cmd:briefing",
            "Daily briefing is searchable before any sources are selected");
        expect(StartIndex.Find(tools, library, "osk", "Tools").First().Key == "cmd:osk" &&
            StartIndex.Find(tools, library, "keyboard", "All").Any(e => e.Key == "cmd:osk"),
            "Windows On-Screen Keyboard is searchable by abbreviation and name");
        expect(StartIndex.Find(tools, library, "shell preview", "Tools").First().Key == "cmd:shell-preview" &&
            !tools.Any(item => item.Key.Contains("shell-lab")), "Start only offers the windowed preview");
        foreach (string word in new[] { "volume", "brightness", "battery", "bluetooth", "power" })
            expect(StartIndex.Find(tools, library, word, "All").Any(e => e.Key == "cmd:controls"),
                "system control terms reach Control Centre");
        CheckPrivacy(library, project, files, expect);
        CheckLibrary(folder, library, project, files, expect);
        CheckSettings(folder, expect);
    }

    private static void CheckSearch(Action<bool, string> expect)
    {
        StartEntry[] apps =
        [
            new("app:1", "Studio Tools", "Start", "Apps", ""),
            new("app:2", "Photo Studio", "Start", "Apps", ""),
            new("app:3", "Studio", "Start", "Apps", "")
        ];
        var library = new StartLibrary().Toggle("app:2").Toggle("app:1").Used("app:1").Used("app:2").Used("app:1");
        string[] Find(string query, string section) =>
            StartIndex.Find(apps, library, query, section).Select(item => item.Key).ToArray();
        expect(Find("  sTuDiO ", "All").SequenceEqual(["app:3", "app:1", "app:2"]),
            "exact app beats pinned prefix and partial matches");
        expect(Find("tools studio", "Apps").SequenceEqual(["app:1"]), "app search accepts reordered terms");
        expect(Find("", "Pinned").SequenceEqual(["app:2", "app:1"]), "pins retain their chosen order");
        expect(Find("", "Recent").SequenceEqual(["app:1", "app:2"]), "recent items move to front without duplicates");
        expect(Find("Studio", "Agents").Length == 0, "section filter excludes other kinds");
        expect(library.Toggle("app:2").Pins.SequenceEqual(["app:1"]), "toggle removes an existing pin");
        for (int index = 0; index < 25; index++) library = library.Used("sample:" + index);
        expect(library.Recent.SequenceEqual(Enumerable.Range(5, 20).Reverse().Select(i => "sample:" + i)),
            "only the last twenty distinct items are retained");
    }

    private static void CheckPrivacy(StartLibrary library, StartPlace project, StartPlace files, Action<bool, string> expect)
    {
        var now = new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var snapshot = new PulseSnapshot([
            new(Agent, "Helper 17", "Waiting", "Review the sample", now),
            new(Other, "Helper 18", "Active", "Other conversation", now)
        ], now, null);
        var profile = new Profile { PulseThreads = [Agent] };
        var entries = StartIndex.Core(profile, snapshot, library).ToArray();
        expect(StartIndex.Find(entries, library, "h17", "Agents") is [{ Name: "Helper 17", Attention: true }],
            "a numbered thread can be found by its short alias");
        expect(!entries.Any(item => item.Key == "thread:" + Other), "unselected thread excluded from stale snapshot");
        expect(entries.Any(item => item.Key == project.Key), "selected thread enables its linked project");

        foreach (var restricted in new[] { profile with { PulsePrivate = true }, profile with { PulseThreads = [] } })
        {
            var visible = StartIndex.Core(restricted, snapshot, library).ToArray();
            expect(StartIndex.Find(visible, library, "briefing", "All").First().Key == "cmd:briefing",
                "briefing remains available during private display and with no selected sources");
            foreach (string section in new[] { "All", "Pinned", "Recent" })
            {
                var results = StartIndex.Find(visible, library, "", section);
                expect(results.All(item => item.Kind != "Agents" && item.Key != project.Key) &&
                    results.Any(item => item.Key == files.Key),
                    $"{section} hides threads and linked projects but keeps ordinary folders (private={restricted.PulsePrivate})");
            }
            expect(StartIndex.Find(visible, library, "H17", "All").Length == 0, "hidden threads cannot match aliases");
        }
    }

    private static void CheckLibrary(string folder, StartLibrary library, StartPlace project, StartPlace files,
        Action<bool, string> expect)
    {
        string path = Path.Combine(folder, "start.json");
        expect(StartLibrary.Load(folder) is { Places.Length: 0, Pins.Length: 0, Recent.Length: 0 } &&
            !File.Exists(path), "a missing library starts empty without writing");
        library.Save(folder);
        var saved = StartLibrary.Load(folder);
        expect(saved.Places.SequenceEqual(library.Places) && saved.Pins.SequenceEqual(library.Pins) &&
            saved.Recent.SequenceEqual(library.Recent), "library preserves places, pins and recent order");
        var edited = saved.Put(project with { Name = "Renamed project" });
        expect(edited.Places.Length == 2 && edited.Places[0].Name == "Renamed project" &&
            edited.Pins.SequenceEqual(saved.Pins), "editing by ID keeps the pin and avoids duplicates");
        edited.Forget(project.Key).Save(folder);
        var removed = StartLibrary.Load(folder);
        expect(removed.Places.SequenceEqual([files]) && !removed.Recent.Contains(project.Key) &&
            !removed.Pins.Contains(project.Key) && removed.Pins.Contains("thread:" + Agent),
            "forget removes the project and its history without removing the conversation pin");

        foreach (string invalid in new[]
        {
            "{", "null", """{"Places":[null]}""", """{"Pins":[" "]}""", """{"Recent":[null]}""",
            JsonSerializer.Serialize(new { Places = new[] { files, files } }),
            JsonSerializer.Serialize(new { Places = new[] { project with { Folder = "relative" } } }),
            JsonSerializer.Serialize(new { Places = new[] { files with { ThreadId = Agent } } }),
            JsonSerializer.Serialize(new { Places = new[] { project with { ThreadId = "invalid" } } })
        })
        {
            File.WriteAllText(path, invalid);
            bool rejected = false;
            try { StartLibrary.Load(folder); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException) { rejected = true; }
            expect(rejected && File.ReadAllText(path) == invalid, "corrupt Start library stays untouched");
        }
    }

    private static void CheckSettings(string folder, Action<bool, string> expect)
    {
        string path = Path.Combine(folder, "state.json");
        File.WriteAllText(path, """{"Note":"Example note","CommandCentre":true,"PulseScale":1.2}""");
        var old = Profile.Load(folder);
        expect(old is { Note: "Example note", CommandCentre: true, ThemeName: "Daybreak",
            StartShortcut: "Ctrl+Alt+Space", PulseHeightFactor: 1.2, PulseWidthFactor: 1.2 },
            "legacy profiles gain the default theme and Start shortcut while keeping layout and content");
        foreach (string theme in new[] { "Daybreak", "Harten", "Light", "Dark" })
        foreach (string shortcut in new[] { "Ctrl+Alt+Space", "Ctrl+Alt+D", "Off" })
        {
            (old with { ThemeName = theme, StartShortcut = shortcut }).Save(folder);
            var current = Profile.Load(folder);
            expect(current.ThemeName == theme && current.StartShortcut == shortcut && current.Note == old.Note,
                $"persist {theme} theme and {shortcut} shortcut");
        }
        File.WriteAllText(path, """{"ThemeName":"Unknown","StartShortcut":"Unknown","Note":"Keep"}""");
        expect(Profile.Load(folder) is { ThemeName: "Daybreak", StartShortcut: "Off", Note: "Keep" },
            "unknown theme and shortcut fall back safely without clearing content");
    }
}
