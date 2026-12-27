using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Daybreak;

internal enum ReplyState { None, Queued, Unconfirmed }

// Records are per thread, question and occurrence. An interrupted send is
// never retried automatically. No question, option, answer or draft goes here.
internal sealed class ReplyLedger
{
    internal const string FileName = "reply-status.json";
    private readonly string _path;
    private readonly Dictionary<string, ReplyState> _states = new();
    internal bool ReadOnly { get; private set; }

    internal ReplyLedger(string folder)
    {
        _path = Path.Combine(folder, FileName);
        if (!File.Exists(_path)) return;
        try
        {
            var file = new FileInfo(_path);
            if (file.Length > 128 * 1024 || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException();
            var data = JsonSerializer.Deserialize<Dictionary<string, ReplyState>>(File.ReadAllBytes(_path));
            if (data == null || data.Count > 1024 || data.Any(p => p.Key.Length != 64 ||
                !p.Key.All(char.IsAsciiHexDigit) || p.Value is not (ReplyState.Queued or ReplyState.Unconfirmed)))
                throw new InvalidDataException();
            _states = data;
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        { ReadOnly = true; }
    }

    internal static string Fingerprint(string id, string? key, DateTimeOffset? at) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{id.ToLowerInvariant()}|{key}|{at?.UtcTicks}")));

    private static string Key(AttentionItem item) => Fingerprint(item.Agent.Id, item.QuestionKey, item.Agent.Updated);

    internal ReplyState Status(AttentionItem item) => _states.GetValueOrDefault(Key(item));

    internal void Set(AttentionItem item, ReplyState state)
    {
        if (ReadOnly || !item.CanAnswer || item.QuestionKey == null) throw new InvalidDataException();
        var next = new Dictionary<string, ReplyState>(_states);
        string key = Key(item);
        next.Remove(key);
        if (state != ReplyState.None) next.Add(key, state);
        if (next.Count > 1024) next.Remove(next.Keys.First());
        string root=Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(root);
        if (!WorkspaceTarget.AvailableFolder(root)) throw new IOException("Reply status folder unavailable.");
        var temp = Path.Combine(root, Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(next));
            File.Move(temp, _path, true);
        }
        finally { File.Delete(temp); }
        _states.Clear();
        foreach (var pair in next) _states.Add(pair.Key, pair.Value);
    }
}
