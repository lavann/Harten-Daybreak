using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Daybreak;

// Only the folder choices are persisted. The file inventory lives in memory.
internal sealed record SearchFolders
{
    internal const int RootLimit = 32, ExclusionLimit = 128;
    internal const string FileName = "search.json";
    private const int MaxBytes = 1024 * 1024;
    private const string Invalid = "Check the saved search folders. The original file is unchanged.";
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private sealed record Document(int Version, Guid Revision, string[] Roots, string[] Excluded,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? ContentRoots = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? ContentExcluded = null);

    public string[] Roots { get; init; } = [];
    public string[] Excluded { get; init; } = [];
    public string[] ContentRoots { get; init; } = [];
    public string[] ContentExcluded { get; init; } = [];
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

    private static bool Inside(string path, string parent) => IgnoreCase.Equals(path, parent) || Below(path, parent);

    private static bool Selected(string path, string[] roots, string[] excluded) =>
        roots.Any(root => Inside(path, root)) && !excluded.Any(skip => Inside(path, skip));

    private static bool? Status(string path, string[] roots, string[] excluded)
    {
        if (Selected(path, roots, excluded))
            return excluded.Any(child => Below(child, path)) ? null : true;
        return roots.Any(child => Below(child, path)) ? null : false;
    }

    internal bool? State(string path) => Status(path, Roots, Excluded);
    internal bool? ContentState(string directory)
    {
        if (!Canonical(directory, out var folder)) return false;
        var names = State(folder);
        if (names == false) return false;
        var contents = Status(folder, ContentRoots, ContentExcluded);
        return contents == true && names == null ? null : contents;
    }

    internal bool CanSelectContent(string folder) => Selected(folder, Roots, Excluded) &&
        !ContentExcluded.Any(parent => Below(folder, parent));

    internal bool ContentSelected(string folder) => Selected(folder, ContentRoots, ContentExcluded);

    // The caller still verifies the file's type and identity before opening it.
    // A file must be strictly below a root in both independent scopes.
    internal bool AllowsContent(string fullPath)
    {
        if (ContentRoots.Length == 0 || !Canonical(fullPath, out var path) ||
            Path.EndsInDirectorySeparator(fullPath)) return false;
        return Roots.Any(root => Below(path, root)) && ContentRoots.Any(root => Below(path, root)) &&
            !Excluded.Any(skip => Inside(path, skip)) && !ContentExcluded.Any(skip => Inside(path, skip));
    }

    private static (string[] Roots, string[] Excluded) Change(string folder, bool include,
        string[] roots, string[] excluded)
    {
        roots = roots.Where(entry => !Inside(entry, folder)).ToArray();
        excluded = excluded.Where(entry => !Inside(entry, folder)).ToArray();
        bool inherited = Selected(folder, roots, excluded);
        if (include && !inherited) roots = [.. roots, folder];
        if (!include && inherited) excluded = [.. excluded, folder];
        if (roots.Length > RootLimit) throw new InvalidDataException("Choose up to 32 folders in each column.");
        if (excluded.Length > ExclusionLimit) throw new InvalidDataException("Exclude up to 128 subfolders in each column.");
        return (roots, excluded);
    }

    // Mirror name exclusions into content exclusions. Restoring names later
    // must never silently grant permission to search that branch's contents.
    private SearchFolders ProtectExclusions()
    {
        var skipped = ContentExcluded;
        foreach (var path in Excluded)
        {
            if (!Selected(path, ContentRoots, skipped)) continue;
            skipped = [.. skipped.Where(entry => !Below(entry, path)), path];
        }
        if (skipped.Length > ExclusionLimit)
            throw new InvalidDataException("Turn off contents on the parent before excluding more subfolders.");
        return this with { ContentExcluded = skipped };
    }

    internal SearchFolders Select(string path, bool include)
    {
        if (!Canonical(path, out string folder)) throw new InvalidDataException("Choose a folder below a drive root.");
        if (State(folder) == include) return this;
        if (Blocked(folder)) throw new InvalidDataException("Select the excluded parent folder first.");
        var (roots, excluded) = Change(folder, include, Roots, Excluded);
        var next = include ? ProtectExclusions() : SelectContent(folder, false);
        return next with { Roots = roots, Excluded = excluded };
    }

    internal SearchFolders SelectContent(string path, bool include)
    {
        if (!Canonical(path, out string folder)) throw new InvalidDataException("Choose a folder below a drive root.");
        if (include && !CanSelectContent(folder))
            throw new InvalidDataException("Select Names for this folder and include any excluded parent first.");
        if (ContentState(folder) == include) return this;
        var (roots, excluded) = Change(folder, include, ContentRoots, ContentExcluded);
        return (this with { ContentRoots = roots, ContentExcluded = excluded }).ProtectExclusions();
    }

    internal SearchFolders NamesOnly(params string[] roots)
    {
        return this with { Roots = roots, Excluded = [], ContentRoots = [], ContentExcluded = [] };
    }

    private SearchFolders ValidateContent()
    {
        var roots = Normalise(ContentRoots, RootLimit);
        var excluded = Normalise(ContentExcluded, ExclusionLimit);
        if (roots.Any(path => !Selected(path, Roots, Excluded)) ||
            excluded.Any(path => !roots.Any(root => Below(path, root)))) throw new InvalidDataException(Invalid);
        return (this with { ContentRoots = roots, ContentExcluded = excluded }).ProtectExclusions();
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
        return (this with { Roots = roots, Excluded = excluded }).ValidateContent();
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
            if (data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("Version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out int number) || number is not (1 or 2) ||
                data.EnumerateObject().Count() != (number == 1 ? 4 : 6) ||
                !data.TryGetProperty("Roots", out var roots) || roots.ValueKind != JsonValueKind.Array ||
                roots.GetArrayLength() > RootLimit ||
                !data.TryGetProperty("Excluded", out var excluded) || excluded.ValueKind != JsonValueKind.Array ||
                excluded.GetArrayLength() > ExclusionLimit) throw new InvalidDataException(Invalid);
            if (number == 2 &&
                (!data.TryGetProperty("ContentRoots", out var content) || content.ValueKind != JsonValueKind.Array ||
                 content.GetArrayLength() is 0 or > RootLimit ||
                 !data.TryGetProperty("ContentExcluded", out var skipped) || skipped.ValueKind != JsonValueKind.Array ||
                 skipped.GetArrayLength() > ExclusionLimit)) throw new InvalidDataException(Invalid);
            var doc = data.Deserialize<Document>();
            if (doc == null || doc.Revision == Guid.Empty) throw new InvalidDataException(Invalid);
            // Never probe previously selected paths on load. Disconnected folders
            // remain editable, and FileInventory rechecks eligibility before scanning.
            return new SearchFolders
            {
                Roots = doc.Roots, Excluded = doc.Excluded, SourceFile = path,
                ContentRoots = number == 2 ? doc.ContentRoots! : [],
                ContentExcluded = number == 2 ? doc.ContentExcluded! : [],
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
        foreach (string root in next.ContentRoots.Except(previous.ContentRoots, IgnoreCase))
            if (!FileInventory.SafeRoot(root)) throw new InvalidDataException("A new content folder is unavailable.");

        var document = next.ContentRoots.Length == 0
            ? new Document(1, Guid.NewGuid(), next.Roots, next.Excluded)
            : new Document(2, Guid.NewGuid(), next.Roots, next.Excluded, next.ContentRoots, next.ContentExcluded);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document);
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
