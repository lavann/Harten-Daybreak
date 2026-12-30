using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace Daybreak;

// HTML is a standalone, script-free reader. Treat the entire conversation as
// untrusted text. Never retrieve a linked file or network image during export.
internal sealed class ThreadDocument(TextWriter output, ThreadFormat format)
{
    private bool Html => format == ThreadFormat.Html;
    private int _messages, _pictures, _omitted;
    private string _day = "";
    private static string H(string s) => WebUtility.HtmlEncode(s);
    private static readonly Regex Markup = new(
        @"\x60([^\x60\n]+)\x60|\*\*([^*\n]+)\*\*|(!?)\[([^\]\n]+)\]\(([^)\n]+)\)",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    internal void Begin(string title,string id,DateTimeOffset at)
    {
        string stamp = at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'",CultureInfo.InvariantCulture);
        if (!Html)
        {
            output.WriteLine($"# {Markdown(title.ReplaceLineEndings(" "))}\n\nExported {stamp}  \nCodex thread \u0060{id}\u0060\n");
            return;
        }
        output.WriteLine("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        output.WriteLine("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'\">");
        output.WriteLine($"<title>{H(title)}</title><style>{Style}</style></head><body><main id=\"top\">");
        output.WriteLine($"<header><b>DAYBREAK &nbsp; / &nbsp; AGENT PULSE</b><h1>{H(title)}</h1><small>Exported {stamp}<br>Codex thread · {H(id)}</small></header>");
        output.WriteLine("<input type=\"checkbox\" id=\"progress\" checked><nav><label for=\"progress\">Show progress updates</label><a href=\"#latest\">Latest ↓</a></nav><section>");
    }

    internal void Message(int turn, DateTimeOffset? time, bool user, bool progress, string body, List<string> images)
    {
        string name = user ? "You" : progress ? "Codex · Progress" : "Codex";
        string date = time?.ToString("dddd, dd MMMM yyyy", CultureInfo.InvariantCulture) ?? "Undated";
        string clock = time?.ToString("HH:mm:ss 'UTC'",CultureInfo.InvariantCulture) ?? "Time unknown";
        if (_day != date)
        {
            _day = date;
            output.WriteLine(Html ? $"<h2>{date}</h2>" : $"## {date}\n");
        }
        _messages++;
        if (Html)
        {
            string kind = user ? "user" : progress ? "update" : "reply";
            output.WriteLine($"<article class=\"{kind}\" id=\"m{_messages}\"><div><strong>{name}</strong><span>Turn {turn} &nbsp; · &nbsp; {clock}</span></div>");
            Render(body);
        }
        else
        {
            output.WriteLine($"### {name} · {clock} · Turn {turn}\n");
            output.WriteLine(Markdown(body));
        }
        foreach (var uri in images)
        {
            if (Html && Picture(uri))
            {
                output.Write("<img loading=\"lazy\" alt=\"Attached screenshot\" src=\"");
                output.Write(uri);
                output.WriteLine("\">");
                _pictures++;
            }
            else
            {
                _omitted++;
                output.WriteLine(Html ? "<p><em>Attachment unavailable</em></p>" : "\n*Image omitted in the text export.*");
            }
        }
        output.WriteLine(Html ? "</article>" : "");
    }

    private static bool Picture(string uri)
    {
        int comma = uri.IndexOf(',');
        if (comma < 0 || comma > 32 || uri.Length <= comma+1 || (uri.Length-comma-1)%4 != 0 ||
            uri[..comma] is not ("data:image/png;base64" or "data:image/jpeg;base64" or
                "data:image/webp;base64" or "data:image/gif;base64")) return false;
        return System.Buffers.Text.Base64.IsValid(uri.AsSpan(comma+1));
    }

    internal ExportSummary Finish(int skipped)
    {
        if (_messages == 0) throw new ExportProblem("No visible messages were found in this local thread.");
        string summary = $"{_messages:N0} messages · {_pictures:N0} embedded images";
        if (_omitted > 0) summary += $" · {_omitted:N0} images omitted";
        if (skipped > 0) summary += $" · {skipped:N0} incomplete or oversized records skipped";
        output.WriteLine(Html ? $"<footer id=\"latest\"><a href=\"#top\">Back to top ↑</a>{summary}</footer></section></main></body></html>" :
            $"---\n\n{summary}");
        return new(_messages,_pictures,_omitted,skipped);
    }

    // Preserve literal fenced code, but don't turn chat text into raw HTML or
    // automatically loaded pictures when opened in a Markdown viewer.
    private static string Markdown(string body)
    {
        using var input = new StringReader(body);
        var result = new System.Text.StringBuilder();
        string? fence = null;
        while (input.ReadLine() is string line)
        {
            if (fence != null)
            {
                if (line.Trim() == fence) fence = null;
            }
            else if (Fence(line) is string start) fence = start;
            else line = line.Replace("<","&lt;").Replace("![",@"\![");
            result.AppendLine(line);
        }
        if (fence != null) result.AppendLine(fence);
        return result.ToString().TrimEnd();
    }

    private static string? Fence(string line)
    {
        var text = line.TrimStart();
        if (!text.StartsWith("\u0060\u0060\u0060",StringComparison.Ordinal) && !text.StartsWith("~~~",StringComparison.Ordinal)) return null;
        int length=3;
        while (length < text.Length && text[length] == text[0]) length++;
        return text[..length];
    }

    private void Render(string body)
    {
        using var reader = new StringReader(body);
        string? fence = null;
        bool table = false;
        while (reader.ReadLine() is string line)
        {
            if (fence != null)
            {
                if (line.Trim()==fence) { output.WriteLine("</code></pre>"); fence=null; }
                else output.WriteLine(H(line));
                continue;
            }
            var s = line.Trim();
            if (s.Length >= 3 && s[0]=='|' && s[^1]=='|')
            {
                if (s.All(c=>c is '|' or '-' or ':' or ' ')) continue;
                if (!table) { table=true; output.Write("<table>"); }
                output.Write("<tr>");
                foreach (var cell in s[1..^1].Split('|'))
                {
                    output.Write("<td>"); Inline(cell.Trim()); output.Write("</td>");
                }
                output.WriteLine("</tr>");
                continue;
            }
            if (table) { output.WriteLine("</table>"); table=false; }
            if (Fence(line) is string start) { fence=start; output.Write("<pre><code>"); continue; }
            if (s.Length == 0) { output.WriteLine("<br>"); continue; }
            int heading=0;
            while (heading<s.Length && heading<6 && s[heading]=='#') heading++;
            bool head = heading>0 && heading<s.Length && s[heading]==' ';
            output.Write(head ? "<h3>" : "<p>");
            if (head) s=s[(heading+1)..];
            else if (s.StartsWith("- ",StringComparison.Ordinal) || s.StartsWith("* ",StringComparison.Ordinal)) s="• "+s[2..];
            Inline(s);
            output.WriteLine(head ? "</h3>" : "</p>");
        }
        if (fence != null) output.WriteLine("</code></pre>");
        if (table) output.WriteLine("</table>");
    }

    private void Inline(string text)
    {
        int offset=0;
        foreach (Match match in Markup.Matches(text))
        {
            output.Write(H(text[offset..match.Index]));
            if (match.Groups[1].Success) output.Write($"<code>{H(match.Groups[1].Value)}</code>");
            else if (match.Groups[2].Success) output.Write($"<strong>{H(match.Groups[2].Value)}</strong>");
            else
            {
                string label=H(match.Groups[4].Value), target=match.Groups[5].Value;
                if (match.Groups[3].Length==0 && Uri.TryCreate(target,UriKind.Absolute,out var url) && url.Scheme is "https" or "http")
                    output.Write($"<a href=\"{H(url.AbsoluteUri)}\" rel=\"noreferrer noopener\" target=\"_blank\">{label}</a>");
                else output.Write($"{label} <small>({H(target)})</small>");
            }
            offset=match.Index+match.Length;
        }
        output.Write(H(text[offset..]));
    }

    private const string Style = """
        *{box-sizing:border-box} :root{color-scheme:light dark;--bg:#f6f7f4;--panel:white;--ink:#172824;--muted:#556861;--accent:#026960;--line:#d9e1dc;--soft:#e0f1ec}
        @media(prefers-color-scheme:dark){:root{--bg:#0d1513;--panel:#152420;--ink:#eff6f1;--muted:#acbfb7;--accent:#89dfcc;--line:#354641;--soft:#203d36}}
        body{margin:0;background:var(--bg);color:var(--ink);font:16px/1.6 "Segoe UI",system-ui,sans-serif}
        main{max-width:920px;margin:auto;padding:30px 20px 60px;overflow-wrap:anywhere}
        header{padding:28px 32px;background:#122c27;color:white;border-radius:16px}header b{color:#ffc468;font-size:12px;letter-spacing:2px}
        header h1{font-size:clamp(24px,5vw,38px);line-height:1.2;margin:12px 0}header small{color:#c2d9d1}
        a{color:var(--accent);text-underline-offset:3px}nav{display:flex;align-items:center;justify-content:space-between;gap:8px;padding:14px 0;position:sticky;top:0;background:var(--bg);border-bottom:1px solid var(--line);font-size:14px;font-weight:600}
        nav label{cursor:pointer}nav label:before{display:inline-grid;place-items:center;border-radius:5px;width:20px;height:20px;content:"";border:1px solid var(--accent);margin-right:7px;vertical-align:middle}
        #progress{position:absolute;width:1px;height:1px;opacity:0}#progress:checked+nav label:before{background:var(--accent);color:var(--bg);content:"✓"}#progress:focus-visible+nav label{outline:2px solid var(--accent)}
        #progress:not(:checked)~section .update{display:none}h2{font-size:21px;margin:32px 0 16px}
        article{padding:18px 22px;margin:15px 0;border:1px solid var(--line);border-radius:13px;background:var(--panel)}
        article>div{display:flex;align-items:center;justify-content:space-between;gap:8px;font-size:13px;color:var(--muted);font-variant-numeric:tabular-nums;margin-bottom:8px}
        article>div strong{color:var(--accent)}article.user{background:var(--soft);border-color:transparent}
        article.update{font-size:15px;padding:5px 16px;border:0;border-left:2px solid var(--line);border-radius:0;background:none;margin:16px 0;color:var(--muted)}
        p,h3{margin:0 0 4px}pre,code{font:0.92em/1.55 Consolas,monospace;background:var(--bg);border-radius:4px}code{padding:1px 4px}
        pre{padding:12px;overflow:auto}table{border-collapse:collapse;display:block;overflow-x:auto}td{border:1px solid var(--line);padding:6px 10px}tr:first-child{font-weight:bold}
        img{max-width:100%;height:auto;border-radius:8px;margin:12px 0}footer{color:var(--muted);font-size:14px;padding:28px 0}footer a{float:right;margin-left:12px}
        @media(max-width:570px){main{padding:10px}header,article{padding:16px}}@media print{nav,#progress{display:none}main{padding:0}body{font-size:11pt}}
        """;
}
