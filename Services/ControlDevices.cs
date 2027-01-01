using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Daybreak;

internal sealed record AudioState(string DeviceId, int Volume, bool Muted);
internal sealed record BrightnessState(string DeviceId, int Brightness)
{
    public IReadOnlyList<int> Levels { get; init; } = [];
}

// Each operation creates and releases its COM objects on the calling worker thread.
// Only explicit setters can write. No device identity is persisted.
internal static partial class ControlDevices
{
    private static readonly object AudioGate = new(), DisplayGate = new();
    private static readonly NativeDevices Native = new();

    internal static AudioState? ReadAudio() => Try(AudioGate, Native.ReadAudio);
    internal static BrightnessState? ReadBrightness() => Try(DisplayGate, Native.ReadBrightness);
    internal static bool SetVolume(string deviceId, int percent) => ChangeAudio(Native, deviceId, percent, null);
    internal static bool SetMute(string deviceId, bool muted) => ChangeAudio(Native, deviceId, null, muted);
    internal static bool SetBrightness(string deviceId, int percent) => ChangeBrightness(Native, deviceId, percent);

    internal interface IDevices
    {
        AudioState? ReadAudio();
        BrightnessState? ReadBrightness();
        bool WriteAudio(string expected, int? volume, bool? muted);
        bool WriteBrightness(string expected, int level);
    }

    internal static bool ChangeAudio(IDevices devices, string deviceId, int? volume, bool? muted) => Try(AudioGate, () =>
    {
        if (!ValidId(deviceId) || volume.HasValue == muted.HasValue || volume is < 0 or > 100) return false;
        bool Current(AudioState? state) => state is { Volume: >= 0 and <= 100 } && state.DeviceId == deviceId;
        bool Matches(AudioState state) => volume.HasValue ? state.Volume == volume : state.Muted == muted;
        var before = devices.ReadAudio();
        if (!Current(before)) return false;
        if (Matches(before!)) return true;
        if (!devices.WriteAudio(deviceId, volume, muted)) return false;
        var after = devices.ReadAudio();
        return Current(after) && Matches(after!);
    });

    internal static bool ChangeBrightness(IDevices devices, string deviceId, int percent) => Try(DisplayGate, () =>
    {
        if (!ValidId(deviceId) || percent is < 0 or > 100) return false;
        if (devices.ReadBrightness() is not { } before || before.DeviceId != deviceId || !ValidLevels(before))
            return false;
        int level = before.Levels.MinBy(value => Math.Abs(value - percent));
        if (level == before.Brightness) return true;
        if (!devices.WriteBrightness(deviceId, level)) return false;
        var after = devices.ReadBrightness();
        return after != null && after.DeviceId == deviceId && after.Brightness == level && ValidLevels(after);
    });

    private static T? Try<T>(object gate, Func<T> operation)
    {
        lock (gate)
        {
            try { return operation(); }
            catch (Exception e) when (e is not OutOfMemoryException) { return default; }
        }
    }

