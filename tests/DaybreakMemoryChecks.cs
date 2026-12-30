using System;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class DaybreakMemoryChecks
{
    internal static void Run(string folder,Action<bool,string> expect)
    {
        var desktop=MemoryFootprint.Valid(300,90,250,375)!.Value;
        var helper=MemoryFootprint.Valid(50,8,20,64)!.Value;
        expect(desktop.Shareable==210 && MemoryFootprint.Valid(20,21,22,24)?.Private==null &&
            MemoryFootprint.Valid(ulong.MaxValue,0,1,2)==null,"private memory must never include shared pages");
        MemoryReading Row(long at,long bytes,int id=42)=>new(at,"Guard",id,desktop,helper,
            100,bytes,140,10,[1,2,3,4,5],[0,0,0],1);
        var initial=Row(0,900);
        expect(initial.Private==98 && initial.Commit==270 &&
            (initial with{Recovery=null}).Private==null &&
            (initial with{Helper=null,Recovery=null}).Private==90,"unavailable supervisor measurement and absent supervisor differ");
        var history=new MemoryHistory();
        history.Add(initial);
        history.Add(Row(2000,1400) with{Desktop=desktop with{Private=126}});
        expect(history.Change==36 && history.Peak==134 && history.Rate==250,"private delta, sampled peak and rate");
        for(int n=2;n<200;n++) history.Add(Row(n*2000L,n*1000L));
        expect(history.Count==60 && history[0].At==280000 && history.First==initial && history.Peak==134,
            "bounded display retains the baseline and peak");
        history.Add(Row(400000,201000,90));
        expect(history.Count==1 && history.Change==0 && history.Rate==null,"new owner resets comparison");
        history.Reset();
        expect(history.Count==0 && history.First==null && history.Peak==null,"reset drops old readings");
        var live=DaybreakMemory.Read();
        expect(live.Desktop is {Resident:>0,Commit:>0} && live.Heap>0 && live.Generations.Length==5 &&
            live.Collections.Length==3,"read own process and managed heap without forcing collection");
        byte[] fake=Enumerable.Range(1,65).Select(i=>(byte)i).ToArray();
        using var input=new MemoryStream(fake);
        string? path;
        using(var first=TaskbarGuardNative.OpenVerified(folder,input))
            path=first?.Name;
        expect(path!=null,"stage verified recovery helper in isolated test directory");
        fake[0]=192;
        File.WriteAllBytes(path!,fake);
        fake[0]=1;
        input.Position=0;
        using var mismatch=TaskbarGuardNative.OpenVerified(folder,input);
        expect(mismatch==null,"never run altered cached helper");
        File.Delete(path!);
        Directory.Delete(Path.GetDirectoryName(path!)!);
        Directory.Delete(Path.Combine(folder,"native"));
    }
}
