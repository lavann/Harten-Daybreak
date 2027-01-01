using System;

namespace Daybreak;

internal static class LaptopChecks
{
    internal static void Run(Action<bool,string> expect)
    {
        var model=new LaptopModel("ASUSTeK COMPUTER INC.","ROG Flow X13 GV301QH_GV301QH","GV301QH",true);
        var choices=new LaptopSelections();
        expect(choices.Mode==null && choices.Charge==null && choices.Selected(LaptopChoice.Charge60,60),
            "only a reported limit is selected at startup");
        choices.Record(LaptopChoice.Turbo);
        choices.Record(LaptopChoice.Charge80);
        choices.Record(null);
        expect(choices.Selected(LaptopChoice.Turbo,null) && choices.Selected(LaptopChoice.Charge80,null),
            "independent confirmed choices survive unavailable readings and failed commands");
        choices.Record(LaptopChoice.Balanced);
        expect(!choices.Selected(LaptopChoice.Turbo,null) && choices.Selected(LaptopChoice.Balanced,null) &&
            choices.Selected(LaptopChoice.Charge80,null),"changing modes preserves the charge selection");
        expect(!choices.Selected(LaptopChoice.Charge80,100) && choices.Selected(LaptopChoice.Charge100,100) &&
            !choices.Selected(LaptopChoice.Charge60,70),"reported charge overrides the session choice including nonstandard limits");
        var report=new LaptopReport(model,"80%","Balanced",45,60,15.4,-8,null,false,false,false,[]);
        expect(AsusLaptop.Decode(0x10034)==52 && AsusLaptop.Decode(0x90000)==0 &&
            AsusLaptop.Decode(-1)==null && AsusLaptop.Decode(0)==null &&
            AsusLaptop.Decode(0x800000)==null,"reject malformed ASUS replies");
        var native=AsusLaptop.Interpret(id=>id switch {
            0x120094=>68,0x120097=>45,0x110013=>46,0x110014=>0,
            0x90018 or 0x90019=>1,0x120075=>3,0x120057=>0,_=>throw new Exception("Unknown read")
        });
        expect(native is {Cpu:68,Gpu:45,CpuFan:4600,GpuFan:0,ModeSupported:true,ChargeSupported:true,Limit:null},
            "ASUS readings use RPM and unknown limits never display as zero");
        expect(native.DockState=="Connected · Active" && (native with {DockActive=false}).DockState=="Connected · Inactive"
            && (native with {DockConnected=false,DockActive=false}).DockState=="Disconnected" &&
            (native with {DockConnected=false}).DockState=="Conflicting signals","independent XG presence and routing status");
        expect(!AsusLaptop.Interpret(_=>null).ShowDock && AsusLaptop.Interpret(_=>65535) is
            {Cpu:null,Gpu:null,CpuFan:null,GpuFan:null,ModeSupported:false,ChargeSupported:false},"no fictitious telemetry");
        expect(LaptopControl.IsDockController(@"USB\VID_0B05&PID_1970\sample") &&
            !LaptopControl.IsDockController(@"USB\VID_0B05&PID_19701\sample") &&
            !LaptopControl.IsDockController(@"USB\VID_0B05&PID_19B6\sample"),"exclude keyboards and partial PID matches");
        var ready=report with {Driver="ASUS Control",Endpoint=true,Native=native};
        foreach(var choice in Enum.GetValues<LaptopChoice>())
        {
            expect(AsusLaptop.Blocked(ready,choice,true)==null &&
                AsusLaptop.Blocked(ready with {Helper=true},choice,true)!=null &&
                AsusLaptop.Blocked(ready with {Armoury=true},choice,true)!=null &&
                AsusLaptop.Blocked(ready with {Model=model with {Board="Unverified"}},choice,true)!=null &&
                AsusLaptop.Blocked(report,choice,true)!=null,"require supported board and exclusive control for "+choice);
            expect(AsusLaptop.Command(choice) is (0x120075,0 or 1 or 2) or (0x120057,60 or 80 or 100),
                "no arbitrary firmware commands for "+choice);
        }
        expect(AsusLaptop.Blocked(ready,LaptopChoice.Turbo,false)!=null &&
            AsusLaptop.Blocked(ready,(LaptopChoice)123,true)!=null,"reject Turbo on battery and unknown actions");
        expect(model.Asus && model.Title=="ROG Flow X13 GV301QH","recognise ASUS laptop and trim repeated board suffix");
        expect(!(model with { Portable=false }).Asus && !(model with {Maker="Other"}).Asus,
            "desktop or borrowed model name cannot enable ASUS features");
        expect(!report.AsusReady && !(report with {Endpoint=true}).AsusReady &&
            !(report with {Driver="ASUS Control"}).AsusReady &&
            (report with {Driver="ASUS Control",Endpoint=true}).AsusReady,"check driver and interface separately");
        expect(report.Health==75 && (report with {Design=0}).Health==null &&
            (report with {Full=null}).Health==null,"battery capacity estimate requires both valid readings");
        expect(report.Warning==null && (report with {Helper=true}).Warning==null &&
            (report with {Helper=true,Armoury=true}).Warning!=null,"warn only when both vendor controllers are detected");
        expect(LaptopControl.MatchesDriver(@"ACPI\ASUS2018\1","0") &&
            !LaptopControl.MatchesDriver(@"ACPI\ASUS2018\1","22") &&
            !LaptopControl.MatchesDriver(@"PCI\ASUS2018\1","0"),"reject disabled or unrelated driver");
        expect(LaptopControl.Number("4294967295")==null && LaptopControl.Number("NaN")==null &&
            LaptopControl.Number("-1")==null && LaptopControl.Number("13.75")==13.75,"reject unknown sensor values");
    }
}
