using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal static class WorkProfileChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        string root = Directory.CreateDirectory(Path.Combine(folder, "profiles-" + Guid.NewGuid().ToString("N"))).FullName;
        string path = Path.Combine(root, WorkspaceStore.FileName);
        static string Id() => Guid.NewGuid().ToString("D");
        static bool Rejected(Action action)
        {
            try { action(); return false; }
            catch (InvalidDataException) { return true; }
        }
        WorkspaceStore Save(WorkspaceStore store)
        {
            store.Save(root);
            return WorkspaceStore.Load(root);
        }

        try
        {
            var empty = WorkspaceStore.Load(root);
            var defaults = empty.AvailableProfiles;
            expect(defaults is [
                { Name: "Coding", MeterSeconds: 2, PulseSeconds: 5, PauseWeather: false },
                { Name: "Gaming", MeterSeconds: 10, PulseSeconds: 30, PauseWeather: true },
                { Name: "Deep work", MeterSeconds: 5, PulseSeconds: 10, PauseWeather: true }] &&
                defaults.All(p => p.Valid && p.BackgroundApps.Length == 0), "built-ins have safe intervals and no app rules");
            var coding = defaults[0];
            var gaming = defaults[1];
            defaults[0] = gaming;
            expect(empty.AvailableProfiles[0].Id == coding.Id && empty.FindProfile(null) == null &&
                empty.FindProfile(coding.Id.ToUpperInvariant())?.Name == "Coding" && !File.Exists(path),
                "stable independent defaults without creating a file");

            var area = new WorkspaceBounds(0, 0, 1280, 720);
            var window = new WorkspaceWindow("app", "Example", "session", "opaque", "display", area, area, "Normal");
            var layout = new Workspace(Id(), "Layout", DateTimeOffset.UnixEpoch, [window]);
            var project = layout with { Id = Id(), Name = "Project", ProjectItems = [new("Web", "https://example.test/")] };
            var v1 = Save(empty.Put(layout));
            string legacy = File.ReadAllText(path);
            expect(v1.Version == 1 && v1.Profiles == null && !legacy.Contains("Profiles") && !legacy.Contains("WorkProfileId"),
                "legacy layout-only JSON has no profile fields");
            var v2 = Save(v1.Put(project));
            string oldJson = File.ReadAllText(path);
            expect(v2.Version == 2 && v2.AvailableProfiles.Length == 3 &&
                !oldJson.Contains("Profiles") && !oldJson.Contains("WorkProfileId"), "projects retain version two");

            var linked = layout with { WorkProfileId = coding.Id };
            var linkedProject = project with { WorkProfileId = coding.Id.ToUpperInvariant() };
            var changed = v2.Put(linked).Put(linkedProject);
            expect(File.ReadAllText(path) == oldJson && v2.Items.All(w => w.WorkProfileId == null),
                "editing links is staged and leaves the source and disk untouched");
            var saved = Save(changed);
            expect(saved.Version == 3 && saved.Profiles == null && saved.Items.Length == 2 &&
                saved.Items.All(w => saved.FindProfile(w.WorkProfileId)?.Id == coding.Id),
                "a link to a built-in requires version three and resolves after restart");
            expect(linkedProject.LayoutOnly().WorkProfileId == null && linkedProject.WorkProfileId != null,
                "layout-only restores ignore work profiles without changing the saved link");
            expect(Save(saved.Put(layout).Put(project)).Version == 2 && Save(v1.Put(linked).Put(layout)).Version == 1,
                "removing the last link restores the previous compatible format");

            var rule = new WorkApp("Example.exe", new string('A', 64));
            var renamed = coding with { Name = "  Writing  ", PulseSeconds = 15, BackgroundApps = [rule] };
            var updated = Save(saved.PutProfile(renamed));
            expect(updated.Version == 3 && updated.AvailableProfiles.Length == 3 &&
                updated.Items.All(w => updated.FindProfile(w.WorkProfileId) is
                    { Name: "Writing", PulseSeconds: 15, BackgroundApps.Length: 1 }) &&
                updated.FindProfile(coding.Id)!.BackgroundApps[0] == rule && saved.FindProfile(coding.Id)?.Name == "Coding",
                "rename, cadence and app rules survive restart without replacing IDs or mutating the old store");
            var another = layout with { Id = Id(), Name = "Third", WorkProfileId = gaming.Id };
            var removed = Save(updated.Put(another).RemoveProfile(coding.Id.ToUpperInvariant()));
            expect(removed.Items.Count(w => w.WorkProfileId == null) == 2 && removed.FindProfile(coding.Id) == null &&
                removed.Items.Single(w => w.Id == another.Id).WorkProfileId == gaming.Id && updated.Items.All(w => w.WorkProfileId != null),
                "deletion unlinks every matching workspace and retains unrelated links in the same file");
            expect(Rejected(() => removed.Put(linked)), "a deleted built-in is no longer linkable");
            foreach (var profile in removed.AvailableProfiles) removed = removed.RemoveProfile(profile.Id);
            var none = Save(removed);
            expect(none is { Version: 3, Profiles.Length: 0 } && none.AvailableProfiles.Length == 0 &&
                none.Items.All(w => w.WorkProfileId == null), "deleting all profiles is distinct from never customising them");

            var custom = coding with { Id = Id(), Name = "Custom" };
            var more = Save(v1.PutProfile(custom));
            expect(more.Version == 3 && more.AvailableProfiles.Length == 4 && more.FindProfile(custom.Id) != null,
                "an unlinked custom profile is protected by version three");
            expect(Save(more.RemoveProfile(custom.Id)).Version == 1 && Save(v2.PutProfile(coding)).Version == 2,
                "unchanged built-ins do not force a format upgrade");
            expect(Save(v1 with { Profiles = WorkProfile.Defaults }) is { Version: 1, Profiles: null },
                "saving an unchanged list of defaults also preserves legacy compatibility");
            expect(Save(updated.PutProfile(coding).Put(layout).Put(project)) is { Version: 2, Profiles: null },
                "reverting all profile changes restores the project-only format");

            var maxRules = Enumerable.Range(1, 32).Select(i => new WorkApp($"Example{i}.exe", i.ToString("X64"))).ToArray();
            expect((coding with { Name = new string('x', 60), BackgroundApps = maxRules }).Valid,
                "accept exactly sixty characters and thirty-two distinct apps");
            foreach (var invalid in new[] { coding with { Id = "bad" }, coding with { Id = Guid.Empty.ToString() },
                coding with { Name = "  " }, coding with { Name = "name\t" }, coding with { Name = new string('a', 61) },
                coding with { MeterSeconds = 3 }, coding with { PulseSeconds = 2 }, coding with { BackgroundApps = null! },
                coding with { BackgroundApps = [null!] }, coding with { BackgroundApps = [new("Example.exe", "bad")] },
                coding with { BackgroundApps = [rule, rule with { Name = "Another.exe" }] },
                coding with { BackgroundApps = [.. maxRules, rule] } })
                expect(!invalid.Valid && Rejected(() => empty.PutProfile(invalid)), "reject invalid profile before staging it");
            expect(Rejected(() => empty.PutProfile(custom with { Name = "  cOdInG " })),
                "profile names are unique after trimming without regard to case");
            expect(Rejected(() => empty.Put(layout with { WorkProfileId = Id() })) &&
                !(layout with { WorkProfileId = Guid.Empty.ToString() }).Valid &&
                !(layout with { WorkProfileId = "not-a-guid" }).Valid, "refuse missing or malformed profile links");

            var full = Enumerable.Range(0, 64).Select(i => coding with { Id = Id(), Name = $"Mode {i}" }).ToArray();
            var atLimit = Save(empty with { Profiles = full });
            expect(atLimit.AvailableProfiles.Length == 64 && Rejected(() => atLimit.PutProfile(custom)) &&
                atLimit.PutProfile(full[0] with { Name = "Renamed" }).AvailableProfiles.Length == 64,
                "allow editing but prevent exceeding sixty-four profiles");
            foreach (var bad in new[]
            {
                updated with { Profiles = [null!] }, updated with { Profiles = [.. full, coding] },
                updated with { Profiles = [coding, gaming with { Id = coding.Id.ToUpperInvariant() }] },
                updated with { Profiles = [coding, gaming with { Name = " coding " }] },
                updated with { Profiles = [coding with { PulseSeconds = 31 }] },
                updated with { Items = [layout with { WorkProfileId = Id() }] },
                updated with { Version = 99 }
            })
            {
                string before = File.ReadAllText(path);
                expect(Rejected(() => bad.Save(root)) && before == File.ReadAllText(path),
                    "reject invalid saves before touching the existing library");
                string damaged = JsonSerializer.Serialize(bad);
                File.WriteAllText(path, damaged);
                expect(Rejected(() => WorkspaceStore.Load(root)) && File.ReadAllText(path) == damaged,
                    "reject broken profile libraries on load and preserve their bytes");
            }
            File.WriteAllText(path, JsonSerializer.Serialize(updated with { Version = 2 }));
            expect(Rejected(() => WorkspaceStore.Load(root)), "version two cannot silently include linked profiles");
            expect(Directory.EnumerateFiles(root).Single() == path, "all changes use one atomic library file");
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(root);
        }
    }
}
