using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

// Radio names are retained only as a local identity check, never presented,
// persisted, logged or confused with the network name (SSID).
internal sealed record RadioReading(int Kind, string Device, int State)
{
    internal string Label => ControlSystem.RadioLabel(State);
    internal bool Adjustable => Kind is 1 or 3 && State is 1 or 2 && !string.IsNullOrWhiteSpace(Device);
    internal int Other => State == 1 ? 2 : 1;
}

internal enum RadioChange { Confirmed, Denied, Unverified }

internal static partial class ControlSystem
{
    private static readonly Guid AsyncInfo = new("00000036-0000-0000-C000-000000000046");
    private delegate int SetState(nint instance, int state, out nint operation);

    internal static RadioReading? UniqueRadio(IEnumerable<RadioReading> rows, int kind)
    {
        var found = rows.Where(row => row.Kind == kind).Take(2).ToArray();
        return kind is 1 or 3 && found.Length == 1 ? found[0] : null;
    }

    private static (RadioReading? Wifi, RadioReading? Bluetooth) RadioStatus()
    {
        try
        {
            var rows = WithRadios((values, _) => values.ToArray()) ?? [];
            return (UniqueRadio(rows, 1), UniqueRadio(rows, 3));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return default; }
    }

    // Windows.Devices.Radios.h. A static factory and async ABI are used so
    // the standalone EXE needs neither an SDK runtime nor a Windows package.
    private static nint RadioFactory()
    {
        const string type = "Windows.Devices.Radios.Radio";
        var iid = new Guid("5FB6A12E-67CB-46AE-AAE9-65919F86EFF4");
        if (WindowsCreateString(type, type.Length, out var name) < 0) return 0;
        try { return RoGetActivationFactory(name, in iid, out var factory) >= 0 ? factory : 0; }
        finally { WindowsDeleteString(name); }
    }

    // Poll only on a background worker. IAsyncInfo::Status is slot 7.
    private static bool Completed(nint operation, int timeout)
    {
        if (operation == 0 || Marshal.QueryInterface(operation, in AsyncInfo, out var info) < 0 || info == 0)
            return false;
        try
        {
            var status = Method<GetNumber>(info, 7);
            long start = Environment.TickCount64;
            while (status(info, out int state) >= 0)
            {
                if (state == 1) return true;
                if (state != 0 || Environment.TickCount64 - start >= timeout) break;
                Thread.Sleep(10);
            }
            return false;
        }
        finally { Marshal.Release(info); }
    }

    private static T? WithRadios<T>(Func<List<RadioReading>,List<nint>,T> action)
    {
        nint factory = 0, operation = 0, radios = 0;
        if (RoInitialize(1) < 0) return default;
        var handles = new List<nint>();
        var rows = new List<RadioReading>();
        try
        {
            factory = RadioFactory();
            if (factory == 0 || Method<GetObject>(factory, 6)(factory, out operation) < 0 || !Completed(operation, 800) ||
                Method<GetObject>(operation, 8)(operation, out radios) < 0 || radios == 0 ||
                Method<GetNumber>(radios, 7)(radios, out int count) < 0 || count is <= 0 or > 64) return default;
            for (int i = 0; i < count; i++)
            {
                if (Method<GetAt>(radios, 6)(radios,i,out var radio) < 0 || radio == 0) return default;
                handles.Add(radio);
                if (Method<GetNumber>(radio, 11)(radio, out int kind) < 0 ||
                    Method<GetNumber>(radio, 9)(radio, out int state) < 0) return default;
                string identity = "";
                if (kind is 1 or 3 && Method<GetObject>(radio,10)(radio,out var name) >= 0 && name != 0)
                {
                    try
                    {
                        var address = WindowsGetStringRawBuffer(name,out uint length);
                        if (length is > 0 and <= 1024)
                            identity = Marshal.PtrToStringUni(address, (int)length) ?? "";
                    }
                    finally { WindowsDeleteString(name); }
                }
                rows.Add(new(kind,identity,state));
            }
            return action(rows,handles);
        }
        finally
        {
            foreach (var item in handles) Marshal.Release(item);
            if (radios != 0) Marshal.Release(radios);
            if (operation != 0) Marshal.Release(operation);
            if (factory != 0) Marshal.Release(factory);
            RoUninitialize();
        }
    }

    // Called after explicit confirmation on the window's STA dispatcher.
    // Permission can show a Windows consent dialog. Never block the UI.
    private static async Task<bool> RequestRadioAccess(CancellationToken token)
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA ||
            SynchronizationContext.Current == null || RoInitialize(0) < 0) return false;
        nint factory = 0, operation = 0, info = 0;
        try
        {
            factory = RadioFactory();
            if (factory == 0 || Method<GetObject>(factory, 9)(factory, out operation) < 0 || operation == 0 ||
                Marshal.QueryInterface(operation, in AsyncInfo, out info) < 0 || info == 0) return false;
            var status = Method<GetNumber>(info, 7);
            long start = Environment.TickCount64;
            while (status(info,out var state) >= 0)
            {
                if (state == 1) return Method<GetNumber>(operation,8)(operation,out var access) >= 0 && access == 1;
                if (state != 0 || Environment.TickCount64 - start > 60000) break;
                await Task.Delay(50,token);
            }
            return false;
        }
        finally
        {
            if (info != 0) Marshal.Release(info);
            if (operation != 0) Marshal.Release(operation);
            if (factory != 0) Marshal.Release(factory);
            RoUninitialize();
        }
    }

    internal static bool MayChange(RadioReading target,IEnumerable<RadioReading> rows) =>
        target.Adjustable && target == UniqueRadio(rows,target.Kind);

    internal static async Task<RadioChange> ChangeRadio(RadioReading target,CancellationToken token)
    {
        try
        {
            if (!target.Adjustable || token.IsCancellationRequested || !await RequestRadioAccess(token))
                return RadioChange.Denied;
            return await Task.Run(() => WithRadios<RadioChange?>((rows,handles) =>
            {
                if (!MayChange(target,rows)) return RadioChange.Unverified;
                nint radio = handles[rows.IndexOf(target)], operation = 0;
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (Method<SetState>(radio,6)(radio,target.Other,out operation) < 0 ||
                        !Completed(operation,4000) || Method<GetNumber>(operation,8)(operation,out var result) < 0)
                        return RadioChange.Unverified;
                    if (result != 1) return RadioChange.Denied;
                    // Allowed means accepted, not necessarily changed.
                    for (int i = 0; i < 30; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        if (Method<GetNumber>(radio,9)(radio,out var current) >= 0 && current == target.Other)
                            return RadioChange.Confirmed;
                        Thread.Sleep(100);
                    }
                    return RadioChange.Unverified;
                }
                finally { if (operation != 0) Marshal.Release(operation); }
            }) ?? RadioChange.Unverified, token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return RadioChange.Unverified; }
    }

    [DllImport("combase.dll")]
    private static extern nint WindowsGetStringRawBuffer(nint value,out uint length);
}
