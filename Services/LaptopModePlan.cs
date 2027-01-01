using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Daybreak;

// The graph and the writer consume the same frozen proposal. The only
// selectable overrides are CPU limits and the two laptop fan channels.
internal sealed record LaptopModePlan(LaptopChoice Choice,LaptopPreset? Profile,AsusTuning Reference,bool Cap)
{
    internal static int Index(LaptopChoice choice)=>choice switch
    {
        LaptopChoice.Balanced=>0,LaptopChoice.Turbo=>1,LaptopChoice.Silent=>2,
        _=>throw new ArgumentOutOfRangeException(nameof(choice))
    };
    // The fan-table query uses a different order from the preset command.
    internal static int Selector(LaptopChoice choice)=>choice switch
    {
        LaptopChoice.Balanced=>0,LaptopChoice.Silent=>1,LaptopChoice.Turbo=>2,
        _=>throw new ArgumentOutOfRangeException(nameof(choice))
    };

    internal static LaptopPreset[] Candidates(LaptopChoice choice,LaptopPreset[] all,LaptopPreset? selected)=>
        all.Where(p=>p.Valid && p.Mode==Index(choice))
            .OrderByDescending(p=>p==selected).ThenByDescending(p=>p.Preferred).ThenByDescending(p=>p.Name==p.ModeName).ToArray();

    internal bool NeedsCap=>Profile is {Sustained:>=15,Boost:>30} p && p.Boost>=p.Sustained;
    internal bool HasPower=>Profile?.Sustained!=null || Profile?.Boost!=null;
    internal int? Watts=>Cap && NeedsCap ? Math.Min(30,Profile!.Sustained!.Value) : Profile?.Sustained;
    internal int? Boost=>Cap && NeedsCap ? 30 : Profile?.Boost;
    internal byte[]? Cpu {get;}=LaptopPreset.Map(Profile?.Cpu,Reference.Cpu);
    internal byte[]? Gpu {get;}=LaptopPreset.Map(Profile?.Gpu,Reference.Gpu);
    internal bool Overrides=>HasPower||Cpu!=null||Gpu!=null;

    internal string? Problem(LaptopReport report,AsusTuning current)
    {
        if(Choice is not (LaptopChoice.Silent or LaptopChoice.Balanced or LaptopChoice.Turbo) ||
            Profile!=null && (!Profile.Valid || Profile.Mode!=Index(Choice)))return "Profile does not match this mode.";
        if(AsusLaptop.Blocked(report,Choice,report.Plugged) is string blocked)return blocked;
        if(Profile==null)return null;
        if(HasPower)
        {
            if(NeedsCap && !Cap)return "Choose the 30 W cap or ASUS defaults.";
            if(Watts is not (>=15 and <=30) || Boost is not (>=15 and <=30) || Boost<Watts)
                return "The saved power pair is incomplete or outside 15–30 W.";
            if(AsusLaptop.CheckRequest(report,new(LaptopOperation.Power,Watts:Watts.Value,Boost:Boost.Value)) is string issue)return issue;
            if(current.Sustained is not (>=0 and <=100) || current.Boost is not (>=0 and <=100) ||
                current.Sustained>Boost && current.Boost>0 && current.Boost<Watts)return "Power readings unavailable or inconsistent.";
        }
        static bool Match(byte[]? saved,byte[]? curve,byte[]? basis,byte[]? live)=>
            saved==null || curve!=null && basis!=null && live!=null && basis.SequenceEqual(live) &&
            AsusLaptop.ValidTable(curve,live) && curve.SequenceEqual(LaptopPreset.Map(saved,live)??[]);
        if(!Match(Profile.Cpu,Cpu,Reference.Cpu,current.Cpu) || !Match(Profile.Gpu,Gpu,Reference.Gpu,current.Gpu))
            return "The fan reference changed or is unavailable. Reopen the review.";
        return null;
    }
}

internal static partial class AsusLaptop
{
    internal static AsusTuning ModeReference(LaptopChoice choice)
    {
        lock(Gate)
        {
            using var h=CreateFileW(@"\\.\ATKACPI",0x80000000,3,0,3,0,0);
            if(h.IsInvalid)return new(null,null,null,null);
            int selector=LaptopModePlan.Selector(choice);
            return new(Table(h,CpuTable,selector:selector),Table(h,GpuTable,selector:selector),
                Decode(Exchange(h,0x53545344,Sustained,0)),Decode(Exchange(h,0x53545344,Boost,0)));
        }
    }

    internal static (LaptopChoice? Accepted,string Message) RunMode(LaptopModePlan plan,Func<LaptopReport> read,
        Func<AsusTuning> reference,Func<bool> busy,Func<bool> mains,Func<uint,int,bool> send,
        Func<uint,byte[],bool> fan,CancellationToken token)
    {
        var done=new List<string>();
        string pending="mode";
        (LaptopChoice?,string) Stop(string why)=>done.Count==0 ? (null,why) :
            (plan.Choice,$"Accepted: {string.Join(", ",done)}. Stopped at {pending}. {why} No rollback.");
        try
        {
            var report=read();
            var current=reference();
            if(plan.Problem(report,current) is {} problem)return Stop(problem);
            bool Ready()=>!token.IsCancellationRequested && !busy() &&
                (!(plan.HasPower||plan.Choice==LaptopChoice.Turbo)||mains());
            if(!Ready())return Stop("Power, session or controller state changed.");
            if(!send(Mode,Command(plan.Choice).Value))return Stop("Mode not confirmed. No overrides sent.");
            done.Add(plan.Choice.ToString());
            if(plan.Overrides)
            {
                pending="post-mode checks";
                if(!Ready())return Stop("Device state changed.");
                current=reference();
                if(plan.Problem(report,current) is {} changed)return Stop(changed);
                // Establish cooling before requesting new power limits.
                foreach(var (id,curve,label) in new[]{(CpuTable,plan.Cpu,"CPU fan"),(GpuTable,plan.Gpu,"GPU fan")})
                {
                    if(curve==null)continue;
                    pending=label;
                    if(!Ready() || !fan(id,curve))return Stop("Change unconfirmed.");
                    done.Add(label);
                }
                if(plan.HasPower)
                {
                    var pair=new[]{(Sustained,plan.Watts!.Value,"sustained"),(Boost,plan.Boost!.Value,"boost")};
                    if(current.Sustained is not >0 || current.Sustained<=plan.Boost)Array.Reverse(pair);
                    foreach(var (id,value,label) in pair)
                    {
                        pending=label;
                        if(!Ready() || !send(id,value))return Stop("Change unconfirmed.");
                        done.Add($"{value} W {label}");
                    }
                }
            }
            return (plan.Choice,$"Firmware accepted {string.Join(", ",done)}.");
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){return Stop("Unable to confirm the request.");}
    }

    internal static (LaptopChoice? Accepted,string Message) ApplyMode(LaptopModePlan plan,CancellationToken token)
    {
        var model=LaptopControl.Identify();
        lock(Gate)
        {
            using var h=CreateFileW(@"\\.\ATKACPI",0xC0000000,3,0,3,0,0);
            if(h.IsInvalid)return (null,"ASUS driver access unavailable.");
            return RunMode(plan,()=>LaptopControl.Read(model,token),()=>ModeReference(plan.Choice),
                LaptopControl.ControllerBusy,ControlSystem.OnMains,
                (id,n)=>Exchange(h,0x53564544,id,n)==1,(id,curve)=>Table(h,id,curve)!=null,token);
        }
    }
}
