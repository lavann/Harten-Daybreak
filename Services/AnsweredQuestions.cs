using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

// Codex may record a response as plain chat with no question identifier.
// Only the user's explicit action can acknowledge one of these locally.
// Never alter Codex, delivery receipts or the source tracking checkpoint.
internal sealed partial class AttentionInbox
{
    internal const string AnsweredFile = "answered-questions.json";
    private readonly Dictionary<string, int> _answered = new(StringComparer.Ordinal);
    private string[] _answerOrder = [];
    private bool _answersReadOnly;

    private void LoadAnswered()
    {
        if (_folder == null) return;
        try
        {
            var file = new FileInfo(Path.Combine(_folder, AnsweredFile));
            if (!file.Exists) return;
            if (file.Length > 96 * 1024 || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException();
            var rows = JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(file.FullName));
            if (rows == null || rows.Length > Limit ||
                rows.Any(r => r is not { Length: 64 } || !r.All(char.IsAsciiHexDigitUpper)) ||
                rows.Distinct(StringComparer.Ordinal).Count() != rows.Length) throw new InvalidDataException();
            SetAnswered(rows);
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _answersReadOnly = true;
        }
    }

    private void SetAnswered(string[] rows)
    {
        _answerOrder = rows;
        _answered.Clear();
        for (int i = 0; i < rows.Length; i++) _answered.Add(rows[i], i);
    }

    internal bool AlreadyAnswered(AttentionSnapshot current, AttentionItem item, bool privacy)
    {
        if (privacy || !item.CanAcknowledge || !current.Items.Contains(item)) return false;
        string key = ReplyLedger.Fingerprint(item.Agent.Id, item.QuestionKey, item.Agent.Updated);
        if (_answered.ContainsKey(key)) return false;
        SaveAnswered(_answerOrder.Append(key).TakeLast(Limit).ToArray());
        return true;
    }

    internal bool RestoreAnswered(AttentionSnapshot current, string key, bool privacy)
    {
        if (privacy || key != current.RestoreQuestion || !_answered.ContainsKey(key)) return false;
        SaveAnswered(_answerOrder.Where(x => x != key).ToArray());
        return true;
    }

    private void SaveAnswered(string[] next)
    {
        if (_folder == null) { SetAnswered(next); return; }
        if (_answersReadOnly) throw new InvalidDataException("Question history is read only.");
        Directory.CreateDirectory(_folder);
        string temp = Path.Combine(_folder, Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(next));
            File.Move(temp, Path.Combine(_folder, AnsweredFile), true);
            SetAnswered(next);
        }
        finally { File.Delete(temp); }
    }
}
