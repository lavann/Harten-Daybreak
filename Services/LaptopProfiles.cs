using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal sealed record LaptopPreset(string Name,int Mode,int? Sustained,int? Boost,int? Charge,
    int? Keyboard,bool? DockLight,byte[]? Cpu,byte[]? Gpu,byte[]? Dock)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Preferred {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? LastEditor {get;init;}
    internal bool CanStagePower=>Sustained is >=15 and <=30 && Boost is >=15 and <=30 && Sustained<=Boost;
    internal string ModeName=>Mode switch {0=>"Balanced",1=>"Turbo",2=>"Silent",_=>"Unknown"};
    internal bool Valid=>Name is {Length:>0 and <=40} && !Name.Any(char.IsControl) && Mode is >=0 and <=2 &&
        Sustained is null or (>=1 and <=250) && Boost is null or (>=1 and <=250) &&
        Charge is null or (>=40 and <=100) && Keyboard is null or (>=0 and <=3) &&
        new[]{Cpu,Gpu,Dock}.All(v=>v==null||AsusLaptop.ValidTable(v));

    // Preserve the source table; derive a separate draft at the temperatures
    // exposed by this board. Never lower the current reference duty.
    internal static byte[]? Map(byte[]? source,byte[]? reference)
    {
        if(source==null || reference==null || !AsusLaptop.ValidTable(source) || !AsusLaptop.ValidTable(reference))return null;
        var draft=reference.ToArray();
        for(int i=0;i<8;i++)
        {
            int t=reference[i],j=0;
            while(j<7 && t>source[j])j++;
            double speed=source[j+8];
            if(j>0 && t<source[j] && source[j]>source[j-1])
                speed=source[j+7]+(source[j+8]-source[j+7])*(double)(t-source[j-1])/(source[j]-source[j-1]);
            draft[8+i]=(byte)Math.Max(reference[8+i],Math.Ceiling(speed));
        }
        return AsusLaptop.ValidTable(draft,reference)?draft:null;
    }
}

internal static class LaptopProfiles
{
    internal const string FileName="laptop-profiles.json";
    internal static string Source=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"GHelper","config.json");
    internal static byte[] ReadBounded(string path,int limit)
    {
        if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)throw new IOException();
        using var input=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(input.Length>limit)throw new InvalidDataException();
        var bytes=new byte[(int)input.Length];
        input.ReadExactly(bytes);
        return bytes;
    }
    internal static LaptopPreset[] Import(byte[] bytes)
    {
        if(bytes.Length>1024*1024)throw new InvalidDataException();
        using var doc=JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(new byte[]{239,187,191})?3:0),
            new JsonDocumentOptions{MaxDepth=16});
        var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object)throw new InvalidDataException();
        int? Number(string key,int min,int max)=>root.TryGetProperty(key,out var v) && v.ValueKind==JsonValueKind.Number &&
            v.TryGetInt32(out int n) && n>=min && n<=max?n:null;
        byte[]? Curve(string key)
        {
            if(!root.TryGetProperty(key,out var value)||value.ValueKind!=JsonValueKind.String||
                value.GetString() is not {Length:47} s)return null;
            try
            {
                var data=Convert.FromHexString(s.Replace("-",""));
                return AsusLaptop.ValidTable(data)?data:null;
            }
            catch(FormatException){return null;}
        }
        var profiles=new List<LaptopPreset>();
        foreach(int mode in new[]{0,1,2})
        {
            string suffix="_"+mode;
            var cpu=Curve("fan_profile_cpu"+suffix);
            var gpu=Curve("fan_profile_gpu"+suffix);
            var dock=Curve("fan_profile_xgm"+suffix);
            int? watts=Number("limit_total"+suffix,1,250),boost=Number("limit_slow"+suffix,1,250);
            if(watts==null && boost==null && cpu==null && gpu==null && dock==null &&
               Number("performance_mode",0,2)!=mode)continue;
            profiles.Add(new(mode switch {0=>"Balanced",1=>"Turbo",_=>"Silent"},mode,watts,boost,
                Number("charge_limit",40,100),Number("keyboard_brightness",0,3),
                Number("xmg_light",0,1) switch {1=>true,0=>false,_=>null},cpu,gpu,dock));
        }
        return profiles.ToArray();
    }
    internal static LaptopPreset[] Load(string folder)
    {
        string path=Path.Join(folder,FileName);
        if(!File.Exists(path))return [];
        var data=JsonSerializer.Deserialize<LaptopPreset[]>(ReadBounded(path,65536));
        if(data==null || data.Length>12 || data.Any(p=>p==null||!p.Valid) ||
            data.Select(p=>p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=data.Length)throw new InvalidDataException();
        return data;
    }
    internal static void Save(string folder,LaptopPreset[] profiles)
    {
        if(profiles.Length>12 || profiles.Any(p=>!p.Valid) ||
            profiles.Select(p=>p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=profiles.Length)throw new InvalidDataException();
        Atomic(folder,FileName,JsonSerializer.SerializeToUtf8Bytes(profiles));
    }
    internal static void Atomic(string folder,string name,byte[] bytes)
    {
        Directory.CreateDirectory(folder);
        string temp=Path.Join(folder,Path.GetRandomFileName());
        try
        {
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))output.Write(bytes);
            File.Move(temp,Path.Join(folder,name),true);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}

internal sealed class ThermalJournal
{
    internal const string FileName="laptop-thermal.json";
    internal sealed record Minute(long Start,int? Cpu,int? Gpu);
    private readonly List<Minute> _points=[];
    internal IReadOnlyList<Minute> Points=>_points;
    internal bool Enabled {get;private set;}
    internal static ThermalJournal Load(string folder,DateTimeOffset now)
    {
        var j=new ThermalJournal();
        var path=Path.Join(folder,FileName);
        if(!File.Exists(path))return j;
        var data=JsonSerializer.Deserialize<Minute[]>(LaptopProfiles.ReadBounded(path,160000));
        if(data==null||data.Length>1440)throw new InvalidDataException();
        long minute=now.ToUnixTimeSeconds()/60;
        foreach(var row in data)
            if(row!=null && row.Start>minute-1440 && row.Start<=minute &&
                row.Cpu is null or (>=1 and <=125) && row.Gpu is null or (>=1 and <=125) &&
                (j._points.Count==0 || row.Start>j._points[^1].Start))j._points.Add(row);
        j.Enabled=true;
        return j;
    }
    internal void Set(string folder,bool enabled)
    {
        if(!enabled)File.Delete(Path.Join(folder,FileName));
        else LaptopProfiles.Atomic(folder,FileName,"[]"u8.ToArray());
        Enabled=enabled;
        _points.Clear();
    }
    internal bool Add(DateTimeOffset now,int? cpu,int? gpu)
    {
        if(!Enabled || (cpu==null&&gpu==null))return false;
        var minute=now.ToUnixTimeSeconds()/60;
        _points.RemoveAll(p=>p.Start<=minute-1440||p.Start>minute);
        bool changed=_points.Count==0||_points[^1].Start!=minute;
        static int? Peak(int? a,int? b)=>a==null?b:b==null?a:Math.Max(a.Value,b.Value);
        if(changed)_points.Add(new(minute,cpu,gpu));
        else _points[^1]=new(minute,Peak(cpu,_points[^1].Cpu),Peak(gpu,_points[^1].Gpu));
        return changed;
    }
    internal void Flush(string folder)
    {
        if(Enabled)LaptopProfiles.Atomic(folder,FileName,JsonSerializer.SerializeToUtf8Bytes(_points));
    }
}
