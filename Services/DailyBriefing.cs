using System;
using System.Collections.Generic;
using System.Linq;

namespace Daybreak;

internal enum BriefingRange { Since, Overnight, Day, Week }

internal sealed record BriefingRow(string Id, string Name, string Kind, string Label, string Detail,
    DateTimeOffset? At, AttentionItem? Request = null, int Finished = 0)
{
    internal string Source => AgentProviders.Source(Id);
    internal bool Codex => AgentEntry.ConversationUrl(Id) != null;
}

// Only the current inbox can declare a question, error or review outstanding.
// History counts observations over time and never reopens a resolved item.
internal sealed record DailyBriefing(DateTimeOffset Checked, DateTimeOffset From, int Selected, bool Private,
    int Decisions, int Errors, int Reviews, int Active, int Unavailable, int Changed, int Finished,
    string? Warning, BriefingRow[] Pending, BriefingRow[] Updates, BriefingRow[] Running)
{
    // A recent, still-selected source is a safe way back to the work, even
    // after a checkpoint has cleared the progress list.
    internal BriefingRow? Resume { get; init; }
    internal bool CanMark => !Private && Selected > 0 && Checked != default && Warning == null &&
        Unavailable == 0 && Changed > 0;

    private static string Caption(bool problem,int changed,int finished) =>
        problem ? (changed>0 ? $"{changed} updated · Check" : "Check sources") :
        changed>0 ? $"{changed} updated · {finished} done" : "No new updates";

    internal string? Glance => Selected == 0 ? null : Private ? "Private" : Checked == default ? "Checking…" :
        Caption(Warning!=null || Unavailable>0,Changed,Finished);

    private static bool Incomplete(AgentEntry a,DateTimeOffset through) =>
        a.Status is "Unknown" or "Stale" || a.QuestionCheckIncomplete || a.Updated==null ||
        a.Updated==default(DateTimeOffset) || a.Updated>through;

    // The desktop only needs totals. Never format or sort messages for a
    // closed briefing, particularly when a source has many pending questions.
    internal static string? GlanceFor(PulseSnapshot pulse,AttentionSnapshot inbox,IReadOnlyCollection<string> selection,
        bool privacy,BriefingHistory history)
    {
        if (selection.Count==0) return null;
        if (privacy) return "Private";
        if (pulse.Checked==default) return "Checking…";
        var ids=selection.ToHashSet(StringComparer.Ordinal);
        var seen=new HashSet<string>(StringComparer.Ordinal);
        bool problem=pulse.Error!=null || inbox.Error!=null || history.Error!=null;
        foreach (var agent in pulse.Agents)
            if (ids.Contains(agent.Id) && seen.Add(agent.Id)) problem |= Incomplete(agent,pulse.Checked);
        var since=Start(BriefingRange.Since,pulse.Checked,history.Since,TimeZoneInfo.Local);
        int finished=0;
        var changed=new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in history.Entries)
        {
            if (e.At<=since || e.At>pulse.Checked || !seen.Contains(e.Id)) continue;
            changed.Add(e.Id);
            if (e.State=="Completed") finished++;
        }
        return Caption(problem || seen.Count!=ids.Count,changed.Count,finished);
    }

    internal IEnumerable<BriefingRow> Overview()
    {
        // A new report can already be the first item in the review queue.
        // Keep the queue and the progress filter complete without showing it twice.
        var shown = new HashSet<(string,DateTimeOffset?)>();
        foreach (var item in Pending)
        {
            if (item.Request?.QuestionKey == null) shown.Add((item.Id,item.At));
            yield return item;
        }
        foreach (var row in Updates)
            if (shown.Add((row.Id,row.At))) yield return row;
        foreach (var row in Running)
            if (shown.Add((row.Id,row.At))) yield return row;
    }

    internal static DateTimeOffset Start(BriefingRange range,DateTimeOffset through,DateTimeOffset? since,
        TimeZoneInfo zone)
    {
        if (through==default) return default;
        var oldest=through.Subtract(TimeSpan.FromTicks(Math.Min(through.UtcTicks,TimeSpan.FromDays(7).Ticks)));
        if (range==BriefingRange.Week) return oldest;
        if (range==BriefingRange.Since && since is { } previous && previous<=through)
            return previous<oldest ? oldest : previous;
        if (range==BriefingRange.Overnight)
        {
            var local=TimeZoneInfo.ConvertTime(through,zone);
            var evening=local.Date.AddHours(18);
            if (local.Hour<18) evening=evening.AddDays(-1);
            // Use the offset at the start, including nights when the clocks change.
            return new DateTimeOffset(evening,zone.GetUtcOffset(evening));
        }
        return through-oldest<TimeSpan.FromDays(1) ? oldest : through.AddDays(-1);
    }

    internal static DailyBriefing Build(PulseSnapshot pulse,AttentionSnapshot inbox,IEnumerable<string> selection,
        bool privacy,BriefingHistory history,BriefingRange range = BriefingRange.Since)
    {
        var ids=selection.Where(AgentProviders.ValidId).Distinct().Take(100).ToHashSet(StringComparer.Ordinal);
        var agents=pulse.Agents.Where(a=>ids.Contains(a.Id)).DistinctBy(a=>a.Id).ToArray();
        var visible=agents.Select(a=>a.Id).ToHashSet(StringComparer.Ordinal);
        var pending=inbox.Items.Where(i=>visible.Contains(i.Agent.Id)).ToArray();
        int decisions=pending.Count(i=>i.Kind=="Decision"), errors=pending.Count(i=>i.Kind=="Error");
        int reviews=pending.Count(i=>i.Kind=="Review");
        int active=agents.Count(a=>a.Status=="Active" && a.Updated!=default(DateTimeOffset) && a.Updated<=pulse.Checked);
        int missing=ids.Count-agents.Length+agents.Count(a=>Incomplete(a,pulse.Checked));
        if (privacy) return new(default,default,ids.Count,true,decisions,errors,reviews,active,missing,0,0,null,[],[],[]);
        var through=pulse.Checked;
        var from=Start(range,through,history.Since,TimeZoneInfo.Local);
        var warnings=new List<string>();
        if (ids.Count>0 && through!=default)
        {
            if (pulse.Error!=null) warnings.Add("Activity could not be refreshed.");
            else if (inbox.Error!=null) warnings.Add("Some attention items could not be verified.");
            if (missing>0) warnings.Add(missing==1 ? "One source needs checking." : $"{missing} sources need checking.");
            if (history.Error!=null) warnings.Add(history.Error);
        }
        var names=ThreadChoice.ForPicker(agents.Select(a=>new ThreadChoice(a.Id,TurnSample.Clean(a.Name,130),a.Updated)))
            .ToDictionary(a=>a.Id,a=>a.Name);
        // Prefer a question that still needs an answer, then the oldest pending
        // decision. Queued answers must not solicit a second answer.
        var actions=pending.OrderBy(i=>i.PermissionId!=null ? -1 : i.Kind=="Decision" && i.Delivery==ReplyState.None ? 0 :
                i.Kind=="Error" ? 1 : i.Kind=="Decision" ? 2 : 3)
            .ThenBy(i=>i.Kind=="Decision" ? i.Agent.Updated : null)
            .ThenByDescending(i=>i.Agent.Updated).ThenBy(i=>i.Agent.Id,StringComparer.Ordinal)
            .Select(i=>new BriefingRow(i.Agent.Id,names[i.Agent.Id],i.Kind,i.Label,
                TurnSample.Clean(i.Agent.Summary,640),i.Agent.Updated,i)).ToArray();

        var stamps=history.Entries.Where(e=>visible.Contains(e.Id) && e.At>from && e.At<=through)
            .ToLookup(e=>e.Id,StringComparer.Ordinal);
        var updates=new List<BriefingRow>();
        var running=new List<BriefingRow>();
        foreach (var agent in agents)
        {
            string id=agent.Id;
            var signals=stamps[id];
            int done=signals.Count(e=>e.State=="Completed");
            var status=ActivityTimeline.State(agent);
            var last=signals.OrderByDescending(e=>e.At).ThenByDescending(e=>e.State==status).FirstOrDefault();
            bool live=agent.Updated is { } at && at!=default && at<=through && agent.Status is not ("Unknown" or "Stale");
            string detail=TurnSample.Clean(agent.Summary,320);
            if (agent.Status=="Active" && live)
                running.Add(new(id,names[id],"Active","Running",detail,agent.Updated));
            if (last==null) continue;
            bool current=live && agent.Updated==last.At && status==last.State;
            // A stale or unavailable source must never acquire a present-tense
            // status or somebody else's summary from an earlier observation.
            string label = current ? status switch
            {
                "Active"=>"Running", "Waiting"=>"Waiting", "Completed"=>"Completed", _=>"Error"
            } : last.State switch
            {
                "Completed"=>"Earlier completion", "Waiting"=>"Earlier request",
                "Error"=>"Earlier error", _=>"Earlier activity"
            };
            updates.Add(new(id,names[id],"Progress",label,current ? detail : "",last.At,null,done));
        }
        var recent=agents.Where(a=>a.Status is "Active" or "Idle" && a.Updated!=null &&
            a.Updated<=through && through-a.Updated<=TimeSpan.FromDays(7) && !a.QuestionCheckIncomplete)
            .OrderByDescending(a=>a.Status=="Active").ThenByDescending(a=>a.Updated).FirstOrDefault();
        return new(through,from,ids.Count,false,decisions,errors,reviews,active,missing,updates.Count,
            updates.Sum(r=>r.Finished),warnings.Count==0?null:string.Join(" ",warnings),actions,
            updates.OrderByDescending(r=>r.At).ToArray(),running.OrderByDescending(r=>r.At).ToArray())
        {
            Resume=recent==null ? null : new(recent.Id,names[recent.Id],"Resume","Resume","",recent.Updated)
        };
    }
}
