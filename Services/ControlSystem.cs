using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;

namespace Daybreak;

internal sealed record ControlOverview(string Network, string Bluetooth, string Displays, string Battery, string Power)
{
    internal static readonly ControlOverview Empty = new("Checking…", "Checking…", "Checking…", "Checking…", "Checking…");
}

internal static class ControlSystem
{
    private const string Unknown = "Unavailable";

    // No device names or SSIDs. The tray only needs current link and power
    // state while closed, not radio, monitor or brightness enumeration.
    internal static (string Network, string Battery, int? Percent, bool? Plugged) TrayStatus()
    {
        string network = ReadSafely(Network);
        if (!GetSystemPowerStatus(out var status)) return (network, Unknown, null, null);
        int? percent = status.Percent <= 100 && (status.Flags == 255 || (status.Flags & 128) == 0)
            ? status.Percent : null;
        bool? plugged = status.Ac <= 1 ? status.Ac == 1 : null;
        return (network, BatteryLabel(status.Ac, status.Flags, status.Percent), percent, plugged);
    }

    // Run on a worker when the panel opens. Independent probes keep unavailable
    // hardware from hiding the remaining controls. No network probes or device names.
    internal static ControlOverview Read()
    {
        PowerStatus? status = null;
        string battery = ReadSafely(() =>
        {
            if (!GetSystemPowerStatus(out var power)) return Unknown;
            status = power;
            return BatteryLabel(power.Ac, power.Flags, power.Percent);
        });
        string plan = ReadSafely(ActivePlan);
        return new(ReadSafely(Network), ReadSafely(Bluetooth), ReadSafely(Displays), battery,
            status?.Saver == 1 ? (plan == Unknown ? "Energy saver" : plan + " · Energy saver") : plan);
    }

    private static string ReadSafely(Func<string> probe)
    {
        try { return probe(); }
        catch (Exception error) when (error is not OutOfMemoryException) { return Unknown; }
    }

    // Only these built-in Settings pages may be launched, and only on a click.
    // Power & battery is available on desktops where the battery-only URIs fail.
    internal static string? SettingsUri(string key) => key switch
    {
        "network" => "ms-settings:network-status",
        "bluetooth" => "ms-settings:bluetooth",
        "displays" => "ms-settings:display",
        "battery" or "power" => "ms-settings:powersleep",
        "audio" => "ms-settings:sound",
        "mixer" => "ms-settings:apps-volume",
        _ => null
    };

    internal static bool Open(string key)
    {
        if (SettingsUri(key) is not string uri) return false;
        try
        {
            using var request = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            return true;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException or
            UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException) { return false; }
    }

    internal static string BatteryLabel(byte ac, byte flags, byte percent)
    {
        if (flags != 255 && (flags & 128) != 0) return ac == 1 ? "Plugged in · No battery" : "No battery";
        string source = ac switch
        {
            1 when flags != 255 && (flags & 8) != 0 => "Charging",
            1 => "Plugged in", 0 => "On battery", _ => ""
        };
        if (percent <= 100) return source.Length == 0 ? $"{percent}%" : $"{percent}% · {source}";
        return source.Length == 0 ? Unknown : source;
    }

    private static string ActivePlan()
    {
        if (PowerGetActiveScheme(0, out nint scheme) != 0 || scheme == 0) return Unknown;
        try { return PlanLabel(Marshal.PtrToStructure<Guid>(scheme)); }
        finally { LocalFree(scheme); }
    }

    // A custom power plan may be named after an account, workplace or project.
    internal static string PlanLabel(Guid plan) => plan.ToString("D") switch
    {
        "381b4222-f694-41f0-9685-ff5bb260df2e" => "Balanced",
        "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" => "High performance",
        "a1841308-3541-4fab-bc81-f71556f20b4a" => "Power saver",
        "e9a42b02-d5df-448d-aa00-03f14749eb61" => "Ultimate performance",
        _ => plan == Guid.Empty ? Unknown : "Custom plan"
    };

