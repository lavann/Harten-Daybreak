using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Daybreak;

// Working sets include shareable image pages. Only private resident bytes and
// private commit are additive across the desktop and the attached supervisor.
internal readonly record struct MemoryFootprint(long Resident, long? Private, long Commit, long PeakResident)
{
    internal long? Shareable => Private is long value ? Resident - value : null;
    internal static MemoryFootprint? Valid(ulong resident, ulong privateBytes, ulong commit, ulong peak)
    {
        if (resident > long.MaxValue || commit > long.MaxValue || peak > long.MaxValue) return null;
        return new((long)resident, privateBytes <= resident ? (long)privateBytes : null, (long)commit, (long)peak);
    }
}

internal sealed record MemoryReading(long At, string? Helper, int HelperId, MemoryFootprint? Desktop,
    MemoryFootprint? Recovery, long Heap, long Allocated, long GcCommit, long Fragmented,
    long[] Generations, int[] Collections, long CollectionIndex)
{
    internal long? Private => Desktop?.Private + (Helper == null ? 0L : Recovery?.Private);
    internal long? Commit => Desktop?.Commit + (Helper == null ? 0L : Recovery?.Commit);
}

// No background sampler. Only the open diagnostics view calls Read. The
// supplied Process has a live handle owned by the actual recovery session.
internal static class DaybreakMemory
{
    private sealed class Target(Process child, string name) : IDisposable
    {
        internal readonly Process Child = child;
        internal readonly string Name = name;
        public void Dispose() => Interlocked.CompareExchange(ref _active, null, this);
    }
    private static Target? _active;
    internal static IDisposable Attach(Process process, string role)
    {
        var target = new Target(process, role);
        Interlocked.Exchange(ref _active, target);
        return target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Counters
    {
        public uint Size, Faults;
        public nuint PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool;
        public nuint PageFile, PeakPageFile, PrivateUsage, PrivateWorkingSet;
        public ulong SharedCommit;
    }

    [DllImport("kernel32.dll", EntryPoint="K32GetProcessMemoryInfo")]
    private static extern bool Query(SafeProcessHandle process, ref Counters counters, uint size);

    internal static MemoryFootprint? Measure(Process process)
    {
        try
        {
            if (process.HasExited) return null;
            var size=(uint)Marshal.SizeOf<Counters>();
            var value=new Counters{Size=size,PrivateWorkingSet=nuint.MaxValue};
            if (!Query(process.SafeHandle,ref value,size))
            {
                // Older Windows can supply EX but not EX2.
                size=(uint)Marshal.OffsetOf<Counters>(nameof(Counters.PrivateWorkingSet));
                value=new Counters{Size=size,PrivateWorkingSet=nuint.MaxValue};
                if (!Query(process.SafeHandle,ref value,size)) return null;
            }
            return MemoryFootprint.Valid(value.WorkingSet,value.PrivateWorkingSet,value.PrivateUsage,value.PeakWorkingSet);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or
            EntryPointNotFoundException or UnauthorizedAccessException) { return null; }
    }

    internal static MemoryReading Read()
    {
        var gc=GC.GetGCMemoryInfo();
        var generations=new long[5];
        for(int i=0;i<Math.Min(generations.Length,gc.GenerationInfo.Length);i++)
        {
            var gen=gc.GenerationInfo[i];
            generations[i]=Math.Max(0,gen.SizeAfterBytes-gen.FragmentationAfterBytes);
        }
        var target=Volatile.Read(ref _active);
        int id=0;
        if(target!=null)
        {
            try {id=target.Child.Id;}
            catch(InvalidOperationException) { }
        }
        using var process=Process.GetCurrentProcess();
        return new(Environment.TickCount64,target?.Name,id,Measure(process),
            target==null || id==0 ? null : Measure(target.Child),GC.GetTotalMemory(false),
            GC.GetTotalAllocatedBytes(false),gc.TotalCommittedBytes,gc.FragmentedBytes,generations,
            [GC.CollectionCount(0),GC.CollectionCount(1),GC.CollectionCount(2)],gc.Index);
    }

    // Only used in existing disposable Windows exercises. Compare the
    // supervisor itself after identical startup and sampling delays.
    internal static async System.Threading.Tasks.Task<string> CompareAsync()
    {
        var target=Volatile.Read(ref _active) ?? throw new InvalidOperationException("Missing supervisor.");
        var measurements=new MemoryFootprint[9];
        await System.Threading.Tasks.Task.Delay(600);
        for(int i=0;i<measurements.Length;i++)
        {
            await System.Threading.Tasks.Task.Delay(160);
            measurements[i]=Measure(target.Child) ?? throw new InvalidOperationException("No helper memory reading.");
        }
        long Median(Func<MemoryFootprint,long> read)
        {
            var values=Array.ConvertAll(measurements,v=>read(v));
            Array.Sort(values);
            return values[values.Length/2];
        }
        return $"MEMORY {target.Name} n=9 privateRAM={Median(p=>p.Private??-1)} commit={Median(p=>p.Commit)} workingSet={Median(p=>p.Resident)} bytes";
    }
}

internal sealed class MemoryHistory
{
    internal const int Capacity=60;
    private readonly MemoryReading?[] _entries=new MemoryReading?[Capacity];
    internal int Count{get;private set;}
    internal MemoryReading? First{get;private set;}
    internal long? Peak{get;private set;}
    internal double? Rate{get;private set;}
    internal long? Change => Count==0 ? null : this[Count-1].Private - First?.Private;
    internal MemoryReading this[int index] => _entries[index]!;
    internal void Reset()
    {
        First=null;
        Peak=null;
        Rate=null;
        Count=0;
        Array.Clear(_entries);
    }
    internal void Add(MemoryReading reading)
    {
        if(Count>0)
        {
            var previous=this[Count-1];
            if(previous.HelperId!=reading.HelperId || previous.Helper!=reading.Helper || reading.At<previous.At)
                Reset();
            else
                Rate=reading.At>previous.At && reading.Allocated>=previous.Allocated ?
                    (reading.Allocated-previous.Allocated)*1000d/(reading.At-previous.At) : null;
        }
        First??=reading;
        if(reading.Private is long ram) Peak=Math.Max(Peak??0,ram);
        if(Count==Capacity)
        {
            Array.Copy(_entries,1,_entries,0,Capacity-1);
            Count--;
        }
        _entries[Count++]=reading;
    }
}
