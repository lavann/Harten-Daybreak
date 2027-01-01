using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace Daybreak;

// Null settings folder keeps the list entirely in memory. A favourite is an
// address, not permission to touch that folder until the user visits it.
internal sealed class FileFavourites
{
    private const int Limit = 32, MaxBytes = 8 * 1024 * 1024;
    private const string Invalid = "The file favourites list is invalid or too large.";
    private const string Conflict = "Favourites changed in another window. Reopen Daybreak Files to reload them.";
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private sealed record Document(int Version, Guid Revision, string[] Paths);
    private readonly string? _folder;
    private string? _sourceHash;

    internal IReadOnlyList<string> Paths { get; private set; } = Array.Empty<string>();

    internal FileFavourites(string? settingsFolder)
    {
        if (settingsFolder == null) return;
        _folder = FileBrowser.Normalize(settingsFolder);
        try
        {
            var bytes = Read(Location(_folder));
            if (bytes == null) return;
            using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 3 });
            var data = json.RootElement;
            if (data.ValueKind != JsonValueKind.Object || data.EnumerateObject().Count() != 3 ||
                !data.TryGetProperty("Paths", out var paths) || paths.ValueKind != JsonValueKind.Array ||
                paths.GetArrayLength() > Limit) throw new InvalidDataException(Invalid);
            var doc = data.Deserialize<Document>();
            if (doc == null || doc.Version != 1 || doc.Revision == Guid.Empty)
                throw new InvalidDataException(Invalid);
            var next = doc.Paths.Select(Normalise).ToArray();
            if (next.Distinct(IgnoreCase).Count() != next.Length) throw new InvalidDataException(Invalid);
            Paths = Array.AsReadOnly(next);
            _sourceHash = Hash(bytes);
        }
        catch (JsonException ex) { throw new InvalidDataException(Invalid, ex); }
        catch (UnauthorizedAccessException ex) { throw new IOException("Cannot read file favourites.", ex); }
    }

    internal bool Contains(string path)
    {
        try { return Paths.Contains(FileShares.Normalize(path), IgnoreCase); }
        catch (ArgumentException) { return false; }
    }

    internal void Toggle(string path)
    {
        string value = Normalise(path);
        var next = Paths.ToList();
        if (next.RemoveAll(item => IgnoreCase.Equals(item, value)) == 0)
        {
            if (next.Count >= Limit) throw new InvalidDataException($"Remove a favourite before adding more than {Limit}.");
            next.Add(value);
        }
        if (_folder != null)
        {
            try { Save(_folder, next.ToArray()); }
            catch (UnauthorizedAccessException ex) { throw new IOException("Cannot save file favourites.", ex); }
        }
        Paths = next.AsReadOnly();
    }

    private static string Normalise(string path)
    {
        try { return FileShares.Normalize(path); }
        catch (ArgumentException ex) { throw new InvalidDataException("Choose a valid folder or network share for favourites.", ex); }
    }

    private static string Location(string folder)
    {
        if (new DriveInfo(folder[..3]).DriveType != DriveType.Fixed)
            throw new InvalidDataException("Favourites need a local settings folder.");
        var parents = new Stack<DirectoryInfo>();
        for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent) parents.Push(dir);
        foreach (var dir in parents)
        {
            FileAttributes flags;
            try { flags = File.GetAttributes(dir.FullName); }
            catch (FileNotFoundException) { break; }
            catch (DirectoryNotFoundException) { break; }
            if ((flags & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new InvalidDataException("The favourites settings folder cannot be a link or file.");
        }
        return Path.Combine(folder, "file-favourites.json");
    }

    private static byte[]? Read(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidDataException(Invalid);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            long length = stream.Length;
            if (length is < 1 or > MaxBytes) throw new InvalidDataException(Invalid);
            var result = new byte[length];
            stream.ReadExactly(result);
            return result;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static string? Hash(byte[]? bytes) => bytes == null ? null : Convert.ToHexString(SHA256.HashData(bytes));

    private void Save(string folder, string[] paths)
    {
        string path = Location(folder);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, Guid.NewGuid(), paths));
        if (bytes.Length > MaxBytes) throw new InvalidDataException(Invalid);
        Directory.CreateDirectory(folder);
        using var guard = new FileStream(path + ".lock", FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        string temp = Path.Combine(folder, Path.GetRandomFileName());
        bool created = false;
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                file.Write(bytes);
                file.Flush(true);
            }
            // Check the exact document under the lock immediately before publishing.
            var current = Read(path);
            if (Hash(current) != _sourceHash) throw new IOException(Conflict);
            if (current == null) File.Move(temp, path);
            else File.Replace(temp, path, null);
            created = false;
            _sourceHash = Hash(bytes);
        }
        finally { if (created) File.Delete(temp); }
    }
}
