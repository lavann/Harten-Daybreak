using System;
using System.Linq;

namespace Daybreak;

// Work on copies. Only a touched channel is converted from imported
// breakpoints to the exact firmware points shown in the review.
internal static class ModeDraft
{
    internal static (int First,int Last,int Min,int Max) Range(byte[] table,byte[] floor,int index)
    {
        if(index is <0 or >7 || !AsusLaptop.ValidTable(table,floor))throw new ArgumentException("Invalid fan point.");
        int first=index,last=index;
        while(first>0 && table[first-1]==table[index])first--;
        while(last<7 && table[last+1]==table[index])last++;
        return (first,last,Math.Max((int)floor[first+8],first==0?0:table[first+7]),last==7?100:table[last+9]);
    }

    internal static byte[] Move(byte[] table,byte[] floor,int index,int duty)
    {
        var range=Range(table,floor,index);
        var result=table.ToArray();
        for(int i=range.First;i<=range.Last;i++)
            result[i+8]=(byte)Math.Clamp(duty,range.Min,range.Max);
        return result;
    }

    internal static LaptopPreset Power(LaptopPreset preset,bool sustained,int value)
    {
        int watts=Math.Clamp(value,15,30);
        int other=Math.Clamp((sustained?preset.Boost:preset.Sustained)??watts,15,30);
        return preset with {Sustained=sustained?watts:Math.Min(other,watts),Boost=sustained?Math.Max(other,watts):watts};
    }

    internal static LaptopPreset CurveTarget(LaptopPreset[] profiles,LaptopPreset? selected)=>
        selected ?? LaptopModePlan.Candidates(LaptopChoice.Balanced,profiles,null).FirstOrDefault()
        ?? new LaptopPreset("Balanced",0,null,null,null,null,null,null,null,null);

    internal static LaptopPreset WithCurve(LaptopPreset target,bool gpu,byte[] curve,byte[] floor)
    {
        if(!AsusLaptop.ValidTable(curve,floor))throw new ArgumentException("Invalid curve.");
        return gpu ? target with {Gpu=curve.ToArray()} : target with {Cpu=curve.ToArray()};
    }

    internal static LaptopPreset[] SaveForMode(LaptopPreset[] profiles,LaptopPreset draft)
    {
        if(!draft.Valid)throw new ArgumentException("Invalid profile.");
        var output=profiles.ToList();
        int index=output.FindIndex(p=>p.Name.Equals(draft.Name,StringComparison.OrdinalIgnoreCase));
        if(index>=0 && output[index].Mode!=draft.Mode)throw new ArgumentException("Name belongs to another mode.");
        if(index<0 && output.Count>=12)throw new ArgumentException("Remove a draft before adding another.");
        for(int i=0;i<output.Count;i++)
            if(output[i].Mode==draft.Mode && output[i].Preferred)output[i]=output[i] with {Preferred=false};
        for(int i=0;i<output.Count;i++)
            if(output[i].LastEditor!=null)output[i]=output[i] with {LastEditor=null};
        var preferred=draft with {Preferred=true,LastEditor=draft.LastEditor??"CPU"};
        if(index<0)output.Add(preferred);
        else output[index]=preferred;
        return output.ToArray();
    }
}
