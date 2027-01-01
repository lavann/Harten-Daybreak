using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Daybreak;

internal static class LaptopProfileChecks
{
    internal static void Run(string folder,Action<bool,string> expect)
    {
        var root=Directory.CreateDirectory(Path.Join(folder,"notebook")).FullName;
        try
        {
            var data=Encoding.UTF8.GetBytes("""
                {"performance_mode":0,"limit_total_0":24,"limit_slow_0":28,"limit_total_1":41,"limit_slow_1":42,
                 "charge_limit":80,"keyboard_brightness":2,"xmg_light":1,"command":"never-import","auto_apply_0":1,
                 "fan_profile_cpu_0":"1E-28-32-3C-46-50-5A-64-00-14-1E-28-32-3C-46-64",
                 "fan_profile_xgm_0":"1E-28-32-3C-46-50-5A-64-00-14-1E-28-32-3C-46-64","fan_profile_gpu_0":"bad"}
                """);
            var p=LaptopProfiles.Import(data);
            expect(p.Length==2 && p[0] is {CanStagePower:true,ModeName:"Balanced",Charge:80,Keyboard:2,DockLight:true},
                "read only recognised G-Helper values");
            expect(!p[1].CanStagePower && p[1].Sustained==41,"preserve unsupported power values without staging");
            expect(p[0].Gpu==null && p[0].Dock?.Length==16,"do not substitute the dock curve for the laptop GPU");
            byte[] reference=[35,45,55,65,70,75,80,80,12,18,25,45,51,52,70,70];
            var mapped=LaptopPreset.Map(p[0].Cpu,reference);
            expect(mapped!=null && AsusLaptop.ValidTable(mapped,reference) && mapped[8]==12 && mapped[9]==25 &&
                mapped[15]==mapped[14],"interpolate, preserve repeated temperatures and enforce firmware floor");
            expect(LaptopPreset.Map(null,reference)==null && LaptopPreset.Map([1,2],reference)==null,"unreadable tables are not staged");
            LaptopProfiles.Save(root,p);
            string saved=File.ReadAllText(Path.Join(root,LaptopProfiles.FileName));
            expect(!saved.Contains("never-import")&&!saved.Contains("auto_apply")&&
                LaptopProfiles.Load(root)[0].Cpu!.SequenceEqual(p[0].Cpu!),"store only curated settings");
            bool rejected=false;
            try{LaptopProfiles.Save(root,[p[0],p[0]]);}catch(InvalidDataException){rejected=true;}
            expect(rejected && File.ReadAllText(Path.Join(root,LaptopProfiles.FileName))==saved,"duplicates cannot damage profiles");
            var cpu=ModeDraft.WithCurve(p[0],false,reference,reference);
            LaptopProfiles.Save(root,ModeDraft.SaveForMode(p,cpu));
            var reopened=LaptopProfiles.Load(root);
            var chosen=ModeDraft.CurveTarget(reopened,null);
            expect(chosen.Preferred && chosen.LastEditor=="CPU" && chosen.Cpu!.SequenceEqual(reference)
                && chosen.Sustained==24 && chosen.Dock!.SequenceEqual(p[0].Dock!),"saved CPU default survives closing");
            var gpu=ModeDraft.WithCurve(chosen,true,reference,reference) with {LastEditor="GPU"};
            LaptopProfiles.Save(root,ModeDraft.SaveForMode(reopened,gpu));
            var next=LaptopModePlan.Candidates(LaptopChoice.Balanced,LaptopProfiles.Load(root),null).First();
            expect(next.LastEditor=="GPU" && next.Gpu!.SequenceEqual(reference) && next.Cpu!.SequenceEqual(reference)
                && next.Boost==28,"GPU default keeps CPU and power after restart");
            var start=DateTimeOffset.UnixEpoch;
            var log=ThermalJournal.Load(root,start);
            expect(!log.Enabled && !log.Add(start,61,53),"no logging without opt-in");
            log.Set(root,true);
            log.Add(start,65,46);
            log.Add(start.AddSeconds(15),60,55);
            expect(log.Points.Single() is { Cpu:65,Gpu:55 },"independent per-minute peaks");
            for(int i=1;i<=1500;i++)log.Add(start.AddMinutes(i),52,38);
            log.Flush(root);
            var restored=ThermalJournal.Load(root,start.AddMinutes(1500));
            expect(restored.Enabled && restored.Points.Count==1440 && restored.Points[0].Start==61,"bound local history after restart");
            expect(ThermalJournal.Load(root,start.AddDays(3)).Points.Count==0,"expired readings excluded");
            restored.Set(root,false);
            expect(!File.Exists(Path.Join(root,ThermalJournal.FileName)),"opting out clears stored readings");
            expect(LaptopLighting.Reports(false,3) is [[0x5a,0xba,0xc5,0xc4,3]] &&
                LaptopLighting.Reports(true,0) is [[0x5e,0xc5,0],[0x5e,0xbd,0,0]],"fixed light reports only");
            foreach(var pair in new[]{(true,2),(false,-1),(false,4)})
            {
                bool blocked=false;
                try{LaptopLighting.Reports(pair.Item1,pair.Item2);}catch(ArgumentOutOfRangeException){blocked=true;}
                expect(blocked,"reject unsupported brightness");
            }
        }
        finally
        {
            File.Delete(Path.Join(root,LaptopProfiles.FileName));
            File.Delete(Path.Join(root,ThermalJournal.FileName));
            Directory.Delete(root);
        }
    }
}
