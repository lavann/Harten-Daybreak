using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Daybreak;

internal sealed record LaptopModel(string Maker, string Name, string Board, bool Portable)
{
    internal bool Asus => Portable && (Maker.Equals("ASUS",StringComparison.OrdinalIgnoreCase) ||
        Maker.StartsWith("ASUSTeK ",StringComparison.OrdinalIgnoreCase) ||
        Maker.Equals("ASUSTeK",StringComparison.OrdinalIgnoreCase));
    internal string Title => Board.Length>0 && Name.EndsWith("_"+Board,StringComparison.OrdinalIgnoreCase)
        ? Name[..^(Board.Length+1)] : Name.Length>0 ? Name : "Windows laptop";
}

internal sealed record LaptopReport(LaptopModel Model,string Charge,string Plan,double? Full,double? Design,
    double? Volts,double? Rate,string? Driver,bool Endpoint,bool Helper,bool Armoury,string[] Sensors)
{
    internal double? Health => Full is >0 && Design is >0 ? 100*Full/Design : null;
    internal bool AsusReady => Model.Asus && Driver!=null && Endpoint;
    internal AsusReading? Native { get; init; }
    internal bool KeyboardLight {get;init;}
    internal bool DockLight {get;init;}
    internal bool Plugged { get; init; }
    internal string Status => !Model.Asus ? "Windows" : AsusReady ? "ASUS interface detected" :
        Driver==null ? "ASUS driver unavailable" : "ASUS interface unavailable";
    internal string? Warning => Model.Asus && Helper && Armoury ?
        "G-Helper and Armoury Crate are both running. Their power and fan settings can overlap." : null;
}

internal static partial class ControlSystem
{
    internal static bool OnMains() => GetSystemPowerStatus(out var status) && status.Ac==1;
    internal static bool HasBattery() => GetSystemPowerStatus(out var p) && p.Flags!=255 && (p.Flags&128)==0;
    internal static (string Charge,string Plan) LaptopPower() =>
        (GetSystemPowerStatus(out var p) ? BatteryLabel(p.Ac,p.Flags,p.Percent) : Unknown, ReadSafely(ActivePlan));
}

// Sensor providers never write hardware settings.
internal interface ILaptopSensors
{
    IEnumerable<string> Read(LaptopModel model,CancellationToken token);
}

