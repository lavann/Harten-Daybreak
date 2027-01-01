using System;

namespace Daybreak;

internal static class LaptopChecks
{
    internal static void Run(Action<bool,string> expect)
    {
        var model=new LaptopModel("ASUSTeK COMPUTER INC.","ROG Flow X13 GV301QH_GV301QH","GV301QH",true);
        var report=new LaptopReport(model,"80%","Balanced",45,60,15.4,-8,null,false,false,false,[]);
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
