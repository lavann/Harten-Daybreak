using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal static class ProjectJournalChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        const string a = "aaaaaaaa-0000-4000-8000-000000000001";
        const string b = "bbbbbbbb-0000-4000-8000-000000000002";
        string root = Path.Combine(folder, "project-journal-tests");
        string directory = Path.Combine(root, "journals");
        string first = Path.Combine(directory, a + ".json");
        string second = Path.Combine(directory, b + ".json");
        static bool Rejected(Action operation)
        {
            try { operation(); return false; }
            catch (Exception e) when (e is IOException or InvalidDataException) { return true; }
        }

        try
        {
            var empty = ProjectJournal.Load(root, a);
            expect(empty is { Note: "", Reminders.Length: 0, Folders.Length: 0 } && !Directory.Exists(root),
                "reading an absent journal creates nothing");
            foreach (var bad in new[] { "", "../file", Guid.Empty.ToString(), a + " ", "{" + a + "}", a.Replace("-", "") })
                expect(Rejected(() => ProjectJournal.Load(root, bad)) && Rejected(() => empty.Save(root, bad)),
                    "only nonempty canonical workspace GUIDs can address a journal");
            expect(Rejected(() => empty.Save(root, b)), "a new draft cannot switch workspace IDs");
            var sample = empty with
            {
                Note = "Check A\r\nReview café notes ☀",
                Reminders = ["Check changes", "Ask for feedback"],
                Folders = [@"C:\Example\Demo", "d:/Example files/"]
            };
            sample.Save(root, a);
            var loaded = ProjectJournal.Load(root, a.ToUpperInvariant());
            expect(loaded.Note == sample.Note && loaded.Reminders.SequenceEqual(sample.Reminders) &&
                   loaded.Folders.SequenceEqual([@"C:\Example\Demo", @"D:\Example files"]),
                "journal preserves Unicode, checklist order and normalised folder paths");
            expect(ProjectJournal.Load(root, b).Note == "" && !File.Exists(second), "workspace journals are isolated");
            expect(Rejected(() => sample.Save(root, a)), "a stale new draft cannot replace an existing journal");
            expect(Rejected(() => loaded.Save(root, b)), "loaded draft stays bound to its original workspace");

            var updated = loaded with { Note = "Updated", Reminders = [loaded.Reminders[1]] };
            updated.Save(root, a);
            expect(Rejected(() => (loaded with { Note = "Late edit" }).Save(root, a)) &&
                   ProjectJournal.Load(root, a) is { Note: "Updated", Reminders: ["Ask for feedback"] },
                "a stale editor cannot undo a concurrent completion");
            var current = ProjectJournal.Load(root, a);
            byte[] original = File.ReadAllBytes(first);
            using (var guard = new FileStream(first + ".lock", FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose))
                expect(Rejected(() => current.Save(root, a)) && File.ReadAllBytes(first).SequenceEqual(original),
                    "concurrent writers leave the existing document intact");
            var timestamp = File.GetLastWriteTimeUtc(first);
            File.WriteAllText(first, File.ReadAllText(first).Replace("Updated", "Changed"));
            File.SetLastWriteTimeUtc(first, timestamp);
            expect(Rejected(() => current.Save(root, a)) && ProjectJournal.Load(root, a).Note == "Changed",
                "same-size external edit with the original timestamp is detected");
            File.Copy(first, second);
            expect(Rejected(() => ProjectJournal.Load(root, b)), "copied journal cannot masquerade as a different workspace");
            File.Delete(second);

            var valid = ProjectJournal.Load(root, a);
            foreach (var path in new[] { @"C:\", "C:/", "/root", "local", @"C:relative", @"\\server\share",
                         @"\\?\C:\demo", @"C:\tmp\..\secret", @"D:\CON.txt", "https://example.invalid", null! })
                expect(Rejected(() => (valid with { Folders = [path] }).Save(root, a)),
                    "reject roots, relative, remote, device and invalid directory links");
            foreach (var invalid in new[]
            {
                valid with { Note = new string('n', ProjectJournal.NoteLimit + 1) },
                valid with { Note = "a\0b" },
                valid with { Reminders = [null!] },
                valid with { Reminders = ["   "] },
                valid with { Reminders = [new string('r', ProjectJournal.ReminderLength + 1)] },
                valid with { Reminders = Enumerable.Repeat("sample", ProjectJournal.ReminderLimit + 1).ToArray() },
                valid with { Folders = [@"C:\Example", "c:/EXAMPLE/"] },
                valid with { Folders = Enumerable.Range(0, 9).Select(i => $@"C:\Example\{i}").ToArray() }
            })
                expect(Rejected(() => invalid.Save(root, a)), "invalid fields are rejected before replacing a journal");
            expect(ProjectJournal.Load(root, a).Note == "Changed", "invalid edits leave the saved note intact");

            var full = valid with
            {
                Note = new string('☀', ProjectJournal.NoteLimit),
                Reminders = Enumerable.Repeat(new string('r', ProjectJournal.ReminderLength), ProjectJournal.ReminderLimit).ToArray(),
                Folders = Enumerable.Range(0, 8).Select(i => $@"C:\Example\{i}").ToArray()
            };
            full.Save(root, a);
            var last = ProjectJournal.Load(root, a);
            expect(last.Note == full.Note && last.Reminders.Length == ProjectJournal.ReminderLimit && last.Folders.Length == 8,
                "all journal limits are inclusive");
            (last with { Note = "", Reminders = [], Folders = [] }).Save(root, a);
            expect(ProjectJournal.Load(root, a) is { Note: "", Reminders.Length: 0, Folders.Length: 0 },
                "an explicitly cleared journal stays empty");

            foreach (string text in new[]
            {
                "", "{", "null", "{}", new string('x', 2 * 1024 * 1024 + 1),
                JsonSerializer.Serialize(new { Version = 2, WorkspaceId = a, Revision = Guid.NewGuid(),
                    Note = "Future", Reminders = Array.Empty<string>(), Folders = Array.Empty<string>() })
            })
            {
                File.WriteAllText(first, text);
                expect(Rejected(() => ProjectJournal.Load(root, a)) && Rejected(() => valid.Save(root, a)) &&
                       File.ReadAllText(first) == text, "malformed, oversized or newer journal is left untouched");
            }
            File.Delete(first);
            expect(Rejected(() => last.Save(root, a)) && !Directory.EnumerateFileSystemEntries(directory).Any(),
                "a deleted file stays deleted and temporary files are cleaned up");
        }
        finally
        {
            File.Delete(first);
            File.Delete(second);
            if (Directory.Exists(directory)) Directory.Delete(directory);
            if (Directory.Exists(root)) Directory.Delete(root);
        }
    }
}
