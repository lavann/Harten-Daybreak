using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Daybreak;

internal static class TuningChecks
{
    internal static void Run(Action<bool,string> expect)
    {
        byte[] table=[35,45,55,65,70,75,80,80,10,25,30,45,55,65,80,80];
        var tuning=new AsusTuning(table,table,25,30);
        var native=new AsusReading(55,44,3000,2500,true,true,true,true,80)
            {Controller=true,OriginalDock=true,PanelOnly=true,AdapterPresent=true,Tuning=tuning};
        var model=new LaptopModel("ASUS","Sample laptop","GV301QH",true);
        var sample=new LaptopReport(model,"90%","Balanced",50,60,15,0,"ASUS",true,false,false,[])
            {Native=native,Plugged=true};
        var off=new LaptopRequest(LaptopOperation.Deactivate);
        expect(LaptopControl.PanelOnly(["11"],1,false) && !LaptopControl.PanelOnly(["5"],1,false)
            && !LaptopControl.PanelOnly(["11"],2,false) && !LaptopControl.PanelOnly(["11","5"],1,false)
            && !LaptopControl.PanelOnly(["11"],1,true) && !LaptopControl.PanelOnly([],1,false),
            "require a single verified local internal display");
        var on=new LaptopRequest(LaptopOperation.Activate);
        var inactive=sample with {Native=native with {DockActive=false,AdapterPresent=false}};
        var writes=new List<(uint,int)>();
        var curves=new List<uint>();
        int polls=0;
        string Sim(LaptopReport before,LaptopRequest request,LaptopReport? after=null,int fail=0,bool busy=false)
        {
            writes.Clear();curves.Clear();polls=0;
            return AsusLaptop.Execute(request,()=>polls==0?before:after??before,()=>busy,
                (device,value)=>{writes.Add((device,value));return writes.Count!=fail;},
                (device,values)=>{curves.Add(device);return fail==0;},()=>polls++,default);
        }
        foreach(var report in new[]{sample with {Helper=true},sample with {Armoury=true},sample with {Plugged=false},
            sample with {Native=native with {PanelOnly=false}},sample with {Native=native with {AdapterPresent=null}},
            sample with {Native=native with {OriginalDock=false}},sample with {Native=native with {DockConnected=false}},
            sample with {Model=model with {Board="other"}},sample with {Native=native with {AdapterPresent=false}}})
        {
            Sim(report,off,inactive);
            expect(writes.Count==0 && curves.Count==0 && polls==0,"block uncertain or unsafe dock changes");
        }
        expect(Sim(sample,off,inactive).Contains("white") && writes is [(0x90019,0)] && polls==2,
            "deactivation requires two matching observations and physical white light");
        expect(Sim(inactive,on,sample).Contains("active") && writes is [(0x90019,1)] && polls==2,
            "activation waits for Windows adapter and firmware");
        expect(Sim(sample,off).Contains("unverified") && writes.Count==1 && polls==15,"never repeat timed-out dock write");
        expect(Sim(sample,off,inactive,1).Contains("not confirmed") && polls==0,"rejected write stops");
        Sim(sample,off,busy:true);
        expect(writes.Count==0,"newly running controller blocks writes");
        var power=new LaptopRequest(LaptopOperation.Power,Watts:20,Boost:25);
        Sim(sample,power);
        expect(writes is [(0x1200A0,25),(0x1200A3,20)],"two reviewed limits only");
        Sim(sample,power with {Boost=22});
        expect(writes is [(0x1200A3,20),(0x1200A0,22)],"reduce sustained before lowering boost below prior sustained");
        foreach(var bad in new[]{power with {Watts=14},power with {Boost=31},power with {Watts=28}})
        {
            Sim(sample,bad);
            expect(writes.Count==0,"reject invalid power pair");
        }
        expect(Sim(sample,power,fail:1).Contains("skipped") && writes.Count==1,"first failure skips second request");
        expect(Sim(sample,power,fail:2).Contains("Only the first") && writes.Count==2,"partial power acknowledgement is explicit");
        var draft=table.ToArray();draft[8]=15;
        var cpu=new LaptopRequest(LaptopOperation.CpuCurve,table,draft);
        Sim(sample,cpu);
        expect(curves is [0x110024] && writes.Count==0,"CPU curve only");
        Sim(sample,cpu with {Operation=LaptopOperation.GpuCurve});
        expect(curves is [0x110025] && writes.Count==0,"GPU curve only");
        foreach(var pair in new[]{(8,9),(0,32),(15,82),(9,99),(14,101)})
        {
            var bad=draft.ToArray();bad[pair.Item1]=(byte)pair.Item2;
            Sim(sample,cpu with {Curve=bad});
            expect(curves.Count==0 && writes.Count==0,"reject reduced, altered, duplicate or decreasing curve points");
        }
        Sim(sample,cpu with {Baseline=draft});
        expect(curves.Count==0,"reject reference drift");
        var history=new ThermalHistory();
        var start=DateTimeOffset.UnixEpoch;
        for(int i=0;i<600;i++)history.Add(start.AddSeconds(10*i),i%90,40);
        expect(history.Samples.Count==181 && history.Samples[0].Time==start.AddSeconds(4190),"30 minutes bounded history");
        history.Add(start,null,null);
        expect(history.Samples.Count==0,"clock rollback drops stale history");
    }
}
