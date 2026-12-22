using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal static class WorkspaceTargetChecks
{
    private static readonly string ProfileKey = new('A', 64);

    internal static void Run(string folder, Action<bool, string> expect)
    {
        WorkspaceTarget Create(string kind, string value, string? key = null)
        {
            if (!WorkspaceTarget.TryCreate(kind, value, key, out var target, out var error) ||
                target == null || !target.Valid || error.Length != 0)
                throw new InvalidOperationException("Expected a valid synthetic workspace target.");
            return target;
        }

        void Reject(string kind, string value, string? key = null)
        {
            var raw = new WorkspaceTarget(kind, value, key);
            expect(!WorkspaceTarget.TryCreate(kind, value, key, out var target, out var error) && target == null &&
                error.Length > 0 && !raw.Valid && raw.StartInfo() == null, $"reject unsafe {kind} target");
        }

        var web = Create("Web", "HTTPS://Example.invalid:443/a/../build?name=one%20two&level=2#results");
        expect(web.Value == "https://example.invalid/build?name=one%20two&level=2#results",
            "normalize web authority and path without losing query or fragment");
        var browser = web.StartInfo();
        expect(browser is { UseShellExecute: true, Verb: "open" } && browser.FileName == web.Value &&
            browser.ArgumentList.Count == 0 && browser.Arguments == "", "default browser receives only a URL");
        foreach (string url in new[] { "http://localhost:5173", "http://127.0.0.1", "https://[::1]:8080/build" })
            expect(Create("Web", url).StartInfo() != null, "loopback URLs are valid without contacting a service");
        expect(WorkspaceTarget.Same(Create("Web", "https://münchen.invalid"),
            Create("Web", "https://xn--mnchen-3ya.invalid/")), "normalize international domain names");
        expect(!WorkspaceTarget.Same(web, web with { Value = web.Value.Replace("build", "Build") }),
            "preserve case-sensitive web paths");
        var chrome = Create("Web", web.Value, ProfileKey);
        expect(chrome.StartInfo() == null && !WorkspaceTarget.Same(web, chrome) &&
            WorkspaceTarget.ValidSet([web, chrome, chrome with { ChromeKey = new string('B', 64) }]),
            "Chrome bindings never fall back to the default browser and distinct profiles may share a URL");
        foreach (var key in new[] { "", "Default", "Profile 1", ProfileKey.ToLowerInvariant(), ProfileKey[..63],
            new string('G', 64), "--user-data-dir=other" }) Reject("Web", web.Value, key);

        foreach (string unsafeUrl in new[]
        {
            "", "example.invalid", "//example.invalid", "https:", "https:///missing-host", "https://bad host/",
            "javascript:alert(1)", @"file:///C:/example", "data:text/plain,example", "ftp://example.invalid",
            "ms-settings:", "shell:AppsFolder", "codex://threads/new", "--new-window", "https://example.invalid --other",
            "https://example.invalid/\" --flag", "https://example.invalid\n", "http://example.invalid/%0d%0A",
            @"https:\\example.invalid", "https://@example.invalid", "https://user:password@example.invalid/",
            "http://user@example.invalid", "http://bad.invalid:65536", "https://example.invalid/" + new string('x', 8192)
        }) Reject("Web", unsafeUrl);

        Reject("Process", "tool.exe");
        foreach (string kind in new[] { "Folder", "Terminal" })
        {
            Reject(kind, folder, ProfileKey);
            foreach (string invalid in new[]
            {
                "", "relative", "C:relative", @"\rooted", @"\\invalid.example\share", @"\\?\C:\work",
                @"\\.\pipe\ignored", "//server/share", "file:///C:/work", "https://example.invalid",
                @"C:\one\..\two", @"C:\work\.", @"C:\work\NUL.txt", @"C:\COM1", @"C:\work:stream",
                @"C:\work\bad?", @"C:\work\bad.", "C:\\bad\nfolder", "C:\\\" -Command test", "-NoExit"
            }) Reject(kind, invalid);
        }

        string fixture = Path.Combine(folder, "Target project & examples");
        string file = Path.Combine(fixture, "ordinary.txt");
        var place = Create("Folder", fixture + @"\");
        var terminal = Create("Terminal", fixture);
        expect(!WorkspaceTarget.AvailableFolder(fixture) && place.StartInfo() == null && terminal.StartInfo() == null,
            "unavailable local paths can be saved but cannot be launched");
        expect(WorkspaceTarget.Same(place, Create("Folder", fixture.ToLowerInvariant().Replace('\\', '/'))) &&
            !WorkspaceTarget.Same(place, terminal), "folder aliases match independently of terminal actions");
        Directory.CreateDirectory(fixture);
        try
        {
            File.WriteAllText(file, "fixture");
            expect(!WorkspaceTarget.AvailableFolder(file) && Create("Folder", file).StartInfo() == null,
                "ordinary files cannot be opened as folders");
            var explorer = place.StartInfo();
            expect(explorer is { UseShellExecute: true, Verb: "open" } && explorer.FileName == place.Value &&
                explorer.ArgumentList.Count == 0, "folder launcher opens only the existing directory");
            var shell = terminal.StartInfo();
            expect(shell is { UseShellExecute: false, Arguments: "" } && shell.FileName ==
                Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe") &&
                shell.WorkingDirectory == terminal.Value && shell.ArgumentList.SequenceEqual(["-NoLogo", "-NoProfile", "-NoExit"]),
                "terminal uses a fixed executable and switches, with the path only as the working directory");
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(fixture);
        }
        expect(!WorkspaceTarget.AvailableFolder(place.Value) && place.Valid && terminal.Valid && terminal.StartInfo() == null,
            "availability is rechecked after a directory disappears");
        var area = new WorkspaceBounds(0, 0, 1280, 720);
        var legacy = JsonSerializer.Deserialize<Workspace>(JsonSerializer.Serialize(new
        {
            Id = "aaaaaaaa-0000-4000-8000-000000000019", Name = "Older layout",
            Saved = DateTimeOffset.UnixEpoch, Windows = new[]
            {
                new WorkspaceWindow("sample", "Example", "window", "", "Display", area, area, "Normal")
            }
        }));
        expect(legacy is { Valid: true, ProjectItems.Length: 0 }, "older layouts load without launch targets");
        expect(WorkspaceTarget.ValidSet([]) && !WorkspaceTarget.ValidSet(null) && !WorkspaceTarget.ValidSet([null!]),
            "distinguish empty target lists from corrupt records");
        expect(WorkspaceTarget.ValidSet([web, place, terminal]) && !WorkspaceTarget.ValidSet([web, web]) &&
            !WorkspaceTarget.ValidSet([place, place with { Value = fixture.ToLowerInvariant() }]) &&
            !WorkspaceTarget.ValidSet([web, new WorkspaceTarget("Web", "javascript:example")]),
            "validate each target and reject duplicate actions");
        var targets = Enumerable.Range(1, 25).Select(i => Create("Web", $"https://example.invalid/{i}")).ToArray();
        expect(WorkspaceTarget.Limit == 24 && WorkspaceTarget.ValidSet(targets[..24]) && !WorkspaceTarget.ValidSet(targets),
            "limit one workspace to 24 targets");
        var restored = JsonSerializer.Deserialize<WorkspaceTarget[]>(JsonSerializer.Serialize(new[] { web, chrome, terminal }));
        expect(WorkspaceTarget.ValidSet(restored) && restored!.SequenceEqual([web, chrome, terminal]),
            "targets preserve order and profile keys across reload");
    }
}
