using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Daybreak;

// Tick count is monotonic even when the local time or time zone changes.
internal sealed class FocusCycle
{
    internal const int Duration = 25 * 60 * 1000;
    private long _paused = Duration;
    private long? _end;
    internal long Left(long now) => _end is { } end ? Math.Clamp(end - now, 0, Duration) : _paused;
    internal bool Running(long now) => _end.HasValue && Left(now) > 0;
    internal void Toggle(long now)
    {
        if (Running(now)) { _paused = Left(now); _end = null; }
        else _end = now + (Left(now) == 0 ? Duration : _paused);
    }
    internal void Reset() { _paused = Duration; _end = null; }
}

// Import data once. No path, executable, markup, network address or callback
// from the publisher is interpreted or retained as an instruction.
internal sealed record WidgetCard(int Version, string Title, string Detail,
    string? Value = null, int? Percent = null, string? Date = null)
{
    internal const int Limit = 4096;
    private static readonly JsonSerializerOptions Format = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 2,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static bool Label(string? text, int limit) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= limit && text.Trim() == text &&
        !text.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is
            UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    internal bool Valid => Version == 1 && Label(Title, 32) && Label(Detail, 72) &&
        (Date == null ? Label(Value, 24) && Percent is null or >= 0 and <= 100 :
            Value == null && Percent == null && DateOnly.TryParseExact(Date, "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _));

    internal string Display(DateOnly today)
    {
        if (Date == null) return Value!;
        int days = DateOnly.ParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture).DayNumber - today.DayNumber;
        return days switch
        {
            0 => "Today", 1 => "Tomorrow", -1 => "Yesterday",
            > 0 => $"{days:N0} days left", _ => $"{-days:N0} days ago"
        };
    }

    internal static WidgetCard Parse(string text)
    {
        const string invalid = "Check the widget format. Use a title, detail and either a value or a date.";
        if (text.Length > Limit || Encoding.UTF8.GetByteCount(text) > Limit)
            throw new InvalidDataException("Choose a JSON widget up to 4 KiB.");
        try
        {
            using var json = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 2 });
            var root = json.RootElement;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            if (root.ValueKind != JsonValueKind.Object ||
                root.EnumerateObject().Any(field => field.Value.ValueKind == JsonValueKind.Null || !keys.Add(field.Name)) ||
                root.Deserialize<WidgetCard>(Format) is not { Valid: true } card)
                throw new InvalidDataException(invalid);
            return card;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        { throw new InvalidDataException(invalid, ex); }
    }

    internal static string ReadLocal(string path)
    {
        string file = FileBrowser.Normalize(path);
        if (!Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase) || FileShares.IsMapped(file) ||
            new DriveInfo(file[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException("Choose a local JSON file.");
        var item = FileOperations.Pick(file);
        if (item.IsFolder || item.Size is < 1 or > Limit)
            throw new InvalidDataException("Choose a JSON widget up to 4 KiB.");
        byte[] bytes = new byte[item.Size];
        if (!FileBrowser.CheckCurrent(item, bytes, default))
            throw new IOException("The file changed or is unavailable.");
        int start = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        return new UTF8Encoding(false, true).GetString(bytes, start, bytes.Length - start);
    }
}

internal sealed record WidgetSlot(string Key, WidgetCard? Card = null, bool Visible = false,
    double? X = null, double? Y = null)
{
    internal bool Valid =>
        (Card == null ? Key is "focus" or "clock" or "week" :
            Card.Valid && Guid.TryParseExact(Key, "N", out _)) &&
        ((X == null && Y == null) || (X is >= 0 and <= 1 && Y is >= 0 and <= 1));

    internal string Title => Key switch
    {
        "focus" => "Focus timer", "clock" => "UTC clock", "week" => "This week", _ => Card!.Title
    };
}

// A null folder is a private, memory-only catalogue for the independent desktop.
internal sealed class WidgetCatalogue
{
    internal const string FileName = "widgets.json";
    internal const int MaxCards = 6;
    private sealed record Document(int Version, WidgetSlot[] Slots);
    private readonly string? _folder;
    private byte[]? _original;
    internal IReadOnlyList<WidgetSlot> Slots { get; private set; } =
        [new("focus"), new("clock"), new("week")];
    internal bool Unavailable { get; }

    internal WidgetCatalogue(string? folder)
    {
        _folder = folder;
        if (folder == null) return;
        try
        {
            if (Directory.Exists(folder) && !WorkspaceTarget.AvailableFolder(folder)) throw new InvalidDataException();
            _original = Read(Path.Combine(folder, FileName));
            if (_original == null) return;
            var document = JsonSerializer.Deserialize<Document>(_original);
            if (document is not { Version: 1, Slots: { Length: >= 3 and <= MaxCards + 3 } } ||
                document.Slots.Any(slot => slot is not { Valid: true }) ||
                document.Slots.Select(slot => slot.Key).Distinct().Count() != document.Slots.Length ||
                document.Slots.Count(slot => slot.Card == null) != 3)
                throw new InvalidDataException();
            Slots = document.Slots;
        }
        catch (Exception ex) when (Expected(ex)) { Unavailable = true; }
    }

    internal static WidgetCatalogue ForWorkspace(string defaults, string folder)
    {
        var gallery = new WidgetCatalogue(folder);
        if (gallery.Unavailable) throw new InvalidDataException();
        if (gallery._original == null)
        {
            var original = new WidgetCatalogue(defaults);
            if (original.Unavailable) throw new InvalidDataException();
            gallery.Save(original.Slots.ToArray());
        }
        return gallery;
    }

    internal static bool Expected(Exception ex) => ex is IOException or InvalidDataException or JsonException or
        UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or
        System.Security.SecurityException;

    private static byte[]? Read(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidDataException();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is < 1 or > 32768) throw new InvalidDataException();
            byte[] bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal void Add(WidgetCard card)
    {
        if (!card.Valid || Slots.Count >= MaxCards + 3 || Slots.Any(slot => slot.Card == card))
            throw new InvalidDataException("Check the widget or remove a previous import first.");
        Save([.. Slots, new(Guid.NewGuid().ToString("N"), card, true)]);
    }

    internal void SetVisible(string key, bool visible) =>
        Save(Slots.Select(s => s.Key == key ? s with { Visible = visible } : s).ToArray());

    internal void Move(string key, double x, double y) =>
        Save(Slots.Select(s => s.Key == key ? s with { X = x, Y = y } : s).ToArray());

    internal void ResetPositions() => Save(Slots.Select(s => s with { X = null, Y = null }).ToArray());

    internal void Remove(string key) => Save(Slots.Where(s => s.Key != key || s.Card == null).ToArray());

    private void Save(WidgetSlot[] next)
    {
        if (Unavailable || next.Any(slot => !slot.Valid)) throw new InvalidDataException();
        if (_folder != null)
        {
            if (!Directory.Exists(_folder)) Directory.CreateDirectory(_folder);
            if (!WorkspaceTarget.AvailableFolder(_folder)) throw new InvalidDataException();
            string path = Path.Combine(_folder, FileName);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, next));
            using var guard = new FileStream(path + ".lock", FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose);
            if (!Read(path).AsSpan().SequenceEqual(_original)) throw new IOException("Widget settings changed.");
            string temp = Path.Combine(_folder, Path.GetRandomFileName());
            bool created = false;
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    file.Write(bytes);
                    file.Flush(true);
                }
                if (_original == null) File.Move(temp, path);
                else File.Replace(temp, path, null);
                created = false;
                _original = bytes;
            }
            finally { if (created) File.Delete(temp); }
        }
        Slots = next;
    }
}