    private static bool ValidId(string id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 1024 && !id.Any(char.IsControl);

    private static bool ValidLevels(BrightnessState state) =>
        state.Levels.Count is >= 2 and <= 101 && state.Levels.All(level => level is >= 0 and <= 100) &&
        state.Levels.Contains(state.Brightness) && state.Levels.Distinct().Count() == state.Levels.Count;

    internal static AudioState? AudioReading(string id, float scalar, bool muted) =>
        ValidId(id) && scalar is >= 0 and <= 1
            ? new AudioState(id, (int)Math.Round(scalar * 100f, MidpointRounding.AwayFromZero), muted) : null;

    // LVDS, embedded DisplayPort, embedded UDI and internal.
    private static bool Embedded(uint technology) => technology is 6 or 11 or 13 or 0x80000000;

    // Only active WMI instances reach this boundary.
    internal static BrightnessState? Panel(IReadOnlyList<(string Id, uint Technology)> connections,
        IReadOnlyList<BrightnessState> readings, IReadOnlyList<string> controllers)
    {
        var panels = connections.Where(c => Embedded(c.Technology)).ToArray();
        if (panels.Length != 1 || !ValidId(panels[0].Id) || connections.Count(c => c.Id == panels[0].Id) != 1 ||
            readings.Count != 1 || controllers.Count != 1 || readings[0].DeviceId != panels[0].Id ||
            controllers[0] != panels[0].Id || !ValidLevels(readings[0])) return null;
        return readings[0] with { Levels = readings[0].Levels.Order().ToArray() };
    }

    private sealed class NativeDevices : IDevices
    {
        public AudioState? ReadAudio() => WithAudio<AudioState?>((id, endpoint) =>
            endpoint.GetMasterVolumeLevelScalar(out float level) == 0 && endpoint.GetMute(out bool muted) == 0
                ? AudioReading(id, level, muted) : null);

        public bool WriteAudio(string expected, int? volume, bool? muted) => WithAudio((id, endpoint) =>
            id == expected && (volume.HasValue
                ? endpoint.SetMasterVolumeLevelScalar(volume.Value / 100f, 0)
                : endpoint.SetMute(muted!.Value, 0)) >= 0);

        private static T? WithAudio<T>(Func<string, IEndpointVolume, T> action)
        {
            using var objects = new ComObjects();
            var devices = (IDeviceEnumerator)objects.Hold(new DeviceEnumerator());
            // eRender, eMultimedia. Bind the volume interface to this exact device, never a capture endpoint.
            if (devices.GetDefaultAudioEndpoint(0, 1, out var device) != 0) return default;
            objects.Hold(device);
            if (device.GetId(out string id) != 0 || !ValidId(id)) return default;
            Guid iid = typeof(IEndpointVolume).GUID;
            if (device.Activate(in iid, 1, 0, out var endpoint) != 0) return default;
            objects.Hold(endpoint);
            return action(id, (IEndpointVolume)endpoint);
        }

        public BrightnessState? ReadBrightness() => WithPanel<BrightnessState?>((state, _, _, _) => state);

        public bool WriteBrightness(string expected, int level) => WithPanel((state, instance, parameters, objects) =>
        {
            if (state.DeviceId != expected || !state.Levels.Contains(level)) return false;
            dynamic panel = instance;
            dynamic schema = parameters;
            dynamic input = objects.Hold(schema.SpawnInstance_());
            input.Timeout = 0;
            input.Brightness = (byte)level;
            dynamic result = objects.Hold(panel.ExecMethod_("WmiSetBrightness", input));
            return (object)result.ReturnValue is 0 or 0u;
        });

        private static T? WithPanel<T>(Func<BrightnessState, object, object, ComObjects, T> action)
        {
            using var objects = new ComObjects();
            var type = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (type == null) return default;
            dynamic locator = objects.Hold(Activator.CreateInstance(type)!);
            dynamic service = objects.Hold(locator.ConnectServer(".", @"root\wmi", "", "", "", "", 128));
            // Queries are fixed local strings. Never build a WMI path from a supplied device ID.
            object[] Query(string query)
            {
                dynamic set = objects.Hold(service.ExecQuery(query, "WQL", 16));
                int count = set.Count;
                if (count is < 0 or > 64) throw new InvalidOperationException();
                var rows = new object[count];
                for (int i = 0; i < count; i++) rows[i] = objects.Hold(set.ItemIndex(i));
                return rows;
            }

            var connections = new List<(string Id, uint Technology)>();
            foreach (dynamic row in Query("SELECT * FROM WmiMonitorConnectionParams WHERE Active = TRUE"))
            {
                // SWbem automation exposes CIM_UINT32 as a signed VARIANT on some systems.
                object value = row.VideoOutputTechnology;
                uint technology = value is int signed ? unchecked((uint)signed) : (uint)value;
                connections.Add(((string)row.InstanceName, technology));
            }
            if (connections.Count(c => Embedded(c.Technology)) != 1) return default;
            var readings = new List<BrightnessState>();
            foreach (dynamic row in Query("SELECT * FROM WmiMonitorBrightness WHERE Active = TRUE"))
            {
                if (row.Level is not byte[] steps || steps.Length != (int)row.Levels) return default;
                readings.Add(new BrightnessState((string)row.InstanceName, (int)row.CurrentBrightness)
                    { Levels = steps.Select(value => (int)value).ToArray() });
            }
            var controllers = Query("SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE");
            var ids = controllers.Select(row => (string)((dynamic)row).InstanceName).ToArray();
            var panel = Panel(connections, readings, ids);
            if (panel == null) return default;
            // Read the method schema on the class, but invoke only on the matched instance.
            dynamic definition = objects.Hold(service.Get("WmiMonitorBrightnessMethods"));
            dynamic methods = objects.Hold(definition.Methods_);
            dynamic method = objects.Hold(methods.Item("WmiSetBrightness"));
            object parameters = objects.Hold(method.InParameters);
            return action(panel, controllers[0], parameters, objects);
        }
    }

    private sealed class ComObjects : IDisposable
    {
        private readonly Stack<object> _objects = new();
        internal object Hold(object instance)
        {
            ArgumentNullException.ThrowIfNull(instance);
            _objects.Push(instance);
            return instance;
        }
        public void Dispose()
        {
            while (_objects.TryPop(out var item))
                if (Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class DeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IOutputs collection);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(in Guid iid, uint context, nint options, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        [PreserveSig] int OpenPropertyStore(uint access, out IProperties store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    // Endpointvolume.h vtable through GetMute. The optional event context pointer is always null.
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(nint callback);
        [PreserveSig] int UnregisterControlChangeNotify(nint callback);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float db, nint context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float value, nint context);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float value);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float db, nint context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float value, nint context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float value);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, nint context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