    private static string Displays()
    {
        const int monitorCount = 80;
        int count = GetSystemMetrics(monitorCount);
        nint previous = SetThreadDpiAwarenessContext(-4); // Per-monitor v2 for physical pixel coordinates.
        if (previous == 0) return DisplayLabel(count, 0, 0);
        try
        {
            var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(MonitorFromPoint(default, 1), ref info)) return DisplayLabel(count, 0, 0);
            return DisplayLabel(count, info.Right - info.Left, info.Bottom - info.Top);
        }
        finally { SetThreadDpiAwarenessContext(previous); }
    }

    internal static string DisplayLabel(int count, int width, int height)
    {
        if (count <= 0) return Unknown;
        string label = count == 1 ? "1 display" : $"{count} displays";
        return width > 0 && height > 0 ? $"{label} · {width} × {height}" : label;
    }

    internal enum Connectivity { Unknown, None, Local, Internet, Constrained, Hidden }
    internal readonly record struct Link(NetworkInterfaceType Type, long Speed, Connectivity Level, bool HasGateway = false)
    {
        private string Kind => Type switch
        {
            NetworkInterfaceType.Wireless80211 => "Wi-Fi",
            NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or
                NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT => "Ethernet",
            NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 => "Cellular",
            NetworkInterfaceType.Tunnel => "Tunnel",
            _ => "Network"
        };

        // Windows' connectivity hint wins. Break ties in favour of a named
        // transport and a gateway over a virtual adapter's synthetic speed.
        private bool ReportsLinkSpeed => Kind is "Wi-Fi" or "Ethernet" or "Cellular";
        internal int Rank => (Level switch
        {
            Connectivity.Internet => 4, Connectivity.Constrained => 3, Connectivity.Local => 2,
            Connectivity.Unknown => 1, _ => 0
        }) * 4 + (ReportsLinkSpeed ? 2 : 0) + (HasGateway ? 1 : 0);

        internal string Label
        {
            get
            {
                if (Level == Connectivity.None) return "Offline";
                if (Level == Connectivity.Hidden) return Unknown;
                if (Level == Connectivity.Local) return Kind + " · Local only";
                if (Level == Connectivity.Constrained) return Kind + " · Limited";
                if (!ReportsLinkSpeed || Speed < 1_000_000 || Speed == long.MaxValue)
                    return Level == Connectivity.Internet ? Kind + " · Online" : Kind;
                string rate = Speed >= 1_000_000_000
                    ? (Speed / 1_000_000_000d).ToString("0.##", CultureInfo.CurrentCulture) + " Gbps"
                    : (Speed / 1_000_000d).ToString("0", CultureInfo.CurrentCulture) + " Mbps";
                return Kind + " · " + rate;
            }
        }
    }

    private static string Network()
    {
        Link? best = null;
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            var level = Connectivity.Unknown;
            bool gateway = false;
            try
            {
                var properties = adapter.GetIPProperties();
                gateway = properties.GatewayAddresses.Count > 0;
                int? index = adapter.Supports(NetworkInterfaceComponent.IPv4)
                    ? properties.GetIPv4Properties()?.Index : properties.GetIPv6Properties()?.Index;
                if (index is > 0 && GetNetworkConnectivityHintForInterface((uint)index, out var hint) == 0)
                    level = hint.Level;
            }
            catch (Exception error) when (error is NetworkInformationException or NotSupportedException or
                EntryPointNotFoundException or UnauthorizedAccessException) { }
            var link = new Link(adapter.NetworkInterfaceType, adapter.Speed, level, gateway);
            if (!best.HasValue || link.Rank > best.Value.Rank ||
                (link.Rank == best.Value.Rank && link.Speed > best.Value.Speed)) best = link;
        }
        return best?.Label ?? "Offline";
    }

    // Windows.Devices.Radios.Radio.GetRadiosAsync, using the SDK's Windows.Devices.Radios.h ABI.
    // Read only Kind and State. No RequestAccessAsync, pairing or radio state changes.
    private static string Bluetooth()
    {
        const string type = "Windows.Devices.Radios.Radio";
        var radioStatics = new Guid("5FB6A12E-67CB-46AE-AAE9-65919F86EFF4");
        var asyncInfo = new Guid("00000036-0000-0000-C000-000000000046");
        nint name = 0, factory = 0, operation = 0, info = 0, radios = 0;
        if (RoInitialize(1) < 0) return Unknown;
        try
        {
            if (WindowsCreateString(type, type.Length, out name) < 0 ||
                RoGetActivationFactory(name, in radioStatics, out factory) < 0 || factory == 0 ||
                Method<GetObject>(factory, 6)(factory, out operation) < 0 || operation == 0 ||
                Marshal.QueryInterface(operation, in asyncInfo, out info) < 0 || info == 0) return Unknown;

            // A short bounded wait on the background worker. Never block a UI thread.
            var status = Method<GetNumber>(info, 7);
            long start = Environment.TickCount64;
            while (true)
            {
                if (status(info, out int state) < 0) return Unknown;
                if (state == 1) break; // AsyncStatus.Completed
                if (state != 0 || Environment.TickCount64 - start >= 400) return Unknown;
                Thread.Sleep(10);
            }
            if (Method<GetObject>(operation, 8)(operation, out radios) < 0 || radios == 0 ||
                Method<GetNumber>(radios, 7)(radios, out int count) < 0 || count is <= 0 or > 64) return Unknown;
            int strongest = 0;
            for (int i = 0; i < count; i++)
            {
                if (Method<GetAt>(radios, 6)(radios, i, out nint radio) < 0 || radio == 0) continue;
                try
                {
                    if (Method<GetNumber>(radio, 11)(radio, out int kind) < 0 || kind != 3 ||
                        Method<GetNumber>(radio, 9)(radio, out int state) < 0) continue;
                    if (state is >= 1 and <= 3 && (strongest == 0 || state < strongest)) strongest = state;
                }
                finally { Marshal.Release(radio); }
            }
            return RadioLabel(strongest);
        }
        finally
        {
            if (radios != 0) Marshal.Release(radios);
            if (info != 0) Marshal.Release(info);
            if (operation != 0) Marshal.Release(operation);
            if (factory != 0) Marshal.Release(factory);
            if (name != 0) WindowsDeleteString(name);
            RoUninitialize();
        }
    }

    internal static string RadioLabel(int state) => state switch
        { 1 => "On", 2 => "Off", 3 => "Disabled", _ => Unknown };

    // IInspectable contributes six leading slots including IUnknown.
    private static T Method<T>(nint instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));
    private delegate int GetObject(nint instance, out nint result);
    private delegate int GetNumber(nint instance, out int result);
    private delegate int GetAt(nint instance, int index, out nint result);

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte Ac, Flags, Percent, Saver;
        public uint SecondsRemaining, SecondsFull;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NetworkHint
    {
        public Connectivity Level;
        public int Cost;
        public byte NearLimit, OverLimit, Roaming;
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct Point(int X, int Y);
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
    }

    [DllImport("iphlpapi.dll")] private static extern uint GetNetworkConnectivityHintForInterface(uint index, out NetworkHint hint);
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(nint root, out nint scheme);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint fallback);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("combase.dll")] private static extern int RoInitialize(int type);
    [DllImport("combase.dll")] private static extern void RoUninitialize();
    [DllImport("combase.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int WindowsCreateString(string source, int length, out nint result);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(nint value);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(nint name, in Guid id, out nint factory);
}
