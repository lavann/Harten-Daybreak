using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Daybreak;

internal static class PerformanceCounters
{
    private const uint MoreData = 0x800007D2, FormatDouble = 0x200;
    private const int MaxBytes = 16 * 1024 * 1024;

    internal static T? ReadArray<T>(nint counter, Func<IEnumerable<GpuMonitor.Counter>, T?> convert) where T : class
    {
        int stride = Marshal.SizeOf<FormattedItem>();
        // Counter instances can change between the size and data calls. Query the size again on a race.
        for (int retry = 0; retry < 2; retry++)
        {
            uint bytes = 0;
            if (PdhGetFormattedCounterArrayW(counter, FormatDouble, ref bytes, out _, 0) != MoreData ||
                bytes == 0 || bytes > MaxBytes) return null;
            nint buffer = Marshal.AllocHGlobal((int)bytes);
            try
            {
                uint capacity = bytes;
                uint status = PdhGetFormattedCounterArrayW(counter, FormatDouble, ref bytes, out uint count, buffer);
                if (status == MoreData) continue;
                if (status != 0 || count == 0 || count > capacity / stride) return null;
                return convert(ReadItems(buffer, (int)count, stride));
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return null;
    }

    private static IEnumerable<GpuMonitor.Counter> ReadItems(nint buffer, int count, int stride)
    {
        for (int i = 0; i < count; i++)
        {
            var item = Marshal.PtrToStructure<FormattedItem>(buffer + i * stride);
            if (item.Value.Status <= 1 && Marshal.PtrToStringUni(item.Name) is string name)
                yield return new GpuMonitor.Counter(name, item.Value.Usage, item.Value.Status);
        }
    }

    internal sealed class QueryHandle : SafeHandleZeroOrMinusOneIsInvalid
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
    internal static extern uint PdhOpenQueryW(nint source, nint userData, out QueryHandle query);
    [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern uint PdhAddEnglishCounterW(QueryHandle query, string path, nint userData, out nint counter);
    [DllImport("pdh.dll")]
    internal static extern uint PdhCollectQueryData(QueryHandle query);
    [DllImport("pdh.dll", ExactSpelling = true)]
    internal static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint bytes, out uint count, nint buffer);
    [DllImport("pdh.dll")]
    internal static extern uint PdhCloseQuery(nint query);
}
