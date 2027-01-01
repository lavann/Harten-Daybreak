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
        var edited=ModeDraft.Move(plan.Cpu!,firmware,1,100);
        expect(edited[9]==edited[10] && !edited.SequenceEqual(plan.Cpu!) && plan.Gpu![9]==25,
            "drag clamps at next duty and leaves the other series intact");
        var tail=ModeDraft.Move(edited,firmware,7,92);
        expect(tail[14]==92 && tail[15]==92 && AsusLaptop.ValidTable(tail,firmware),
            "repeated temperatures share one point");
        expect(ModeDraft.Move(tail,firmware,7,0)[15]==70 && ModeDraft.Move(tail,firmware,1,0)[9]==20,
            "respect firmware reference floors");
        var power=ModeDraft.Power(turbo,true,21);
        expect(power is {Sustained:21,Boost:30} && turbo.Boost==37 && ModeDraft.Power(power,false,17) is {Sustained:17,Boost:17},
            "editing enforces supported pairs and does not mutate imports");
        var changed=ModeDraft.SaveForMode([profile,turbo,custom],custom with {Cpu=tail});
        expect(LaptopModePlan.Candidates(LaptopChoice.Balanced,changed,null)[0].Name=="Coding" &&
            changed.Length==3 && changed[1]==turbo && changed[2].Dock==custom.Dock && changed[2].Charge==custom.Charge,
            "saved draft takes priority only for its mode");
        var again=ModeDraft.SaveForMode(changed,profile);
        expect(again.Count(p=>p.Preferred)==1 && again[0].Preferred,"one preferred draft per mode");
        bool collision=false;
        try{ModeDraft.SaveForMode(again,profile with {Name="Turbo"});}catch(ArgumentException){collision=true;}
        expect(collision,"cannot overwrite a profile belonging to another mode");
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
