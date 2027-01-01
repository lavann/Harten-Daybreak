using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Daybreak;

internal sealed record AsusTuning(byte[]? Cpu, byte[]? Gpu, int? Sustained, int? Boost);
internal enum LaptopOperation { Activate, Deactivate, CpuCurve, GpuCurve, Power }
internal sealed record LaptopRequest(LaptopOperation Operation,byte[]? Baseline=null,byte[]? Curve=null,int Watts=0,int Boost=0)
{
    internal bool Dock => Operation is LaptopOperation.Activate or LaptopOperation.Deactivate;
}

internal sealed class ThermalHistory
{
    internal sealed record Point(DateTimeOffset Time,int? Cpu,int? Gpu);
    internal readonly List<Point> Samples=[];
    internal void Add(DateTimeOffset now, int? cpu,int? gpu)
    {
        if(Samples.Count>0 && Samples[^1].Time>now)Samples.Clear();
        Samples.RemoveAll(p=>now-p.Time>TimeSpan.FromMinutes(30));
        if(cpu==null && gpu==null)return;
        if(Samples.Count>0 && now-Samples[^1].Time<TimeSpan.FromSeconds(5))Samples.RemoveAt(Samples.Count-1);
        Samples.Add(new(now,cpu,gpu));
        if(Samples.Count>360)Samples.RemoveAt(0);
    }
}

internal static partial class AsusLaptop
{
    private const uint CpuTable=0x110024, GpuTable=0x110025, Sustained=0x1200A3, Boost=0x1200A0, Route=0x90019;

    // Firmware returns eight breakpoints followed by eight duty values.
    // Preserve its breakpoints (some firmware repeats the final point).
    internal static bool ValidTable(byte[]? values,byte[]? baseline=null)
    {
        if(values is not {Length:16} || (baseline!=null && !ValidTable(baseline)))return false;
        for(int i=0;i<8;i++)
        {
            if(values[i] is <10 or >100 || values[i+8]>100)return false;
            if(i>0 && (values[i]<values[i-1] || values[i+8]<values[i+7] ||
                values[i]==values[i-1] && values[i+8]!=values[i+7]))return false;
            if(baseline!=null && (values[i]!=baseline[i] || values[i+8]<baseline[i+8]))return false;
        }
        return values[7]>values[0] && values[15]>0;
    }

