using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace Daybreak;

// Each workspace owns a local document, independent of its launch items.
// A record copy made with 'with' carries the same optimistic edit baseline.
internal sealed record ProjectJournal(string Note, string[] Reminders, string[] Folders)
{
    internal const int NoteLimit = 16000, ReminderLimit = 100, ReminderLength = 180, FolderLimit = 8;
    private const int ByteLimit = 2 * 1024 * 1024;
    private const string Invalid = "This project journal is invalid or too large.";
    private const string Conflict = "The project journal changed. Reopen it before saving again.";
    private string? SourceFile { get; init; }
    private string? SourceHash { get; init; }

    private sealed record Document(int Version, Guid WorkspaceId, Guid Revision, string Note,
        string[] Reminders, string[] Folders);

    internal static bool TryFolder(string path, out string value)
    {
        value = "";
        if (!WorkspaceTarget.TryCreate(WorkspaceTarget.Folder, path, null, out var target, out _) ||
            target == null || target.Value.Length <= 3) return false;
        value = target.Value;
        return true;
    }

    internal ProjectJournal Validate()
    {
        if (Note == null || Note.Length > NoteLimit || Note.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) ||
            Reminders == null || Reminders.Length > ReminderLimit ||
            Reminders.Any(r => string.IsNullOrWhiteSpace(r) || r.Length > ReminderLength || r.Any(char.IsControl)) ||
            Folders == null || Folders.Length > FolderLimit) throw new InvalidDataException(Invalid);

        // Validate syntax only. A previously linked folder may now be offline.
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new string[Folders.Length];
        for (int i = 0; i < folders.Length; i++)
            if (!TryFolder(Folders[i], out folders[i]) || !unique.Add(folders[i]))
                throw new InvalidDataException(Invalid);
        return this with { Folders = folders };
    }

    private static (Guid Id, string Path) Location(string root, string workspaceId)
    {
        if (workspaceId is not { Length: 36 } || !Guid.TryParseExact(workspaceId, "D", out var id) || id == Guid.Empty)
            throw new InvalidDataException("Invalid workspace ID.");
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root) || !char.IsAsciiLetter(root[0]) ||
            root[1] != ':' || new DriveInfo(root[..3]).DriveType != DriveType.Fixed)
            throw new InvalidDataException("Project journals need a local settings folder.");
        string directory = Path.Combine(Path.GetFullPath(root), "journals");
        var chain = new Stack<DirectoryInfo>();
        for (var dir = new DirectoryInfo(directory); dir != null; dir = dir.Parent) chain.Push(dir);
        foreach (var dir in chain)
        {
            if (!dir.Exists) break;
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("The journal folder cannot be a link.");
        }
        return (id, Path.Combine(directory, $"{id:D}.json"));
    }

    private static byte[]? Read(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException(Invalid);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            long length = file.Length;
            if (length is < 1 or > ByteLimit) throw new InvalidDataException(Invalid);
            byte[] bytes = new byte[length];
            file.ReadExactly(bytes);
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static ProjectJournal Load(string root, string workspaceId)
    {
        var (id, path) = Location(root, workspaceId);
        byte[]? bytes = Read(path);
        if (bytes == null) return new ProjectJournal("", [], []) { SourceFile = path };
        try
        {
            using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
            var data = json.RootElement;
            if (data.ValueKind != JsonValueKind.Object || data.EnumerateObject().Count() != 6 ||
                !data.TryGetProperty("Folders", out var folders) || folders.ValueKind != JsonValueKind.Array ||
                folders.GetArrayLength() > FolderLimit ||
                !data.TryGetProperty("Reminders", out var reminders) || reminders.ValueKind != JsonValueKind.Array ||
                reminders.GetArrayLength() > ReminderLimit) throw new InvalidDataException(Invalid);
            var doc = data.Deserialize<Document>();
            if (doc == null || doc.Version != 1 || doc.WorkspaceId != id || doc.Revision == Guid.Empty)
                throw new InvalidDataException(Invalid);
            return new ProjectJournal(doc.Note, doc.Reminders, doc.Folders)
            {
                SourceFile = path, SourceHash = Convert.ToHexString(SHA256.HashData(bytes))
            }.Validate();
        }
        catch (JsonException) { throw new InvalidDataException(Invalid); }
    }

    internal void Save(string root, string workspaceId)
    {
        var (id, path) = Location(root, workspaceId);
        if (SourceFile != null && !string.Equals(SourceFile, path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This journal belongs to another workspace.");
        var data = Validate();
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(
            new Document(1, id, Guid.NewGuid(), data.Note, data.Reminders, data.Folders));
        if (bytes.Length > ByteLimit) throw new InvalidDataException(Invalid);

        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        // Serialize cooperating writers. A fresh draft can only create a file.
        // The edit token covers exact content, including external changes.
        using var guard = new FileStream(path + ".lock", FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        string temp = Path.Combine(dir, Path.GetRandomFileName());
        bool created = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            var current = Read(path);
            string? actual = current == null ? null : Convert.ToHexString(SHA256.HashData(current));
            if (SourceHash != actual) throw new IOException(Conflict);
            if (current == null) File.Move(temp, path);
            else File.Replace(temp, path, null);
            created = false;
        }
        finally { if (created) File.Delete(temp); }
    }
}
