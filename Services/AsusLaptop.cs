using Microsoft.Win32.SafeHandles;
using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Daybreak;

internal enum LaptopChoice { Silent, Balanced, Turbo, Charge60, Charge80, Charge100 }

// Session-only acknowledgements for hardware that cannot report the setting.
// These are never saved, replayed, or inferred from a profile or power plan.
internal sealed class LaptopSelections
{
    internal LaptopChoice? Mode {get;private set;}
    internal int? Charge {get;private set;}

    internal void Record(LaptopChoice? accepted)
    {
        if(accepted is LaptopChoice.Silent or LaptopChoice.Balanced or LaptopChoice.Turbo)Mode=accepted;
        else if(accepted is LaptopChoice.Charge60 or LaptopChoice.Charge80 or LaptopChoice.Charge100)
            Charge=AsusLaptop.Command(accepted.Value).Value;
    }
    internal bool Selected(LaptopChoice choice,int? reportedCharge) => choice switch
    {
        LaptopChoice.Silent or LaptopChoice.Balanced or LaptopChoice.Turbo => Mode==choice,
        LaptopChoice.Charge60 or LaptopChoice.Charge80 or LaptopChoice.Charge100 =>
            (reportedCharge??Charge)==AsusLaptop.Command(choice).Value,
        _=>false
    };
}

internal sealed record AsusReading(int? Cpu, int? Gpu, int? CpuFan, int? GpuFan,
    bool? DockConnected, bool? DockActive, bool ModeSupported, bool ChargeSupported, int? Limit)
{
    internal bool Controller { get; init; }
    internal bool OriginalDock { get; init; }
    internal bool PanelOnly { get; init; }
    internal bool? AdapterPresent { get; init; }
    internal AsusTuning? Tuning { get; init; }
    internal string? Adapter { get; init; }
    internal bool ShowDock => Controller || DockConnected.HasValue || DockActive.HasValue;
    internal string DockState => (DockConnected,DockActive) switch
    {
        (true,true) => "Connected · Active",
        (true,false) => "Connected · Inactive",
        (true,null) => "Connected · Activity unknown",
        (false,true) => "Conflicting signals",
        (false,_) when Controller => "Check connection",
        (false,_) => "Disconnected",
        _ => "Status unavailable"
    };
    internal string DockAdvice => DockActive==true || DockConnected==true || Controller
        ? "Deactivate before unplugging. Wait for the connector light to turn white."
        : "Refresh after connecting the dock.";
}

// Fixed ASUS ATKACPI methods and device identifiers. There is deliberately
// no control for changing the graphics route, uploading curves or raw values.
internal static partial class AsusLaptop
{
    private const uint Mode=0x120075, Charge=0x120057;
    private static readonly object Gate=new();
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern SafeFileHandle CreateFileW(string name,uint access,uint share,nint security,
        uint creation,uint flags,nint template);
    [DllImport("kernel32.dll", SetLastError=true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle,uint code,byte[] request,int size,
        [Out] byte[] response,int capacity,out int returned,nint overlapped);

    private static int? Exchange(SafeFileHandle h,uint method,uint device,int value)
    {
        var input=new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(input,method);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(4),8);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(8),device);
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(12),value);
        var output=new byte[16];
        return DeviceIoControl(h,0x22240C,input,16,output,16,out int count,0) && count>=4
            ? BinaryPrimitives.ReadInt32LittleEndian(output) : null;
    }

    internal static int? Decode(int? raw) =>
        raw is >=0 and int n && (n&0x10000)!=0 && n<0x100000 ? n&0xffff : null;

    internal static AsusReading Interpret(Func<uint,int?> read)
    {
        int? Temperature(uint id) => read(id) is >0 and <=125 and int t ? t : null;
        int? Speed(uint id) => read(id) is >=0 and <=120 and int rpm ? rpm*100 : null;
        bool? Flag(uint id) => read(id) switch {0=>false,1=>true,_=>null};
        var charge=read(Charge);
        return new(Temperature(0x120094), Temperature(0x120097),Speed(0x110013),Speed(0x110014),
            Flag(0x90018),Flag(0x90019),read(Mode) is >=0 and <=4,
            charge is 0 or (>=40 and <=100),charge is >=40 and <=100 ? charge : null);
    }

    internal static AsusReading? Sample(bool tuning=false)
    {
        lock(Gate)
        {
            using var h=CreateFileW(@"\\.\ATKACPI",0x80000000,3,0,3,0,0);
            if(h.IsInvalid)return null;
            var value=Interpret(id=>Decode(Exchange(h,0x53545344,id,0)));
            return tuning ? value with { Tuning=ReadTuning(h) } : value;
        }
    }

    internal static string? Blocked(LaptopReport report,LaptopChoice choice,bool plugged)
    {
        if(!Enum.IsDefined(choice) || !report.AsusReady || report.Native is not { } native ||
            !report.Model.Board.Equals("GV301QH",StringComparison.OrdinalIgnoreCase))
            return "Direct controls are unavailable for this hardware.";
        if(report.Helper || report.Armoury)
            return "Monitoring only. G-Helper or Armoury Crate is running. Refresh once both have exited.";
        if(choice==LaptopChoice.Turbo && !plugged)return "Turbo requires AC power.";
        bool mode=choice is LaptopChoice.Silent or LaptopChoice.Balanced or LaptopChoice.Turbo;
        if(mode ? !native.ModeSupported : !native.ChargeSupported)return "The firmware did not report this capability.";
        return null;
    }

    internal static (uint Device,int Value) Command(LaptopChoice choice) => choice switch
    {
        LaptopChoice.Silent => (Mode,2), LaptopChoice.Balanced => (Mode,0), LaptopChoice.Turbo => (Mode,1),
        LaptopChoice.Charge60 => (Charge,60), LaptopChoice.Charge80 => (Charge,80), LaptopChoice.Charge100 => (Charge,100),
        _ => throw new ArgumentOutOfRangeException(nameof(choice))
    };

    internal static (LaptopChoice? Accepted,string Message) Apply(LaptopChoice choice,System.Threading.CancellationToken token)
    {
        var model=LaptopControl.Identify();
        var current=LaptopControl.Read(model,token);
        lock(Gate)
        {
            if(Blocked(current,choice,ControlSystem.OnMains()) is string reason)return (null,reason);
            if(LaptopControl.ControllerBusy())return (null,"Another controller is active or could not be checked.");
            var (device,value)=Command(choice);
            using var h=CreateFileW(@"\\.\ATKACPI",0xC0000000,3,0,3,0,0);
            if(h.IsInvalid)return (null,"ASUS driver access unavailable.");
            token.ThrowIfCancellationRequested();
            if(Exchange(h,0x53564544,device,value)!=1)return (null,"Firmware did not confirm the change. Check the laptop before retrying.");
            return (choice,device==Charge
                ? $"Firmware accepted the {value}% charge limit. It may reset after restart."
                : $"Firmware accepted {choice} mode. Windows power plan unchanged.");
        }
    }
}
