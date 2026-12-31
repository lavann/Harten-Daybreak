using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Media.Imaging;

namespace Daybreak;

// Each menu owns only its current viewport's requests. A shared STA worker
// serves both app pickers. No control or bitmap per catalogue entry.
internal sealed class StartIcons(StartSurface owner)
{
    private const int Limit = 48;
    private static readonly Dictionary<AppCatalog.IconKey, BitmapSource?> Cache = new();
    private static readonly Queue<AppCatalog.IconKey> Order = new();
    private static readonly LinkedList<Request> Pending = new();
    private static bool _running;
    private sealed record Request(AppCatalog.IconKey Key, WeakReference<StartIcons> Target);
    private readonly Dictionary<AppCatalog.IconKey,LinkedListNode<Request>> _pending=[];
    private readonly HashSet<AppCatalog.IconKey> _visible=[];
    internal void Begin()=>_visible.Clear();
    internal void End()
    {
        lock(Pending)
        {
            foreach(var (key,node) in _pending)
                if(!_visible.Contains(key))
                {
                    if(node.List!=null) Pending.Remove(node);
                    _pending.Remove(key);
                }
        }
    }

    internal BitmapSource? Get(AppCatalog.IconKey key)
    {
        _visible.Add(key);
        lock(Pending)
        {
            if(Cache.TryGetValue(key,out var icon))return icon;
            if(_pending.ContainsKey(key))return null;
            _pending[key]=Pending.AddLast(new Request(key,new(this)));
            if (_running)Monitor.Pulse(Pending);
            else
            {
                var worker=new Thread(Read){Name="Daybreak app icons",IsBackground=true};
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
                _running=true;
            }
            return null;
        }
    }
    private void Complete(LinkedListNode<Request> node)
    {
        if(_pending.GetValueOrDefault(node.Value.Key)!=node)return;
        _pending.Remove(node.Value.Key);
        owner.Refresh();
    }

    private static void Read()
    {
        while (true)
        {
            LinkedListNode<Request> node;
            BitmapSource? icon;
            bool cached;
            lock (Pending)
            {
                // A short grace period avoids starting a new thread for each
                // row during continuous scrolling. No idle polling.
                if (Pending.First == null) Monitor.Wait(Pending, 350);
                if (Pending.First == null) { _running = false; return; }
                node = Pending.First;
                Pending.RemoveFirst();
                cached = Cache.TryGetValue(node.Value.Key, out icon);
            }
            var key = node.Value.Key;
            if (!cached)
            {
                try
                {
                    using var cpuScope = DaybreakCpu.Measure(CpuArea.Catalogue);
                    var (item, program) = AppCatalog.IconSource(key);
                    icon = item != null ? ShellIcon.Item(item) : program != null ? ShellIcon.Program(program) : null;
                }
                catch (Exception) { icon = null; } // Missing or broken icon. Keep the glyph.
                lock (Pending)
                {
                    if (Order.Count >= Limit) Cache.Remove(Order.Dequeue());
                    Order.Enqueue(key);
                    Cache[key] = icon;
                }
            }
            if (node.Value.Target.TryGetTarget(out var target))
                target.Post(node);
        }
    }
    private void Post(LinkedListNode<Request> node)=>owner.Dispatcher.InvokeAsync(()=>Complete(node));
}
