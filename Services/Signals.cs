using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

internal sealed class MachineMeter
{
    private readonly object gate = new();
    private (long Idle, long Total)? previousCpu;
    private Dictionary<string, Traffic> previousTraffic = new();
    private readonly record struct Traffic(long Received, long Sent, long Timestamp);

    // CPU and network require two samples. Missing counters stay unknown, not zero.
    private double? _drive, _network;
    internal double?[] Sample() => SampleDesktop(true);
    internal double?[] SampleDesktop(bool detailed)
    {
        using var cpuScope = DaybreakCpu.Measure(CpuArea.Meters);
        lock (gate)
        {
            if (detailed) { _drive = SystemDrive(); _network = Network(); }
            return [Cpu(), Memory(), _drive, _network];
        }
    }

    internal (double? Cpu, double? Memory) SampleCpuMemory()
    {
        lock (gate)
            return (Cpu(), Memory());
    }

    private static double Percent(double used, double total) =>
        Math.Clamp(100.0 * used / total, 0.0, 100.0);

    private double? Cpu()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user))
            return null;

        // Windows counts idle ticks as kernel time.
        long total = kernel + user;
        var previous = previousCpu;
        previousCpu = (idle, total);
        if (previous is not { } last || total <= last.Total || idle < last.Idle)
            return null;

        long elapsed = total - last.Total;
        return Percent(elapsed - (idle - last.Idle), elapsed);
    }

    private static double? Memory()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhysical == 0)
            return null;

        return Percent(status.TotalPhysical - status.AvailablePhysical, status.TotalPhysical);
    }

    private static double? SystemDrive()
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            long total = drive.TotalSize;
            return total > 0 ? Percent(total - drive.TotalFreeSpace, total) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private double? Network()
    {
        NetworkInterface[] adapters;
        try
        {
            adapters = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (Exception ex) when (ex is NetworkInformationException or UnauthorizedAccessException)
        {
            return null;
        }

        var current = new Dictionary<string, Traffic>();
        double? peak = null;
        foreach (var adapter in adapters)
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback || adapter.Speed <= 0)
                continue;

            try
            {
                var stats = adapter.GetIPStatistics();
                var now = new Traffic(stats.BytesReceived, stats.BytesSent, Stopwatch.GetTimestamp());
                current[adapter.Id] = now;
                if (!previousTraffic.TryGetValue(adapter.Id, out var last) ||
                    now.Received < last.Received || now.Sent < last.Sent || now.Timestamp <= last.Timestamp)
                    continue;

                // A full-duplex adapter can send and receive at line speed simultaneously.
                long bytes = Math.Max(now.Received - last.Received, now.Sent - last.Sent);
                double seconds = Stopwatch.GetElapsedTime(last.Timestamp, now.Timestamp).TotalSeconds;
                if (seconds > 0)
                    peak = Math.Max(peak ?? 0, Percent(bytes * 8.0, adapter.Speed * seconds));
            }
            catch (Exception ex) when (ex is NetworkInformationException or UnauthorizedAccessException)
            {
                // A disconnected adapter shouldn't interrupt the remaining readings.
            }
        }
        previousTraffic = current;
        return peak;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile;
        public ulong TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}

internal sealed record Forecast(double Celsius, int Code);

internal static class WeatherClient
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = 64 * 1024
    };

    // The caller owns opt-in and refresh timing. No device location lookup.
    internal static async Task<Forecast?> FetchAsync(double latitude, double longitude, CancellationToken token)
    {
        if (token.IsCancellationRequested || !double.IsFinite(latitude) || !double.IsFinite(longitude) ||
            Math.Abs(latitude) > 90 || Math.Abs(longitude) > 180)
            return null;

        string uri = FormattableString.Invariant(
            $"https://api.open-meteo.com/v1/forecast?latitude={latitude:F3}&longitude={longitude:F3}&current=temperature_2m,weather_code&temperature_unit=celsius");
        try
        {
            byte[] response = await Client.GetByteArrayAsync(uri, token).ConfigureAwait(false);
            return Parse(response);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            return null;
        }
    }

    internal static Forecast? Parse(ReadOnlyMemory<byte> response)
    {
        try
        {
            using var json = JsonDocument.Parse(response);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("current", out var current) || current.ValueKind != JsonValueKind.Object ||
                !current.TryGetProperty("temperature_2m", out var temp) || temp.ValueKind != JsonValueKind.Number ||
                !temp.TryGetDouble(out var celsius) || !double.IsFinite(celsius) ||
                !current.TryGetProperty("weather_code", out var code) || code.ValueKind != JsonValueKind.Number ||
                !code.TryGetInt32(out var wmo) || wmo is < 0 or > 99)
                return null;

            return new Forecast(celsius, wmo);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
