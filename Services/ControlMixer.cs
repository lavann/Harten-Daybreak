using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace Daybreak;

// A process may own several independent sessions. Only the default output's
// session instance is a suitable target. Neither a label nor a PID is enough.
internal sealed record MixerTrack(string Device, string Instance, uint Process, string Label, int Level, bool Muted)
{
    internal bool Matches(MixerTrack other) =>
        Device == other.Device && Instance == other.Instance && Process == other.Process;
}

internal static partial class ControlDevices
{
    internal static MixerTrack[]? Mixer() => Try(AudioGate, () => EnumerateMixer(null, null, null));

    internal static bool ChangeTrack(MixerTrack track, int? level, bool? muted) => Try(AudioGate, () =>
        ChangeTrack(track, level, muted, () => EnumerateMixer(null, null, null),
            () => EnumerateMixer(track, level, muted) != null));

    internal static bool ChangeTrack(MixerTrack track, int? level, bool? muted, Func<MixerTrack[]?> read, Func<bool> write)
    {
        if (!ValidId(track.Device) || string.IsNullOrWhiteSpace(track.Instance) || track.Instance.Length > 4096 ||
            level.HasValue == muted.HasValue || level is < 0 or > 100 || track.Level is < 0 or > 100) return false;
        MixerTrack? Current()
        {
            var found = read()?.Where(track.Matches).Take(2).ToArray();
            return found is [{ Level: >= 0 and <= 100 } item] ? item : null;
        }
        bool Matches(MixerTrack item) => level.HasValue ? item.Level == level : item.Muted == muted;
        var now = Current();
        if (now == null) return false;
        if (Matches(now)) return true;
        if (level.HasValue ? now.Level != track.Level : now.Muted != track.Muted) return false;
        return write() && Current() is { } updated && Matches(updated);
    }

    private static MixerTrack[]? EnumerateMixer(MixerTrack? target, int? level, bool? muted)
    {
        using var objects = new ComObjects();
        var devices = (IDeviceEnumerator)objects.Hold(new DeviceEnumerator());
        if (devices.GetDefaultAudioEndpoint(0, 1, out var device) != 0) return null;
        objects.Hold(device);
        if (device.GetId(out var id) != 0 || !ValidId(id) || target != null && target.Device != id) return null;
        Guid iid = typeof(ISessionManager).GUID;
        if (device.Activate(in iid, 1, 0, out var obj) != 0) return null;
        var manager = (ISessionManager)objects.Hold(obj);
        if (manager.GetSessionEnumerator(out var list) != 0) return null;
        objects.Hold(list);
        if (list.GetCount(out int count) != 0 || count is < 0 or > 256) return null;
        var result = new List<MixerTrack>(count);
        for (int i = 0; i < count; i++)
        {
            if (list.GetSession(i, out var session) != 0) continue;
            objects.Hold(session);
            if (session is not ISession control || session is not ISimpleVolume volume ||
                control.GetState(out int state) != 0 || state is not (0 or 1) ||
                control.GetSessionInstanceIdentifier(out string instance) != 0 ||
                string.IsNullOrWhiteSpace(instance) || instance.Length > 4096 ||
                control.GetProcessId(out uint pid) < 0 || volume.GetMasterVolume(out float scalar) != 0 ||
                volume.GetMute(out bool silent) != 0 || AudioReading(id, scalar, silent) is not { } reading) continue;
            var row = new MixerTrack(id, instance, pid, "", reading.Volume, silent);
            if (target == null)
            {
                result.Add(row with { Label = control.IsSystemSoundsSession() == 0 ? "System sounds" : ProcessLabel(pid) });
                continue;
            }
            if (!target.Matches(row)) continue;
            if (level.HasValue ? target.Level != row.Level : target.Muted != row.Muted) return null;
            int hr = level.HasValue ? volume.SetMasterVolume(level.Value / 100f, 0) : volume.SetMute(muted!.Value, 0);
            return hr < 0 ? null : [row];
        }
        return target == null ? result.OrderBy(x => x.Label, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Process).ToArray() : null;
    }

    private static string ProcessLabel(uint id)
    {
        try
        {
            using var app = Process.GetProcessById(checked((int)id));
            return app.ProcessName;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return "Application"; }
    }

    // audiopolicy.h and audioclient.h, preserving inherited IUnknown slots.
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionManager
    {
        [PreserveSig] int GetAudioSessionControl(nint id, uint flags, out nint result);
        [PreserveSig] int GetSimpleAudioVolume(nint id, uint flags, out nint result);
        [PreserveSig] int GetSessionEnumerator(out ISessionList result);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionList
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISession
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out nint name);
        [PreserveSig] int SetDisplayName(nint name, nint context);
        [PreserveSig] int GetIconPath(out nint name);
        [PreserveSig] int SetIconPath(nint name, nint context);
        [PreserveSig] int GetGroupingParam(out Guid value);
        [PreserveSig] int SetGroupingParam(in Guid value, nint context);
        [PreserveSig] int RegisterAudioSessionNotification(nint listener);
        [PreserveSig] int UnregisterAudioSessionNotification(nint listener);
        [PreserveSig] int GetSessionIdentifier(out nint id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleVolume
    {
        [PreserveSig] int SetMasterVolume(float value, nint context);
        [PreserveSig] int GetMasterVolume(out float value);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, nint context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
