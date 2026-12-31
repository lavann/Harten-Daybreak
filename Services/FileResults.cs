using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Daybreak;

internal enum FileIntent { Open, Reveal, Copy }

internal static class FileResults
{
    private static readonly HashSet<string> Documents = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".log", ".pdf", ".rtf", ".odt", ".ods", ".odp", ".docx", ".xlsx", ".pptx",
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".tif", ".tiff", ".bmp",
        ".flac", ".wav", ".mp3", ".m4a", ".mp4", ".mov", ".mkv", ".webm"
    };

    internal static bool CanOpen(SearchFile file) => CanOpen(file, false);

    // Launch programs only through a deliberate Open on a Files row.
    // Search results and previews have no execution path.
    internal static bool CanOpen(SearchFile file, bool fromFiles) =>
        (Documents.Contains(Path.GetExtension(file.Name)) ||
            (fromFiles && Path.GetExtension(file.Name).Equals(".exe", StringComparison.OrdinalIgnoreCase))) &&
        !file.Name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);

    internal static string Hint(FileHit hit)
    {
        string action = CanOpen(hit.File) ? "Enter to open · Ctrl+Enter to show in folder" : "Enter to show in folder";
        string snippet = hit.Preview == null ? "" : hit.Preview + "\n";
        return $"{hit.File.FullPath}\n{snippet}{hit.File.Modified.ToLocalTime():g} · {hit.File.Size:N0} bytes · {hit.Reason}\n{action}";
    }

    // A filename stays in its original position while the second stage runs.
    // A file matching both searches gets one row and one activation identity.
    internal static FileMatches Combine(FileMatches names, ContentMatches content)
    {
        var found = content.Hits.ToDictionary(h => h.File.FullPath, StringComparer.OrdinalIgnoreCase);
        var rows = new List<FileHit>(names.Hits.Count + found.Count);
        foreach (var hit in names.Hits)
            rows.Add(found.Remove(hit.File.FullPath, out var other)
                ? hit with { Reason = "Name + text", InContents = true, Preview = other.Preview }
                : hit);
        foreach (var hit in content.Hits)
            if (found.ContainsKey(hit.File.FullPath)) rows.Add(hit with { InContents = true, Reason = "Contents" });
        return new FileMatches(rows, rows.Count, names.Error) { Engine=names.Engine };
    }

    private static StartEntry Row(FileHit hit)
    {
        string directory = Path.GetDirectoryName(hit.File.FullPath) ?? hit.File.Root;
        if (directory.Length > 58)
        {
            int start = directory.Length - 54;
            if (char.IsLowSurrogate(directory[start])) start++;
            directory = "…" + directory[start..];
        }
        return new("file:" + hit.File.FullPath, hit.File.Name, directory, "Files", "\uE8A5",
            hit.Reason, hit.File.Modified) { File = hit };
    }

    internal static bool Exact(StartEntry entry, string query)
    {
        var text = query.Trim();
        return entry.Name.Equals(text, StringComparison.OrdinalIgnoreCase) ||
            entry.Alias.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(text, StringComparer.OrdinalIgnoreCase);
    }

    internal static StartEntry[] Merge(StartEntry[] standard, FileMatches? matches, string query, string scope)
    {
        if (scope == "Files") return matches?.Hits.Select(Row).ToArray() ?? [];
        if (scope != "All" || string.IsNullOrWhiteSpace(query) || matches is not { Hits.Count: > 0 }) return standard;

        // Preserve exact Start commands and agent aliases before any file.
        // A full filename or stem then outranks an incomplete launcher match.
        var text = query.Trim();
        int at = standard.TakeWhile(row => Exact(row, text)).Count();
        int direct = standard.Skip(at).Take(3).TakeWhile(row =>
            row.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).Count();
        var files = matches.Hits.Take(8).Select(Row).ToArray();
        int exact = files.TakeWhile(row => row.Name.Equals(text, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileNameWithoutExtension(row.Name).Equals(text, StringComparison.OrdinalIgnoreCase)).Count();
        return [.. standard.Take(at), .. files.Take(exact), .. standard.Skip(at).Take(direct),
            .. files.Skip(exact), .. standard.Skip(at + direct)];
    }
}
