using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace Daybreak;

// Only the folder choices are persisted. The file inventory lives in memory.
internal sealed record SearchFolders
{
    internal const int RootLimit = 32, ExclusionLimit = 128;
    internal const string FileName = "search.json";
    private const int MaxBytes = 1024 * 1024;
    private const string Invalid = "Check the saved search folders. The original file is unchanged.";
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private sealed record Document(int Version, Guid Revision, string[] Roots, string[] Excluded);

    public string[] Roots { get; init; } = [];
    public string[] Excluded { get; init; } = [];
    private string? SourceFile { get; init; }
    private string? SourceHash { get; init; }

    internal static string? Documents() => Environment.GetFolderPath(
        Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify);

    internal static bool Canonical(string? path, out string result)
    {
        result = "";
        if (path == null || !WorkspaceTarget.TryCreate(WorkspaceTarget.Folder, path, null, out var target, out _) ||
            target == null || target.Value.Length <= 3) return false;
        result = target.Value;
        return true;
    }

    // Inputs have already been normalised. A sibling named "Codecs" is outside "Code".
    private static bool Below(string path, string parent) => path.Length > parent.Length &&
        path[parent.Length] == '\\' && path.StartsWith(parent, StringComparison.OrdinalIgnoreCase);

    internal bool Blocked(string path) => Excluded.Any(parent => Below(path, parent));

    internal bool? State(string path)
    {
        if (Excluded.Any(parent => IgnoreCase.Equals(parent, path) || Below(path, parent))) return false;
        if (Roots.Any(parent => IgnoreCase.Equals(parent, path) || Below(path, parent)))
            return Excluded.Any(child => Below(child, path)) ? null : true;
        return Roots.Any(child => Below(child, path)) ? null : false;
    }

    internal SearchFolders Select(string path, bool include)
    {
        if (!Canonical(path, out string folder)) throw new InvalidDataException("Choose a folder below a drive root.");
        if (State(folder) == include) return this;
        if (Blocked(folder)) throw new InvalidDataException("Select the excluded parent folder first.");
        bool Keep(string entry) => !IgnoreCase.Equals(entry, folder) && !Below(entry, folder);
        string[] roots = Roots.Where(Keep).ToArray();
        string[] excluded = Excluded.Where(Keep).ToArray();
        bool inherited = roots.Any(parent => Below(folder, parent));
        if (include && !inherited) roots = [.. roots, folder];
        if (!include && inherited) excluded = [.. excluded, folder];
        if (roots.Length > RootLimit) throw new InvalidDataException("Choose up to 32 folders.");
        if (excluded.Length > ExclusionLimit) throw new InvalidDataException("Exclude up to 128 subfolders.");
        return this with { Roots = roots, Excluded = excluded };
    }

    private static string[] Normalise(string[]? entries, int limit)
    {
        if (entries == null || entries.Length > limit) throw new InvalidDataException(Invalid);
        var result = new List<string>(entries.Length);
        foreach (var raw in entries)
        {
            if (!Canonical(raw, out var path) ||
                result.Any(p => IgnoreCase.Equals(path, p) || Below(path, p) || Below(p, path)))
                throw new InvalidDataException(Invalid);
            result.Add(path);
        }
        return result.ToArray();
    }

    private SearchFolders Validate()
    {
        var roots = Normalise(Roots, RootLimit);
        var excluded = Normalise(Excluded, ExclusionLimit);
        if (excluded.Any(path => !roots.Any(root => Below(path, root)))) throw new InvalidDataException(Invalid);
        return this with { Roots = roots, Excluded = excluded };
    }

    private static string Location(string folder)
    {
        if (string.IsNullOrEmpty(folder) || !Path.IsPathFullyQualified(folder) || !char.IsAsciiLetter(folder[0]) ||
            folder[1] != ':' || new DriveInfo(folder[..3]).DriveType != DriveType.Fixed)
            throw new InvalidDataException(Invalid);
        var directory = new DirectoryInfo(folder);
        for (var current = directory; current != null; current = current.Parent)
            if (current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException(Invalid);
        return Path.Combine(directory.FullName, FileName);
    }

    private static byte[]? Read(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException(Invalid);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            long length = stream.Length;
            if (length is < 1 or > MaxBytes) throw new InvalidDataException(Invalid);
            byte[] data = new byte[length];
            stream.ReadExactly(data);
            return data;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static SearchFolders Load(string folder) => Load(folder, Documents);

    // Supplying a resolver keeps tests and sample renders away from real known folders.
    internal static SearchFolders Load(string folder, Func<string?> documents)
    {
        string path = Location(folder);
        byte[]? bytes = Read(path);
        if (bytes == null)
        {
            var defaults = new SearchFolders { SourceFile = path };
            return Canonical(documents(), out string root) && FileInventory.SafeRoot(root)
                ? defaults with { Roots = [root] } : defaults;
        }
        try
        {
            using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 3 });
            var data = json.RootElement;
            if (data.ValueKind != JsonValueKind.Object || data.EnumerateObject().Count() != 4 ||
                !data.TryGetProperty("Roots", out var roots) || roots.ValueKind != JsonValueKind.Array ||
                roots.GetArrayLength() > RootLimit ||
                !data.TryGetProperty("Excluded", out var excluded) || excluded.ValueKind != JsonValueKind.Array ||
                excluded.GetArrayLength() > ExclusionLimit) throw new InvalidDataException(Invalid);
            var doc = data.Deserialize<Document>();
            if (doc == null || doc.Version != 1 || doc.Revision == Guid.Empty) throw new InvalidDataException(Invalid);
            // Never probe previously selected paths on load. Disconnected folders
            // remain editable, and FileInventory rechecks eligibility before scanning.
            return new SearchFolders
            {
                Roots = doc.Roots, Excluded = doc.Excluded, SourceFile = path,
                SourceHash = Convert.ToHexString(SHA256.HashData(bytes))
            }.Validate();
        }
        catch (JsonException) { throw new InvalidDataException(Invalid); }
    }

    internal void Save(string folder)
    {
        string path = Location(folder);
        if (SourceFile != null && !IgnoreCase.Equals(path, SourceFile)) throw new InvalidDataException(Invalid);
        var next = Validate();
        var previous = Load(folder, () => null);
        if (previous.SourceHash != SourceHash) throw new IOException("Search folders changed. Reopen the folder picker.");
        foreach (string root in next.Roots.Except(previous.Roots, IgnoreCase))
            if (!FileInventory.SafeRoot(root)) throw new InvalidDataException("A new search folder is unavailable.");

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, Guid.NewGuid(), next.Roots, next.Excluded));
        if (bytes.Length > MaxBytes) throw new InvalidDataException(Invalid);
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        using var guard = new FileStream(path + ".lock", FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        string temp = Path.Combine(directory, Path.GetRandomFileName());
        bool created = false;
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                file.Write(bytes);
                file.Flush(true);
            }
            byte[]? current = Read(path);
            if ((current == null ? null : Convert.ToHexString(SHA256.HashData(current))) != SourceHash)
                throw new IOException("Search folders changed. Reopen the folder picker.");
            if (current == null) File.Move(temp, path);
            else File.Replace(temp, path, null);
            created = false;
        }
        finally { if (created) File.Delete(temp); }
    }
}