internal static class LaptopControl
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    private static extern uint QueryDosDevice(string name,[Out] char[] target,int count);
    [DllImport("user32.dll",EntryPoint="GetSystemMetrics")]
    private static extern int DisplayMetric(int metric);

    private const string Windows = @"root\cimv2", Battery = @"root\wmi";
    private static void Release(object? value)
    {
        if (value!=null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    // Only fixed local WQL queries. Serial numbers and persistent identifiers
    // are never requested. Release COM references before the next sample.
    private static List<string[]> Query(string space,string table,string fields,string filter="")
    {
        var rows=new List<string[]>();
        object? locator=null, service=null, results=null;
        try
        {
            var type=Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if(type==null)return rows;
            locator=Activator.CreateInstance(type);
            service=((dynamic)locator!).ConnectServer(".",space);
            results=((dynamic)service).ExecQuery($"SELECT {fields} FROM {table}{filter}","WQL",0);
            var names=fields.Split(',');
            int count=Math.Min(128,(int)((dynamic)results).Count);
            for(int index=0;index<count;index++)
            {
                object row=((dynamic)results).ItemIndex(index);
                object? properties=null;
                try
                {
                    properties=((dynamic)row).Properties_;
                    var values=new string[names.Length];
                    for(int i=0;i<names.Length;i++)
                    {
                        object property=((dynamic)properties).Item(names[i]);
                        try { values[i]=Convert.ToString((object?)((dynamic)property).Value,CultureInfo.InvariantCulture)??""; }
                        finally { Release(property); }
                    }
                    rows.Add(values);
                }
                finally { Release(properties);Release(row); }
            }
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { rows.Clear(); }
        finally { Release(results); Release(service); Release(locator); }
        return rows;
    }

    private static bool Running(string name,bool unknown=false)
    {
        try
        {
            var list=Process.GetProcessesByName(name);
            foreach(var process in list)process.Dispose();
            return list.Length>0;
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){return unknown;}
    }

    internal static bool ControllerBusy()=>Running("GHelper",true)||Running("ArmouryCrate.Service",true)||
        Running("ArmouryCrate",true)||Running("ArmouryCrateSE",true);

    internal static bool IsDockController(string id) =>
        id.StartsWith(@"USB\VID_0B05&PID_",StringComparison.OrdinalIgnoreCase) &&
        id.Split('\\')[1].Split('&').ElementAtOrDefault(1)?.ToUpperInvariant() is
            "PID_1970" or "PID_1A9A" or "PID_1C28" or "PID_1C29" or "PID_1BC1";

    private static AsusReading? ReadAsus(LaptopModel model)
    {
        var native=AsusLaptop.Sample(model.Board.Equals("GV301QH",StringComparison.OrdinalIgnoreCase));
        var devices=Query(Windows,"Win32_PnPEntity","PNPDeviceID",
            @" WHERE PNPDeviceID LIKE 'USB\\VID_0B05&PID_%' AND ConfigManagerErrorCode=0");
        bool usb=devices.Any(d=>IsDockController(d[0]));
        if(native==null && !usb)return null;
        native??=AsusLaptop.Interpret(_=>null);
        if(!usb)return native;
        var graphics=Query(Windows,"Win32_VideoController","Name,PNPDeviceID"," WHERE ConfigManagerErrorCode=0");
        var adapter=graphics.FirstOrDefault(d=>d[1].StartsWith(
            @"PCI\VEN_10DE&DEV_249C&SUBSYS_217B1043",StringComparison.OrdinalIgnoreCase))?[0];
        var displays=Query(Battery,"WmiMonitorConnectionParams","VideoOutputTechnology"," WHERE Active=TRUE");
        bool internalOnly=PanelOnly(displays.Select(d=>d[0]).ToArray(),DisplayMetric(80),DisplayMetric(0x1000)!=0);
        return native with {Controller=true,Adapter=adapter,PanelOnly=internalOnly,
            AdapterPresent=graphics.Count==0 ? null : adapter!=null,
            OriginalDock=devices.Any(d=>d[0].StartsWith(@"USB\VID_0B05&PID_1970\",StringComparison.OrdinalIgnoreCase))};
    }

    // Require agreement between connected display metadata and this local session.
    internal static bool PanelOnly(string[] outputs,int active,bool remote) =>
        !remote && active==1 && outputs is ["6" or "11" or "13" or "2147483648" or "-2147483648"];

    internal static LaptopModel Identify()
    {
        using var bios=Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        string Get(string key)=>(bios?.GetValue(key) as string)?.Trim()??"";
        var type=Query(Windows,"Win32_ComputerSystem","PCSystemType").FirstOrDefault()?[0];
        return new(Get("SystemManufacturer"),Get("SystemProductName"),Get("BaseBoardProduct"),
            type=="2" || (type is null or "0" && ControlSystem.HasBattery()));
    }

    internal static double? Number(string? raw) =>
        double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out var n) && n>=0 && n<1_000_000 ? n : null;

    internal static bool MatchesDriver(string id,string code) => code=="0" &&
        (id.StartsWith(@"ACPI\ASUS2018\",StringComparison.OrdinalIgnoreCase) ||
         id.StartsWith(@"ACPI\ATK0100\",StringComparison.OrdinalIgnoreCase));

    private sealed class MonitorSensors : ILaptopSensors
    {
        public IEnumerable<string> Read(LaptopModel model,CancellationToken token)
        {
            var feeds=Query("root","__NAMESPACE","Name"," WHERE Name='LibreHardwareMonitor' OR Name='OpenHardwareMonitor'");
            foreach(string name in new[]{"LibreHardwareMonitor","OpenHardwareMonitor"})
            {
                token.ThrowIfCancellationRequested();
                if(!feeds.Any(f=>f[0].Equals(name,StringComparison.OrdinalIgnoreCase)))continue;
                var rows=Query(@"root\"+name,"Sensor","Name,SensorType,Value"," WHERE SensorType='Temperature' OR SensorType='Fan'");
                int count=0;
                foreach(var row in rows.OrderByDescending(r=>r[0].Contains("CPU") || r[0].Contains("GPU")))
                {
                    if(Number(row[2]) is not double value || string.IsNullOrWhiteSpace(row[0]))continue;
                    if(row[1]=="Temperature" && value is >0 and <150)yield return $"{row[0]}   ·   {value:0.#} °C";
                    else if(row[1]=="Fan" && value<30000)yield return $"{row[0]}   ·   {value:N0} RPM";
                    else continue;
                    if(++count==6)break;
                }
                if(count>0)yield break;
            }
        }
    }

    private static readonly ILaptopSensors[] Providers=[new MonitorSensors()];
    internal static LaptopReport Read(LaptopModel model,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var power=ControlSystem.LaptopPower();
        string? driver=null;
        bool endpoint=false;
        if(model.Asus)
        {
            var devices=Query(Windows,"Win32_PnPEntity","Name,PNPDeviceID,ConfigManagerErrorCode",
                " WHERE Name LIKE 'ASUS System Control Interface%' OR Name LIKE 'ATK%ACPI%'");
            driver=devices.FirstOrDefault(d=>MatchesDriver(d[1],d[2]))?[0];
            endpoint=QueryDosDevice("ATKACPI",new char[512],512)>0;
        }
        token.ThrowIfCancellationRequested();
        var status=Query(Battery,"BatteryStatus","InstanceName,Voltage,ChargeRate,DischargeRate");
        var pack=status.Count==1 ? status[0] : null;
        double? Capacity(string table,string field)
        {
            if(pack==null)return null;
            var match=Query(Battery,table,"InstanceName,"+field).FirstOrDefault(r=>r[0]==pack[0]);
            return Number(match?[1]) is >0 and var value ? value/1000 : null;
        }
        var full=Capacity("BatteryFullChargedCapacity","FullChargedCapacity");
        var design=Capacity("BatteryStaticData","DesignedCapacity");
        var input=Number(pack?[2]);
        var output=Number(pack?[3]);
        double? rate=input>0 ? input/1000 : output>0 ? -output/1000 : input==0 && output==0 ? 0 : null;
        var native=model.Asus && driver!=null && endpoint ? ReadAsus(model) : null;
        var sensors=native is { Cpu:not null, Gpu:not null, CpuFan:not null, GpuFan:not null }
            ? Array.Empty<string>() : Providers.SelectMany(p=>p.Read(model,token)).ToArray();
        var result=new LaptopReport(model,power.Charge,power.Plan,full,design,Number(pack?[1])/1000,rate,driver,endpoint,
            model.Asus && Running("GHelper"),model.Asus && (Running("ArmouryCrate.Service") || Running("ArmouryCrate") || Running("ArmouryCrateSE")),sensors)
            {Native=native,Plugged=ControlSystem.OnMains()};
        if(!LaptopLighting.Supported(result,false))return result;
        try
        {
            return result with {KeyboardLight=LaptopLighting.Find(false)!=null,
                DockLight=LaptopLighting.Supported(result,true) && LaptopLighting.Find(true)!=null};
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){return result;}
    }
}
