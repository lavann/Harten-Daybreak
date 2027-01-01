using System;
using System.Collections.Generic;
using System.Linq;

namespace Daybreak;

internal static class ModePlanChecks
{
    internal static void Run(Action<bool,string> expect)
    {
        byte[] firmware=[45,50,55,60,65,70,75,75,10,20,30,40,50,60,70,70];
        byte[] saved=[40,50,55,60,65,70,75,80,10,25,35,45,50,60,80,90];
        var profile=new LaptopPreset("Balanced",0,28,28,60,3,true,saved,saved,saved);
        var turbo=profile with {Name="Turbo",Mode=1,Sustained=37,Boost=37};
        var custom=profile with {Name="Coding"};
        var basis=new AsusTuning(firmware,firmware,0,0);
        var native=new AsusReading(65,50,3500,3000,true,true,true,true,null){Tuning=basis};
        var report=new LaptopReport(new("ASUS","Sample","GV301QH",true),"90%","Balanced",40,60,15,0,"Driver",true,false,false,[])
            {Native=native,Plugged=true};
        var plan=new LaptopModePlan(LaptopChoice.Balanced,profile,basis,false);
        expect(LaptopModePlan.Candidates(LaptopChoice.Balanced,[turbo,custom,profile],null).First()==profile &&
            LaptopModePlan.Candidates(LaptopChoice.Balanced,[turbo,profile,custom],custom).First()==custom &&
            LaptopModePlan.Candidates(LaptopChoice.Silent,[turbo,custom,profile],turbo).Length==0,"select only matching drafts");
        expect(LaptopModePlan.Selector(LaptopChoice.Silent)==1 && LaptopModePlan.Selector(LaptopChoice.Turbo)==2 &&
            LaptopModePlan.Selector(LaptopChoice.Balanced)==0,"fan reference uses mode-specific selector");
        var ids=new List<uint>();
        var values=new List<int>();
        var curves=new List<byte[]>();
        (LaptopChoice? Accepted,string Message) Try(LaptopModePlan request,int fail=0,bool drift=false,int conflict=0)
        {
            ids.Clear();values.Clear();curves.Clear();
            int reads=0;
            return AsusLaptop.RunMode(request,()=>report,
                ()=>drift && ids.Count>0 ? basis with {Cpu=saved} : basis,()=>++reads==conflict,()=>true,
                (id,value)=>{ids.Add(id);values.Add(value);return ids.Count!=fail;},
                (id,curve)=>{ids.Add(id);curves.Add(curve);return ids.Count!=fail;},default);
        }
        expect(Try(plan).Accepted==LaptopChoice.Balanced && ids is [0x120075,0x110024,0x110025,0x1200A0,0x1200A3]
            && values is [0,28,28] && curves[0].SequenceEqual(plan.Cpu!) && curves[1].SequenceEqual(plan.Gpu!),
            "exact reviewed points and power pair, no charging, lighting or dock writes");
        for(int i=1;i<=5;i++)
        {
            var result=Try(plan,i);
            expect(ids.Count==i && (result.Accepted==null)==(i==1) &&
                (i==1 || result.Message.Contains("Stopped at")),"partial failure stops without replay or false success");
        }
        expect(Try(plan,drift:true).Message.Contains("post-mode") && ids.Count==1,"changed reference after mode blocks overrides");
        expect(Try(plan,conflict:1).Accepted==null && ids.Count==0,"controller guard before first write");
        expect(Try(plan,conflict:4).Message.Contains("Stopped at") && ids.Count==2,"controller guard between writes");
        expect(Try(new(LaptopChoice.Turbo,turbo,basis,false)).Accepted==null && ids.Count==0,"no implicit cap");
        expect(Try(new(LaptopChoice.Turbo,turbo,basis,true)).Accepted==LaptopChoice.Turbo &&
            values is [1,30,30] && turbo.Sustained==37,"explicit cap is temporary");
        expect(Try(new(LaptopChoice.Silent,null,basis,false)).Accepted==LaptopChoice.Silent &&
            ids is [0x120075] && values is [2],"default sends mode alone");
        expect(Try(new(LaptopChoice.Silent,profile,basis,false)).Accepted==null && ids.Count==0,"prevent mismatched profiles");
        expect(Try(new(LaptopChoice.Balanced,profile,basis with {Cpu=null},false)).Accepted==null &&
            ids.Count==0,"do not partially apply unsupported curves");
    }
}