    private static byte[]? Table(SafeFileHandle h,uint id,byte[]? values=null,int selector=0)
    {
        var input=new byte[values==null ? 16 : 28];
        BinaryPrimitives.WriteUInt32LittleEndian(input,values==null ? 0x53545344u : 0x53564544u);
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(4),input.Length-8);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(8),id);
        if(values==null)BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(12),selector);
        else values.CopyTo(input,12);
        var output=new byte[16];
        if(!DeviceIoControl(h,0x22240C,input,input.Length,output,output.Length,out int count,0))return null;
        if(values==null)return count==16 && ValidTable(output) ? output : null;
        return count>=4 && BinaryPrimitives.ReadInt32LittleEndian(output)==1 ? output : null;
    }

    private static AsusTuning ReadTuning(SafeFileHandle h)=>new(Table(h,CpuTable),Table(h,GpuTable),
        Decode(Exchange(h,0x53545344,Sustained,0)),Decode(Exchange(h,0x53545344,Boost,0)));

    internal static string? CheckRequest(LaptopReport report,LaptopRequest request)
    {
        if(!report.AsusReady || !report.Model.Board.Equals("GV301QH",StringComparison.OrdinalIgnoreCase) ||
            report.Native is not {} n)return "Requires a supported Flow X13 and ASUS interface.";
        if(request.Dock)
        {
            if(!n.Controller || !n.OriginalDock || n.DockConnected!=true || n.DockActive==null)
                return "Connect and lock a supported XG Mobile first.";
            if(!n.PanelOnly)return "Switch to the built-in display only, then refresh.";
            if(!report.Plugged)return "Connect AC power before switching.";
            bool active=request.Operation==LaptopOperation.Deactivate;
            if(n.DockActive!=active || n.AdapterPresent!=active)
                return "Dock and Windows graphics status must agree. Refresh before switching.";
        }
        else if(request.Operation==LaptopOperation.Power)
        {
            if(!report.Plugged)return "AC power required.";
            if(n.Tuning?.Sustained is not (>=0 and <=100) || n.Tuning.Boost is not (>=0 and <=100))
                return "Power limits unavailable.";
            if(request.Watts is <15 or >30 || request.Boost<request.Watts || request.Boost>30)
                return "Choose 15–30 W. Boost must be at least the sustained limit.";
        }
        else if(request.Operation is LaptopOperation.CpuCurve or LaptopOperation.GpuCurve)
        {
            var original=request.Operation==LaptopOperation.CpuCurve ? n.Tuning?.Cpu : n.Tuning?.Gpu;
            if(original==null || request.Baseline==null || !original.SequenceEqual(request.Baseline))
                return "Fan table changed or unavailable. Reload the curve.";
            if(!ValidTable(request.Curve,original))return "Keep speeds at or above the reference and increasing with temperature.";
        }
        else return "Unsupported action.";
        if(report.Helper || report.Armoury)return "Monitoring only while G-Helper or Armoury Crate is running.";
        return null;
    }

    internal static bool TransitionConfirmed(AsusReading? r,bool active) =>
        r is {OriginalDock:true,Controller:true,DockConnected:true,PanelOnly:true} &&
        r.DockActive==active && r.AdapterPresent==active;

    internal static string Execute(LaptopRequest request,Func<LaptopReport> read,Func<bool> busy,
        Func<uint,int,bool> write,Func<uint,byte[],bool> curve,Action wait,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var report=read();
        if(CheckRequest(report,request) is string issue)return issue;
        token.ThrowIfCancellationRequested();
        if(busy())return "Another controller is running. No change made.";
        if(request.Dock)
        {
            bool activate=request.Operation==LaptopOperation.Activate;
            if(!write(Route,activate?1:0))return "Switch not confirmed. Keep the dock connected.";
            int stable=0;
            for(int i=0;i<15;i++)
            {
                token.ThrowIfCancellationRequested();
                wait();
                var current=read();
                if(!current.AsusReady || current.Helper || current.Armoury || current.Native?.DockConnected!=true)break;
                stable=TransitionConfirmed(current.Native,activate) ? stable+1 : 0;
                if(stable>=2)return activate ? "XG Mobile active. Windows detected the adapter." :
                    "Windows and firmware report inactive. Only unlock and unplug after the connector light turns white.";
            }
            return "Transition unverified. Keep the dock connected and check Windows and ASUS status.";
        }
        if(request.Operation==LaptopOperation.Power)
        {
            // Never retry a failed write or pretend an unknown prior limit can be rolled back.
            var old=report.Native!.Tuning!;
            if(old.Sustained>request.Boost && old.Boost>0 && old.Boost<request.Watts)
                return "Inconsistent power readings. Refresh before applying.";
            bool lowerFirst=old.Sustained>request.Boost;
            if(!write(lowerFirst?Sustained:Boost,lowerFirst?request.Watts:request.Boost))
                return "First limit unconfirmed. Second limit skipped.";
            if(token.IsCancellationRequested || busy() || !write(lowerFirst?Boost:Sustained,lowerFirst?request.Boost:request.Watts))
                return "Only the first limit was acknowledged. Review both limits before continuing.";
            return $"Firmware accepted {request.Watts} W sustained and {request.Boost} W boost. Actual limits may differ.";
        }
        return curve(request.Operation==LaptopOperation.CpuCurve?CpuTable:GpuTable,request.Curve!)
            ? "Firmware accepted the curve. Check temperatures and fan speed." : "Curve not confirmed. Check fan speed.";
    }

    internal static string ApplyAdvanced(LaptopRequest request,CancellationToken token)
    {
        var model=LaptopControl.Identify();
        lock(Gate)
        {
            using var h=CreateFileW(@"\\.\ATKACPI",0xC0000000,3,0,3,0,0);
            if(h.IsInvalid)return "ASUS driver access unavailable.";
            return Execute(request,()=>LaptopControl.Read(model,token),LaptopControl.ControllerBusy,
                (id,value)=>Exchange(h,0x53564544,id,value)==1,
                (id,bytes)=>Table(h,id,bytes)!=null,()=>token.WaitHandle.WaitOne(1500),token);
        }
    }
}
