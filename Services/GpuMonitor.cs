using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Daybreak;

// One PDH query belongs to one ProcessMonitor. Its owner serialises samples and disposal.
internal sealed class GpuMonitor : IDisposable
{
    private const string Path = @"\GPU Engine(*)\Utilization Percentage";
    private const uint MoreData = 0x800007D2, FormatDouble = 0x200;
    private const int MaxBytes = 16 * 1024 * 1024;
    private QueryHandle? _query;
    private nint _counter;
    private long _previousStart, _retryAt;

    internal readonly record struct Counter(string Instance, double Usage, uint Status = 0);
    private readonly record struct Engine(ulong Adapter, uint Physical, uint Number);

    internal sealed class Result(double busiest, long since, IReadOnlyDictionary<int, double> usage)
    {
        internal double Total { get; } = busiest;

        // A PDH instance names a PID but has no creation time. Require the same process on both
        // sides of the interval and reject processes born after the first collection began.
        internal double? ForProcess(int id, long? started, long? previous) =>
            started is > 0 && started == previous && started <= since && usage.TryGetValue(id, out double value)
                ? value : null;
    }

    internal Result? Sample()
    {
        if (Environment.TickCount64 < _retryAt) return null;
        try
        {
            if (_query == null)
            {
                if (PdhOpenQueryW(0, 0, out _query) != 0 || _query.IsInvalid ||
                    PdhAddEnglishCounterW(_query, Path, 0, out _counter) != 0) return Unavailable();
            }

            long now = DateTime.UtcNow.ToFileTimeUtc();
            if (PdhCollectQueryData(_query) != 0) return Unavailable();
            long since = _previousStart;
            _previousStart = now;
            if (since == 0 || now <= since) return null;
            return ReadArray(since);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or
            BadImageFormatException or MarshalDirectiveException or UnauthorizedAccessException)
        {
            return Unavailable();
        }
    }

    private Result? Unavailable()
    {
        Dispose();
        // Missing provider or no accessible devices. Avoid opening a new query on every refresh.
        _retryAt = Environment.TickCount64 + 30_000;
        return null;
    }

    private Result? ReadArray(long since)
    {
        int stride = Marshal.SizeOf<FormattedItem>();
        // GPU contexts can change between the size and data calls. Query the size again on a race.
        for (int retry = 0; retry < 2; retry++)
        {
            uint bytes = 0;
            if (PdhGetFormattedCounterArrayW(_counter, FormatDouble, ref bytes, out _, 0) != MoreData ||
                bytes == 0 || bytes > MaxBytes) return null;
            nint buffer = Marshal.AllocHGlobal((int)bytes);
            try
            {
                uint capacity = bytes;
                uint status = PdhGetFormattedCounterArrayW(_counter, FormatDouble, ref bytes, out uint count, buffer);
                if (status == MoreData) continue;
                if (status != 0 || count == 0 || count > capacity / stride) return null;
                return Aggregate(ReadItems(buffer, (int)count, stride), since);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return null;
    }

    private static IEnumerable<Counter> ReadItems(nint buffer, int count, int stride)
    {
        for (int i = 0; i < count; i++)
        {
            var item = Marshal.PtrToStructure<FormattedItem>(buffer + i * stride);
            if (item.Value.Status <= 1 && Marshal.PtrToStringUni(item.Name) is string name)
                yield return new Counter(name, item.Value.Usage, item.Value.Status);
        }
    }

    internal static Result? Aggregate(IEnumerable<Counter> counters, long since)
    {
        var engines = new Dictionary<Engine, double>();
        var processes = new Dictionary<(int Id, Engine Engine), double>();
        foreach (var counter in counters)
        {
            // PDH_CSTATUS_VALID_DATA and PDH_CSTATUS_NEW_DATA are usable, including a real zero.
            if (counter.Status > 1 || !double.IsFinite(counter.Usage) || counter.Usage < 0 ||
                !TryParse(counter.Instance, out int pid, out var engine)) continue;
            engines[engine] = Math.Min(100, engines.GetValueOrDefault(engine) + counter.Usage);
            var key = (pid, engine);
            processes[key] = Math.Min(100, processes.GetValueOrDefault(key) + counter.Usage);
        }
        if (engines.Count == 0) return null;

        // Processes share a physical engine. Different engines can run simultaneously.
        double busiest = 0;
        foreach (double load in engines.Values) busiest = Math.Max(busiest, load);
        var usage = new Dictionary<int, double>();
        foreach (var (key, load) in processes)
            usage[key.Id] = Math.Max(usage.GetValueOrDefault(key.Id), load);
        return new Result(busiest, since, usage);
    }

    // pid_123_luid_0x00000000_0x0000ABCD_phys_0_eng_2_engtype_3D
    // The engine type is descriptive. The adapter LUID, physical index and engine number identify it.
    private static bool TryParse(ReadOnlySpan<char> name, out int id, out Engine engine)
    {
        engine = default;
        id = 0;
        Span<Range> parts = stackalloc Range[10];
        if (name.Split(parts, '_') < 9 ||
            !name[parts[0]].Equals("pid", StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(name[parts[1]], NumberStyles.None, CultureInfo.InvariantCulture, out id) ||
            !name[parts[2]].Equals("luid", StringComparison.OrdinalIgnoreCase) ||
            !Hex(name[parts[3]], out uint high) || !Hex(name[parts[4]], out uint low) ||
            !name[parts[5]].Equals("phys", StringComparison.OrdinalIgnoreCase) ||
            !uint.TryParse(name[parts[6]], NumberStyles.None, CultureInfo.InvariantCulture, out uint physical) ||
            !name[parts[7]].Equals("eng", StringComparison.OrdinalIgnoreCase) ||
            !uint.TryParse(name[parts[8]], NumberStyles.None, CultureInfo.InvariantCulture, out uint number))
            return false;
        engine = new Engine(((ulong)high << 32) | low, physical, number);
        return true;

        static bool Hex(ReadOnlySpan<char> token, out uint value)
        {
            value = 0;
            return token.Length is >= 3 and <= 10 && token.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                uint.TryParse(token[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }
    }

    public void Dispose()
    {
        _query?.Dispose(); // PdhCloseQuery also releases its counters.
        _query = null;
        _counter = 0;
        _previousStart = 0;
    }

    private sealed class QueryHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public QueryHandle() : base(true) { }
        protected override bool ReleaseHandle() => PdhCloseQuery(handle) == 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FormattedValue
    {
        public uint Status;
        public double Usage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FormattedItem
    {
        public nint Name;
        public FormattedValue Value;
    }

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhOpenQueryW(nint source, nint userData, out QueryHandle query);
    [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(QueryHandle query, string path, nint userData, out nint counter);
    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(QueryHandle query);
    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint bytes, out uint count, nint buffer);
    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(nint query);
}
