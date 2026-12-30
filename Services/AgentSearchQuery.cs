using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Daybreak;

internal sealed record ChatHit(string Id,string Title,string Project,bool Archived,bool Subagent,
    ChatLine Line,string Excerpt,bool Approximate,int Position,int Length)
{
    public string Author => Line.User ? "You" : Line.Progress ? "Progress" : "Codex";
    public string Detail => string.Join("  ·  ",new[] { Author, Line.Time?.ToLocalTime().ToString("g"), Project,
        Archived ? "Archived" : Subagent ? "Subagent" : null, Approximate ? "Similar spelling" : null }
        .Where(s=>!string.IsNullOrWhiteSpace(s)));
    public string Hint => Title + Environment.NewLine + Detail + Environment.NewLine + Excerpt;
}
internal sealed record ChatMatches(ChatHit[] Hits,int Total,string? Error=null);

internal static class AgentSearchQuery
{
    private const StringComparison Ignore = StringComparison.OrdinalIgnoreCase;
    private static readonly Regex Tokens = new(@"(?:[a-z]+:)?""[^""]*""|[^\s]+",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex Decision = new(
        @"\b(approved?|approval|authori[sz]ed?|declined?|denied|rejected?|accepted|decision|decided|confirmed|go ahead|sign[ -]?off|green light)\b",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
        { "what","where","when","which","who","how","did","was","the","a","an","for","me","we","about","show","find","everything" };
    private readonly record struct Term(string Text,bool Exact);
    private readonly record struct Candidate(ChatThread Thread,ChatLine Line,int Position,int Length,bool Fuzzy);
    internal static bool IsDecision(string text) => Decision.IsMatch(text);

    internal static ChatMatches Find(ChatThread[] threads,string input,int limit,CancellationToken cancel)
    {
        string? agent=null,project=null;
        bool? user=null;
        bool decisions=false,archived=false,subagent=false;
        DateOnly? after=null,before=null,day=null;
        var terms=new List<Term>();
        foreach (Match m in Tokens.Matches(input.Trim()))
        {
            string raw=m.Value;
            int colon=raw.IndexOf(':');
            string key=colon>0 ? raw[..colon].ToLowerInvariant() : "";
            string value=raw[(colon+1)..].Trim('"');
            switch (key)
            {
                case "agent": case "thread": agent=value; break;
                case "project": project=value; break;
                case "from":
                    if (value.Equals("me",Ignore) || value.Equals("you",Ignore)) user=true;
                    else if (value.Equals("codex",Ignore)) user=false;
                    else return new([],0,"Choose from:me or from:codex.");
                    break;
                case "is":
                    if (value.Equals("decision",Ignore)) decisions=true;
                    else if (value.Equals("archived",Ignore)) archived=true;
                    else if (value.Equals("subagent",Ignore)) subagent=true;
                    else return new([],0,"Choose is:decision, is:archived or is:subagent.");
                    break;
                case "after": case "before": case "on": case "date":
                    if (!DateOnly.TryParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
                        return new([],0,"Use a date like 2026-12-01.");
                    if (key=="after") after=date;
                    else if (key=="before") before=date;
                    else day=date;
                    break;
                default:
                    string text=raw.Trim('"').TrimEnd('?');
                    if (text.Length>0) terms.Add(new(text,raw.StartsWith('"')));
                    break;
            }
        }
        if (terms.Count>1 && terms.Any(t=>t.Exact || !Common.Contains(t.Text)))
            terms.RemoveAll(t=>!t.Exact && Common.Contains(t.Text));
        string phrase=string.Join(' ',terms.Select(t=>t.Text));
        var ranked=new PriorityQueue<Candidate,(int,long,long)>();
        int total=0;
        var inTitle=new bool[terms.Count];
        foreach(var thread in threads)
        {
            cancel.ThrowIfCancellationRequested();
            if (agent!=null && !TitleMatches(thread.Title,agent) && !thread.Id.StartsWith(agent,Ignore) ||
                project!=null && !thread.Project.Contains(project,Ignore) || archived && !thread.Archived ||
                subagent && !thread.Subagent) continue;
            for(int t=0;t<terms.Count;t++) inTitle[t]=thread.Title.Contains(terms[t].Text,Ignore);
            bool represented=false;
            for(int i=thread.Messages.Length-1;i>=0;i--)
            {
                if ((i&31)==0) cancel.ThrowIfCancellationRequested();
                var line=thread.Messages[i];
                if (user.HasValue && line.User!=user || decisions && !line.Decision) continue;
                if (after.HasValue || before.HasValue || day.HasValue)
                {
                    if (line.Time is not { } stamp) continue;
                    var date=DateOnly.FromDateTime(stamp.LocalDateTime);
                    if (date<after || date>=before || day.HasValue && date!=day) continue;
                }
                int position=-1,score=0,missing=-1,length=0;
                for(int t=0;t<terms.Count;t++)
                {
                    int hit=line.Text.IndexOf(terms[t].Text,Ignore);
                    if (hit>=0)
                    {
                        if (position<0 || hit<position) { position=hit; length=terms[t].Text.Length; }
                        score+=inTitle[t] ? 20 : 16;
                    }
                    else if (inTitle[t]) score+=10;
                    else if (missing>=0 || terms[t].Exact || terms[t].Text.Length is <4 or >40)
                    { missing=-2; break; }
                    else missing=t;
                }
                if (missing==-2) continue;
                if (missing>=0)
                {
                    int found=Near(line.Text,terms[missing].Text);
                    if(found<0 && Near(thread.Title,terms[missing].Text)<0) continue;
                    if (found>=0)
                    {
                        position=found;
                        length=0;
                        while(found+length<line.Text.Length && char.IsLetterOrDigit(line.Text[found+length])) length++;
                    }
                    score-=24;
                }
                // A title match or an empty query needs one card per thread.
                if (position<0 && represented && !decisions && !user.HasValue && !day.HasValue && !after.HasValue && !before.HasValue) continue;
                represented=true;
                if (phrase.Length>0)
                {
                    int match=terms.Count>1 ? line.Text.IndexOf(phrase,Ignore) : -1;
                    if (match>=0)
                    { position=match; length=phrase.Length; score+=30; }
                    if (thread.Title.Equals(phrase,Ignore)) score+=25;
                    if (position==0) score+=4;
                    if (!line.Progress) score+=2;
                }
                total++;
                var candidate=new Candidate(thread,line,Math.Max(0,position),length,missing>=0);
                var priority=(score,line.Time?.UtcTicks??0L,line.Offset);
                if(ranked.Count<limit) ranked.Enqueue(candidate,priority);
                else ranked.EnqueueDequeue(candidate,priority);
            }
        }
        var hits=new ChatHit[ranked.Count];
        for(int i=hits.Length-1;i>=0;i--)
        {
            var (thread,line,position,length,fuzzy)=ranked.Dequeue();
            var start=Math.Max(0,position-44);
            if (start>0 && char.IsLowSurrogate(line.Text[start])) start--;
            int end=Math.Min(line.Text.Length,start+200);
            if (end<line.Text.Length && char.IsLowSurrogate(line.Text[end])) end--;
            string excerpt=(start==0?"":"…")+line.Text[start..end].ReplaceLineEndings(" ").Replace('\t',' ').Trim()+
                (end<line.Text.Length?"…":"");
            hits[i]=new(thread.Id,thread.Title,thread.Project,thread.Archived,thread.Subagent,line,excerpt,fuzzy,position,length);
        }
        return new(hits,total);
    }

    // An explicit filter for Studio 1 must not match Studio 10 to 19.
    private static bool TitleMatches(string title,string agent)
    {
        if (agent.Length==0) return true;
        for (int from=0;from<title.Length;)
        {
            int at=title.IndexOf(agent,from,Ignore);
            if (at<0) return false;
            int end=at+agent.Length;
            if ((!char.IsDigit(agent[0]) || at==0 || !char.IsDigit(title[at-1])) &&
                (!char.IsDigit(agent[^1]) || end==title.Length || !char.IsDigit(title[end]))) return true;
            from=at+1;
        }
        return false;
    }

    // One missing, extra, replaced or transposed character in one whole word.
    private static int Near(string source,string word)
    {
        for(int i=0;i<source.Length;)
        {
            if (!char.IsLetterOrDigit(source[i])) { i++;continue; }
            int start=i++;
            while(i<source.Length && char.IsLetterOrDigit(source[i])) i++;
            var a=source.AsSpan(start,i-start);
            var b=word.AsSpan();
            if (Math.Abs(a.Length-b.Length)>1) continue;
            int j=0;
            while(j<Math.Min(a.Length,b.Length) && char.ToUpperInvariant(a[j])==char.ToUpperInvariant(b[j])) j++;
            if (j==Math.Min(a.Length,b.Length)) return start;
            if (a.Length!=b.Length)
            {
                if (a[(j+(a.Length>b.Length?1:0))..].Equals(b[(j+(a.Length<b.Length?1:0))..],Ignore)) return start;
            }
            else if (a[(j+1)..].Equals(b[(j+1)..],Ignore) ||
                j+1<a.Length && char.ToUpperInvariant(a[j])==char.ToUpperInvariant(b[j+1]) &&
                char.ToUpperInvariant(a[j+1])==char.ToUpperInvariant(b[j]) && a[(j+2)..].Equals(b[(j+2)..],Ignore)) return start;
        }
        return -1;
    }
}
