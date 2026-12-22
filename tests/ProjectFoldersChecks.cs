using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Daybreak;

internal static class ProjectFoldersChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        const string config = "[core]\nrepositoryformatversion = 0\nbare = false\nfilemode = false\n";
        expect(ProjectFolders.AllowedConfig(config + "[remote \"origin\"]\nurl = https://example.test/demo.git\n"),
            "normal local checkout settings");
        foreach (string extra in new[] { "[include]\npath = elsewhere", "[includeIf \"gitdir:*\"]\npath = elsewhere",
            "fsmonitor = example", "hooksPath = sibling", "worktree = ..", "[filter \"example\"]\nclean = example",
            "[diff \"example\"]\ntextconv = example", "[credential]\nhelper = example", "bare = true", "filemode = x\\" })
            expect(!ProjectFolders.AllowedConfig(config + extra), "reject potentially executable or redirected configuration");
        const string status = "# branch.oid (initial)\0# branch.head main\0" +
            "1 M. tracked\0? untracked\nname\0u conflict\0" + "2 R. renamed\0? old path\0";
        expect(ProjectFolders.ParseStatus(status, out var oid, out int changes) && oid == "(initial)" && changes == 4,
            "count changes, conflicts and untracked files without counting a rename twice");
        expect(!ProjectFolders.ParseStatus(status.TrimEnd('\0'), out _, out _) &&
            !ProjectFolders.ParseStatus(status + "2 R. incomplete\0", out _, out _), "never report a partial change count");
        expect(!ProjectFolders.SafeDirectory(@"\\server\share") && !ProjectFolders.SafeDirectory("..") &&
            !ProjectFolders.SafeDirectory(@"C:\"), "no network, relative or drive-wide scans");
        bool cancelled = false;
        try { ProjectFolders.ReadAsync([], new CancellationToken(true)).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { cancelled = true; }
        expect(cancelled, "pre-cancelled scans do not start");

        string root = Directory.CreateTempSubdirectory("DaybreakFolders-").FullName;
        try
        {
            var sample = Directory.CreateDirectory(Path.Combine(root, "Local sample")).FullName;
            string source = Path.Combine(sample, "notes.txt");
            File.WriteAllText(source, "example");
            foreach (string ignored in new[] { "build", "vendor", "obj", "node_modules", ".hidden" })
                File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(sample, ignored)).FullName, "skip.txt"), "");
            var overview = Read(sample, sample, Path.Combine(root, "missing"));
            expect(overview.Recent is [{ RelativePath: "notes.txt" }] && overview.Repositories.Count == 0 &&
                overview.Warning != null, "recent metadata skips build outputs, hidden folders and repeated roots");
            var at = DateTime.UnixEpoch.AddYears(50);
            File.SetLastWriteTimeUtc(source, at);
            for (int i = 1; i <= 16; i++)
            {
                string file = Path.Combine(sample, $"example-{i}.txt");
                File.WriteAllText(file, "");
                File.SetLastWriteTimeUtc(file, at.AddMinutes(i));
            }
            var latest = Read(sample).Recent;
            expect(latest.Count == 12 && latest[0].RelativePath == "example-16.txt" && latest[^1].RelativePath == "example-5.txt",
                "metadata list retains the newest twelve entries");
            string checkout = Directory.CreateDirectory(Path.Combine(root, "Sample repo")).FullName;
            string admin = Directory.CreateDirectory(Path.Combine(checkout, ".git")).FullName;
            string settings = Path.Combine(admin, "config");
            File.WriteAllText(settings, config);
            File.WriteAllText(Path.Combine(admin, "HEAD"), "ref: refs/heads/main\n");
            Directory.CreateDirectory(Path.Combine(admin, "refs", "heads"));
            Directory.CreateDirectory(Path.Combine(admin, "objects"));
            string tree = Object(admin, "tree", "");
            string? parent = null;
            for (int i = 1; i <= 4; i++)
            {
                const string who = "Example <example@example.test> 1600000000 +0000";
                parent = Object(admin, "commit", $"tree {tree}\n" + (parent == null ? "" : $"parent {parent}\n") +
                    $"author {who}\ncommitter {who}\n\nSample {i}\n");
            }
            File.WriteAllText(Path.Combine(admin, "refs", "heads", "main"), parent + "\n");
            File.WriteAllText(Path.Combine(checkout, "one.txt"), "");
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(checkout, "src")).FullName, "two.txt"), "");
            var repo = Read(checkout).Repositories.Single();
            expect(repo.Branch == "main", "branch read from selected checkout");
            if (ProjectFolders.TrustedGit() != null)
            {
                expect(repo.Changes == 2, "Git counts individual untracked files including nested paths");
                expect(repo.Commits.Count == 3 && repo.Commits[0].EndsWith("Sample 4", StringComparison.Ordinal) &&
                    repo.Commits[2].EndsWith("Sample 2", StringComparison.Ordinal), "three most recent local commit subjects");
            }
            else expect(repo.Changes == null && repo.Warning != null, "no guessed Git status without trusted Git");
            expect(!File.Exists(Path.Combine(admin, "index")) && !File.Exists(Path.Combine(admin, "index.lock")) &&
                File.ReadAllText(settings) == config, "inspection never creates an index or changes repository settings");

            string linked = Directory.CreateDirectory(Path.Combine(root, "Linked checkout")).FullName;
            string metadata = Directory.CreateDirectory(Path.Combine(admin, "worktrees", "linked")).FullName;
            File.WriteAllText(Path.Combine(linked, ".git"), $"gitdir: {metadata}\n");
            File.WriteAllText(Path.Combine(metadata, "gitdir"), Path.Combine(linked, ".git") + "\n");
            File.WriteAllText(Path.Combine(metadata, "commondir"), "../..\n");
            File.WriteAllText(Path.Combine(metadata, "HEAD"), parent + "\n");
            var worktree = Read(linked).Repositories.Single();
            expect(worktree.Branch.StartsWith("Detached", StringComparison.Ordinal) &&
                (ProjectFolders.TrustedGit() == null || worktree is { Changes: 0, Commits.Count: 3 }),
                "linked worktree uses its own HEAD and shared local objects");
            File.WriteAllText(Path.Combine(metadata, "gitdir"), Path.Combine(sample, ".git") + "\n");
            expect(Read(linked).Repositories.Single() is { Changes: null, Warning: not null }, "require a reciprocal worktree marker");
            string alternates = Path.Combine(Directory.CreateDirectory(Path.Combine(admin, "objects", "info")).FullName, "alternates");
            File.WriteAllText(alternates, "../another-store\n");
            expect(Read(checkout).Repositories.Single() is { Changes: null, Warning: not null }, "decline alternate object directories");
            File.Delete(alternates);
            File.WriteAllText(settings, config + "[include]\npath = elsewhere\n");
            expect(Read(checkout).Repositories.Single() is { Changes: null, Warning: not null },
                "unsafe configuration leaves status unknown instead of claiming a clean tree");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static FolderOverview Read(params string[] paths) =>
        ProjectFolders.ReadAsync(paths, CancellationToken.None).GetAwaiter().GetResult();

    // Construct a small, deterministic Git object graph directly in the private fixture.
    // No identity lookup, repository initialisation, Git writes or commit hooks are involved.
    private static string Object(string folder, string kind, string body)
    {
        byte[] value = Encoding.UTF8.GetBytes($"{kind} {Encoding.UTF8.GetByteCount(body)}\0{body}");
        string id = Convert.ToHexString(SHA1.HashData(value)).ToLowerInvariant();
        string directory = Directory.CreateDirectory(Path.Combine(folder, "objects", id[..2])).FullName;
        using var stream = File.Create(Path.Combine(directory, id[2..]));
        using var compressed = new ZLibStream(stream, CompressionLevel.Fastest);
        compressed.Write(value);
        return id;
    }
}
