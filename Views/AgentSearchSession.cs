using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Daybreak;

// The dispatcher owns request lifetimes. At most one inventory worker reads
// Codex, independently of the short-lived queries that arrive as a user types.
internal sealed class AgentSearchSession
{
    private readonly DispatcherTimer _idle = new(DispatcherPriority.Background) { Interval=TimeSpan.FromSeconds(90) };
    private CancellationTokenSource? _worker;
    private long _next;
    private bool _evict;
    internal AgentSearchIndex Index { get; }
    internal bool Enabled { get; private set; }
    internal bool Reading => _worker!=null;
    internal bool Changing { get; private set; }
    internal string? Error { get; private set; }

    internal AgentSearchSession(AgentSearchIndex index)
    {
        Index=index;
        Enabled=index.Enabled;
        _idle.Tick+=(_,_)=>Forget();
    }

    internal void Forget()
    {
        _idle.Stop();
        _worker?.Cancel();
        _evict=true;
        _next=0;
        if (!Reading && !Changing) Index.ClearMemory();
    }

    internal void Release()
    {
        _idle.Stop();
        if (Reading || Index.Threads.Length>0) _idle.Start();
    }

    internal async void Refresh(bool force=false)
    {
        _idle.Stop();
        _evict=false;
        if (!Enabled || Reading || Changing || !force && Environment.TickCount64<_next) return;
        using var request = _worker = new CancellationTokenSource();
        try
        {
            await Task.Run(() =>
            {
                using var scope=DaybreakCpu.Measure(CpuArea.Index);
                Index.Refresh(request.Token);
            });
            Enabled=Index.Enabled;
            Error=null;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Index.ClearMemory();
            Error="Couldn’t read the local Codex index. Check access and refresh.";
        }
        finally
        {
            _worker=null;
            if (_evict) Index.ClearMemory();
            _next=request.IsCancellationRequested ? 0 : Environment.TickCount64+6000;
        }
    }

    internal async Task Configure(bool enable)
    {
        if (Changing) return;
        Changing=true;
        Error=null;
        Enabled=false;
        Forget();
        try
        {
            while (Reading) await Task.Delay(25);
            await Task.Run(()=>Index.Configure(enable));
            Enabled=Index.Enabled;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        { Error="Couldn’t update the search index. Check local folder permissions."; }
        finally { Changing=false; }
    }
}
