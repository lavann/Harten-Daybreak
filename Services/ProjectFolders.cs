using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

internal sealed record FolderOverview(IReadOnlyList<ProjectRepo> Repositories, IReadOnlyList<ProjectFile> Recent, string? Warning);
internal sealed record ProjectRepo(string Folder, string Branch, int? Changes, IReadOnlyList<string> Commits, string? Warning);
internal sealed record ProjectFile(string Folder, string RelativePath, DateTimeOffset Modified);

internal static class ProjectFolders
{
    private const int RootLimit = 32, FileLimit = 4096, RecentLimit = 12;
    private const string UnsafeRepo = "Git inspection skipped. Check the repository configuration and local links.";
    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "build", "dist", "out", "artifacts", "target", "packages", "vendor", "node_modules",
        "coverage", "venv", "__pycache__", "bower_components", "generated", "TestResults"
    };

    internal static bool SafeDirectory(string path) => path is { Length: > 3 } &&
        Path.TrimEndingDirectorySeparator(path).Length > 3 && WorkspaceTarget.AvailableFolder(path);

    internal static Task<FolderOverview> ReadAsync(IReadOnlyList<string> folders, CancellationToken token, bool allowGit = true)
    {
        var roots = folders.Take(RootLimit).ToArray();
        bool truncated = folders.Count > roots.Length;
        return Task.Run(async () =>
        {
            var repos = new List<ProjectRepo>();
            var recent = new List<ProjectFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(TimeSpan.FromSeconds(7));
            bool partial = truncated;
            string? git = allowGit ? TrustedGit() : null;
            foreach (string path in roots)
            {
                try
                {
                    budget.Token.ThrowIfCancellationRequested();
                    if (!SafeDirectory(path)) { partial = true; continue; }
                    string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                    if (!seen.Add(root)) continue;
                    partial |= !Recent(root, recent, budget.Token);
                    var repo = await Inspect(root, git, budget.Token, allowGit).ConfigureAwait(false);
                    if (repo != null) repos.Add(repo);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { partial = true; break; }
                catch (Exception e) when (Unavailable(e)) { partial = true; }
            }
            token.ThrowIfCancellationRequested();
            var files = recent.OrderByDescending(f => f.Modified).ThenBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
                .DistinctBy(f => Path.Combine(f.Folder, f.RelativePath), StringComparer.OrdinalIgnoreCase).Take(RecentLimit).ToArray();
            return new FolderOverview(repos, files, partial ? "Some folders were unavailable or reached the scan limit." : null);
        }, token);
    }

    private static bool Recent(string root, List<ProjectFile> recent, CancellationToken token)
    {
        var queue = new Queue<(DirectoryInfo Directory, int Depth)>();
        queue.Enqueue((new DirectoryInfo(root), 0));
        var newest = new PriorityQueue<FileInfo, long>();
        int count = 0;
        bool complete = true;
        while (count <= FileLimit && queue.TryDequeue(out var current))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!SafeDirectory(current.Directory.FullName)) { complete = false; continue; }
                foreach (var entry in current.Directory.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (++count > FileLimit) { complete = false; break; }
                    if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline |
                        FileAttributes.Hidden | FileAttributes.System)) != 0 || entry.Name.StartsWith('.')) continue;
                    if (entry is DirectoryInfo directory)
                    {
                        if (Skip.Contains(entry.Name)) continue;
                        if (current.Depth < 6) queue.Enqueue((directory, current.Depth + 1));
                        else complete = false;
                    }
                    else if (entry is FileInfo file && !entry.Name.StartsWith("~$", StringComparison.Ordinal) &&
                        !entry.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    {
                        newest.Enqueue(file, file.LastWriteTimeUtc.Ticks);
                        if (newest.Count > RecentLimit) newest.Dequeue();
                    }
                }
            }
            catch (Exception e) when (Unavailable(e)) { complete = false; }
        }
        while (newest.TryDequeue(out var file, out _))
            recent.Add(new ProjectFile(root, Path.GetRelativePath(root, file.FullName), file.LastWriteTimeUtc));
        return complete;
    }

    internal static string? TrustedGit()
    {
        try
        {
            // Use the installed binary directly, never a shim or executable beside the project.
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string directory = Path.Combine(programFiles, "Git", "mingw64", "bin");
            if (!SafeDirectory(directory)) return null;
            string exe = Path.Combine(directory, "git.exe");
            if ((File.GetAttributes(exe) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return null;
            var version = FileVersionInfo.GetVersionInfo(exe);
            return version.ProductName == "Git" && version.CompanyName == "The Git Development Community" &&
                version.FileMajorPart == 2 && version.FileMinorPart >= 45 ? exe : null;
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }

    private static async Task<ProjectRepo?> Inspect(string root, string? git, CancellationToken token, bool allowGit)
    {
        string branch = "Unknown";
        ProjectRepo SkipRepo(string warning) => new(root, branch, null, [], warning);
        try
        {
            string marker = Path.Combine(root, ".git");
            FileAttributes attributes;
            try { attributes = File.GetAttributes(marker); }
            catch (FileNotFoundException) { return null; }
            if (attributes.HasFlag(FileAttributes.ReparsePoint)) return SkipRepo(UnsafeRepo);
            string admin = marker, common = marker;
            if (!attributes.HasFlag(FileAttributes.Directory))
            {
                // A linked worktree explicitly identifies its own metadata. Require the standard
                // admin directory shape, reciprocal gitdir link and exact common directory.
                string link = SmallFile(marker);
                if (!link.StartsWith("gitdir: ", StringComparison.Ordinal)) return SkipRepo(UnsafeRepo);
                admin = Resolve(root, link[8..]);
                var directory = new DirectoryInfo(admin);
                if (directory.Parent?.Name != "worktrees" || directory.Parent.Parent is not { Name: ".git" } parent ||
                    !SafeDirectory(admin)) return SkipRepo(UnsafeRepo);
                common = parent.FullName;
                if (!Resolve(admin, SmallFile(Path.Combine(admin, "gitdir"))).Equals(marker, StringComparison.OrdinalIgnoreCase) ||
                    !Resolve(admin, SmallFile(Path.Combine(admin, "commondir"))).Equals(common, StringComparison.OrdinalIgnoreCase))
                    return SkipRepo(UnsafeRepo);
            }
            else if (File.Exists(Path.Combine(admin, "commondir"))) return SkipRepo(UnsafeRepo);

            string head = SmallFile(Path.Combine(admin, "HEAD"));
            if (head.StartsWith("ref: refs/heads/", StringComparison.Ordinal) && head.Length > "ref: refs/heads/".Length &&
                !head.Any(char.IsControl))
                branch = Clean(head["ref: refs/heads/".Length..]);
            else if (ObjectId(head)) branch = "Detached · " + head[..8];
            else return SkipRepo(UnsafeRepo);
            // The shell stays inside its supervised application catalogue.
            // Read the branch directly and never start a Git subprocess.
            if (!allowGit) return new(root, branch, null, [], null);
            if (git == null) return SkipRepo("Git for Windows 2.45 or later was not found in Program Files.");

            // Hold the validated local configuration open without write/delete sharing through both commands.
            using var config = OpenSmall(Path.Combine(common, "config"));
            if (!AllowedConfig(ReadSmall(config)) || !SafeTree(root, token) ||
                (common != marker && !SafeTree(common, token)) ||
                File.Exists(Path.Combine(common, "objects", "info", "alternates")) ||
                File.Exists(Path.Combine(admin, "config.worktree"))) return SkipRepo(UnsafeRepo);

            string? status = await RunGit(git, admin, common, root, token, "status", "--porcelain=v2", "--branch",
                "--no-ahead-behind", "--untracked-files=all", "--ignore-submodules=all", "-z").ConfigureAwait(false);
            if (status == null || !ParseStatus(status, out string oid, out int changes))
                return SkipRepo("Git status is unavailable or exceeded the inspection limit.");
            if (ObjectId(head) ? oid != head :
                !status.Contains("# branch.head " + head["ref: refs/heads/".Length..] + "\0", StringComparison.Ordinal))
                return SkipRepo("The current branch changed during inspection. Refresh to retry.");
            if (oid == "(initial)") return new(root, branch, changes, [], null);
            string? log = await RunGit(git, admin, common, root, token, "log", "-3", "--no-decorate", "--no-show-signature",
                "--no-notes", "-z", "--format=%h %s", oid, "--").ConfigureAwait(false);
            var commits = log?.Split('\0', StringSplitOptions.RemoveEmptyEntries).Take(3).Select(Clean).ToArray() ?? [];
            return new(root, branch, changes, commits, log == null ? "Recent commits are unavailable." : null);
        }
        catch (Exception e) when (Unavailable(e)) { return SkipRepo(UnsafeRepo); }
    }

    private static string Resolve(string folder, string path)
    {
        path = path.Replace('/', '\\');
        if (path.StartsWith('\\') || path.Any(char.IsControl) ||
            (Path.IsPathRooted(path) && !Path.IsPathFullyQualified(path))) throw new InvalidDataException();
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, folder));
    }

    private static bool SafeTree(string root, CancellationToken token)
    {
        // A junction can make Git's own status traversal escape the chosen checkout.
        // Decline unbounded trees instead of trusting Git to skip every linked directory.
        var stack = new Stack<DirectoryInfo>();
        var top = new DirectoryInfo(root);
        stack.Push(top);
        int count = 0;
        while (stack.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            if ((File.GetAttributes(current.FullName) & FileAttributes.ReparsePoint) != 0) return false;
            foreach (var entry in current.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (++count > 50000 || (entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                    return false;
                if (current != top && entry.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)) return false;
                // Split indexes may update the shared index timestamp even during an otherwise read-only command.
                if (entry.Name.StartsWith("sharedindex.", StringComparison.OrdinalIgnoreCase)) return false;
                if (entry is DirectoryInfo directory) stack.Push(directory);
            }
        }
        return true;
    }

    private static FileStream OpenSmall(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
            throw new InvalidDataException();
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    private static string SmallFile(string path)
    {
        using var file = OpenSmall(path);
        return ReadSmall(file).TrimEnd('\r', '\n');
    }

    private static string ReadSmall(FileStream file)
    {
        if (file.Length is <= 0 or > 65536) throw new InvalidDataException();
        byte[] bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
    }

    // Only simple, inert sections are accepted. Never follow includes or interpret repo-provided
    // filters, hooks, alternate work trees, remotes with custom helpers or fsmonitor commands.
    internal static bool AllowedConfig(string text)
    {
        string section = "";
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.EndsWith('\\') || line.Contains('\0')) return false;
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line[0] == '[')
            {
                if (line[^1] != ']' || line[1..^1].IndexOfAny(['[', ']', '\\']) >= 0) return false;
                string header = line[1..^1];
                int split = header.IndexOfAny([' ', '\t']);
                section = (split < 0 ? header : header[..split]).ToLowerInvariant();
                if (section is not ("core" or "user" or "branch" or "remote" or "pull" or "push" or "init" or "fetch" or "extensions"))
                    return false;
                if (split >= 0 && section is not ("branch" or "remote")) return false;
                continue;
            }
            int equal = line.IndexOf('=');
            if (equal < 1) return false;
            string key = line[..equal].Trim().ToLowerInvariant();
            string value = line[(equal + 1)..].Trim().ToLowerInvariant();
            bool safe = section switch
            {
                "core" when key == "bare" => value == "false",
                "core" => key is "repositoryformatversion" or "filemode" or "logallrefupdates" or "symlinks" or
                    "ignorecase" or "autocrlf" or "safecrlf" or "longpaths" or "eol" or "protectntfs" or "trustctime",
                "extensions" => key == "objectformat" && value is "sha1" or "sha256",
                "user" => key is "name" or "email" or "signingkey",
                "branch" => key is "remote" or "merge" or "rebase" or "vscode-merge-base" or "pushremote",
                "remote" => key is "url" or "fetch" or "pushurl" or "tagopt" or "prune",
                "pull" => key is "rebase" or "ff",
                "push" => key is "default" or "autosetupremote",
                "init" => key == "defaultbranch",
                "fetch" => key == "prune",
                _ => false
            };
            if (!safe) return false;
        }
        return section.Length > 0;
    }

    private static bool ObjectId(string value) => value.Length is 40 or 64 && value.All(char.IsAsciiHexDigit);

    internal static bool ParseStatus(string text, out string oid, out int changes)
    {
        oid = "";
        changes = 0;
        if (!text.EndsWith('\0')) return false;
        bool originalPath = false;
        foreach (string field in text.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (originalPath) { originalPath = false; continue; }
            if (field.StartsWith("# branch.oid ", StringComparison.Ordinal)) oid = field[13..];
            else if (field.StartsWith("# ", StringComparison.Ordinal)) continue;
            else if (field.Length < 3 || field[1] != ' ' || field[0] is not ('1' or '2' or 'u' or '?')) return false;
            else { changes++; originalPath = field[0] == '2'; }
        }
        return !originalPath && (oid == "(initial)" || ObjectId(oid));
    }

    private static string Clean(string text)
    {
        string single = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (single.Length <= 220) return single;
        return single[..(char.IsHighSurrogate(single[219]) ? 219 : 220)] + "…";
    }

    private static async Task<string?> RunGit(string exe, string admin, string common, string root, CancellationToken token,
        params string[] command)
    {
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        string system = Environment.SystemDirectory;
        start.Environment.Clear();
        start.Environment["SystemRoot"] = Path.GetDirectoryName(system);
        start.Environment["PATH"] = start.WorkingDirectory + ";" + system;
        start.Environment["HOME"] = start.WorkingDirectory;
        start.Environment["GIT_CONFIG_GLOBAL"] = "NUL";
        start.Environment["GIT_COMMON_DIR"] = common;
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_ATTR_NOSYSTEM"] = "1";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        foreach (string argument in new[] { "--no-pager", "--no-replace-objects", "--no-lazy-fetch", "--no-optional-locks",
            "--git-dir=" + admin, "--work-tree=" + root, "-c", "core.fsmonitor=false",
            "-c", "core.hooksPath=" + Path.Combine(start.WorkingDirectory, "disabled-hooks"),
            "-c", "core.attributesFile=NUL", "-c", "core.excludesFile=NUL",
            "-c", "protocol.allow=never", "-c", "credential.interactive=false", "-c", "gc.auto=0",
            "-c", "maintenance.auto=false", "-c", "core.untrackedCache=false", "-c", "i18n.logOutputEncoding=utf-8" })
            start.ArgumentList.Add(argument);
        foreach (string argument in command) start.ArgumentList.Add(argument);

        token.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        using var process = Process.Start(start) ?? throw new InvalidOperationException();
        process.StandardInput.Close();
        var output = ReadBounded(process.StandardOutput, 256 * 1024, limit);
        var errors = ReadBounded(process.StandardError, 16 * 1024, limit);
        try
        {
            await Task.WhenAll(output, errors, process.WaitForExitAsync()).WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); }
            catch (Exception e) when (Unavailable(e)) { }
            token.ThrowIfCancellationRequested();
            return null;
        }
        token.ThrowIfCancellationRequested();
        return limit.IsCancellationRequested || process.ExitCode != 0 ? null : output.Result;
    }

    private static async Task<string> ReadBounded(StreamReader reader, int maximum, CancellationTokenSource limit)
    {
        var result = new StringBuilder();
        char[] buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) != 0)
        {
            if (result.Length + read > maximum) { limit.Cancel(); break; }
            result.Append(buffer, 0, read);
        }
        return result.ToString();
    }

    private static bool Unavailable(Exception e) => e is IOException or InvalidDataException or SecurityException or
        UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or Win32Exception;
}
