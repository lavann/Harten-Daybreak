using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

// All authority comes from an outstanding, live hook invocation. The public
// attention row carries a random ticket, never the request body or decision.
internal sealed class DecisionQueue(Action changed)
{
    private sealed class Request(PermissionPrompt prompt, AttentionItem item, CancellationToken stop)
    {
        internal readonly PermissionPrompt Prompt=prompt;
        internal readonly AttentionItem Item=item;
        internal readonly CancellationToken Stop=stop;
        internal readonly long End=Environment.TickCount64+60000;
        internal readonly TaskCompletionSource<string> Result=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Seconds=>Stop.IsCancellationRequested ? 0 : (int)Math.Max(0,(End-Environment.TickCount64+999)/1000);
    }

    private readonly object _gate=new();
    private readonly Dictionary<Guid,Request> _pending=[];
    private Dictionary<(string Provider,string Session),AgentEntry> _sources=[];
    internal int Count { get {lock(_gate) return _pending.Count;} }

    internal void Configure(Profile profile, PulseSnapshot snapshot,bool codex,bool claude)
    {
        var sources=new Dictionary<(string,string),AgentEntry>();
        if (!profile.PulsePrivate && snapshot.Error==null && (codex || claude))
        {
            var selected=profile.PulseThreads.ToHashSet(StringComparer.Ordinal);
            foreach(var row in snapshot.Agents.OrderBy(a=>a.Id=="claude:latest"))
            {
                if (!selected.Contains(row.Id) || row.Status=="Unknown" || row.Updated==null) continue;
                string? session;
                string provider;
                if (codex && row.CanOpen) (provider,session)=("codex",row.Id);
                else if (claude && row.Id.StartsWith("claude:",StringComparison.Ordinal))
                    (provider,session)=("claude",row.Id=="claude:latest"?row.LiveSession:row.Id[7..]);
                else continue;
                if (!Guid.TryParseExact(session,"D",out var guid) || guid==Guid.Empty) continue;
                sources.TryAdd((provider,guid.ToString("D")),new(row.Id,row.Name,"Waiting","",null));
            }
        }
        lock (_gate)
        {
            _sources=sources;
            foreach (var (id,pending) in _pending.ToArray())
            {
                if (Current(pending)) continue;
                _pending.Remove(id);
                pending.Result.TrySetResult("");
            }
        }
    }

    private bool Current(Request r) => r.Seconds>0 &&
        _sources.TryGetValue((r.Prompt.Provider,r.Prompt.Session),out var agent) && agent.Id==r.Item.Agent.Id;

    internal async Task<string> Offer(PermissionPrompt prompt,CancellationToken stop)
    {
        var id=Guid.NewGuid();
        Request request;
        lock (_gate)
        {
            if (stop.IsCancellationRequested || _pending.Count>=8 ||
                !_sources.TryGetValue((prompt.Provider,prompt.Session),out var source)) return "";
            var agent=source with
            {
                Updated=DateTimeOffset.UtcNow, PendingInput=true,
                Summary=$"{AgentProviders.Source(source.Id)} requests permission for {prompt.Tool}. Review the full request before deciding."
            };
            request=new Request(prompt,new AttentionItem(agent,"Decision"){PermissionId=id},stop);
            _pending.Add(id,request);
        }
        try
        {
            changed();
            return await request.Result.Task.WaitAsync(TimeSpan.FromSeconds(60),stop).ConfigureAwait(false);
        }
        catch (Exception ex) when(ex is OperationCanceledException or TimeoutException) {return "";}
        finally
        {
            lock (_gate) _pending.Remove(id);
            changed();
        }
    }

    internal AttentionSnapshot Include(AttentionSnapshot inbox)
    {
        lock (_gate)
        {
            if (_pending.Count==0) return inbox;
            var items=_pending.Values.Where(Current).Select(x=>x.Item).ToArray();
            if (items.Length==0) return inbox;
            // A provider's generic "waiting" observation can describe the
            // same prompt. Keep all independently tracked questions and reports.
            var rest=inbox.Items.Where(i=>i.Kind!="Decision" || i.QuestionKey!=null ||
                !items.Any(p=>p.Agent.Id==i.Agent.Id));
            return inbox with { Items=items.Concat(rest).ToArray() };
        }
    }

    internal PermissionPrompt? Inspect(Guid id)
    {
        lock (_gate) return _pending.TryGetValue(id,out var r) && Current(r) ? r.Prompt : null;
    }

    internal int Seconds(Guid id)
    {
        lock (_gate) return _pending.TryGetValue(id,out var r) && Current(r) ? r.Seconds : 0;
    }

    internal bool Respond(Guid id,string decision)
    {
        lock (_gate)
        {
            if (!_pending.Remove(id,out var r)) return false;
            if (!Current(r) || decision is not ("allow" or "deny"))
            {
                r.Result.TrySetResult("");
                return false;
            }
            return r.Result.TrySetResult(decision);
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _sources.Clear();
            foreach (var r in _pending.Values) r.Result.TrySetResult("");
            _pending.Clear();
        }
    }
}
