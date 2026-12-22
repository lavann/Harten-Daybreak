using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Daybreak;

internal sealed record AttentionResults(IReadOnlyList<AttentionItem> Items, int HiddenDecisions);

internal sealed record AttentionFilter(string Kind = "All", string Query = "")
{
    private static readonly Regex NumberedName = new(@"\b(\p{L})\p{L}*\s+(\d+)\b", RegexOptions.NonBacktracking);

    internal AttentionResults Apply(AttentionSnapshot source, bool privacy)
    {
        // Private display uses the original aggregate counts. Even a match count
        // could disclose whether an agent or phrase appears in the protected list.
        if (privacy) return new([], 0);

        string[] words = Query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var visible = new List<AttentionItem>();
        int hidden = 0;
        foreach (var item in source.Items)
        {
            if ((Kind == "All" || Kind == item.Kind) && Matches(item, words))
                visible.Add(item);
            else if (item.Kind == "Decision")
                hidden++;
        }
        return new(visible, hidden);
    }

    private static bool Matches(AttentionItem item, string[] words)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        foreach (string word in words)
        {
            if (item.Agent.Name.Contains(word, comparison) || item.Agent.Summary.Contains(word, comparison) ||
                item.Label.Contains(word, comparison) || item.Kind.Contains(word, comparison)) continue;
            if (!MatchesAlias(item.Agent.Name, word)) return false;
        }
        return true;
    }

    // Use the same numbered names as Start, but require the whole alias.
    // Searching for H12 should not pick up Helper 120.
    private static bool MatchesAlias(string name, string word)
    {
        if (word.Length < 2 || !char.IsLetter(word[0]) || !char.IsDigit(word[1])) return false;
        foreach (Match match in NumberedName.Matches(name))
            if (word.Equals(match.Groups[1].Value + match.Groups[2].Value, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
}
