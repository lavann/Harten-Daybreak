using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Daybreak;

internal sealed record ServiceRow(string Name,string Display,int State,int Pid)
{
    internal string Status=>State switch {1=>"Stopped",2=>"Starting",3=>"Stopping",4=>"Running",
        5=>"Resuming",6=>"Pausing",7=>"Paused",_=>"Unknown"};
}
internal sealed record SystemAction(string Title,string Group,string Target);
internal sealed record SystemRow(string Name,string Detail,long Bytes=0)
{
    internal ServiceRow[] Services {get;init;}=[];
    internal ProcessMonitor.Reading? Process {get;init;}
    public override string ToString()=>Name+"    "+Detail;
}
internal static class SystemTools
{
    internal static readonly SystemAction[] Actions=[
        new("Windows Update","Settings","ms-settings:windowsupdate"),
        new("Windows Security","Settings","ms-settings:windowsdefender"),
        new("Default apps","Settings","ms-settings:defaultapps"),
        new("Installed apps","Settings","ms-settings:appsfeatures"),
        new("Startup apps","Settings","ms-settings:startupapps"),
        new("Storage","Settings","ms-settings:storagesense"),
        new("Night light","Display","ms-settings:nightlight"),
        new("Display and scale","Display","ms-settings:display"),
        new("Sound output","Audio","ms-settings:sound"),
        new("Volume mixer","Audio","ms-settings:apps-volume"),
        new("Wi-Fi","Network","ms-settings:network-wifi"),
        new("Join a network","Network","ms-availablenetworks:"),
        new("Manage saved networks","Network","ms-settings:network-wifisettings"),
        new("Advanced sound devices","Audio","ms-settings:sound-devices"),
        new("Project to a display","Display","ms-settings:project"),
        new("Bluetooth","Network","ms-settings:bluetooth"),
        new("VPN","Network","ms-settings:network-vpn"),
        new("Mobile hotspot","Network","ms-settings:network-mobilehotspot"),
        new("Proxy","Network","ms-settings:network-proxy"),
        new("Keyboard accessibility","Accessibility","ms-settings:easeofaccess-keyboard"),
        new("Text size","Accessibility","ms-settings:easeofaccess-display"),
        new("Language and region","Accessibility","ms-settings:regionlanguage"),
        new("Notification settings","Settings","ms-settings:notifications"),
        new("Power and battery","Settings","ms-settings:powersleep"),
        new("Sign-in options","Account","ms-settings:signinoptions"),
        new("Device Manager","Windows","devmgmt.msc"),
        new("Services console","Windows","services.msc"),
        new("Disk Management","Windows","diskmgmt.msc"),
        new("Event Viewer","Windows","eventvwr.msc"),
        new("Task Scheduler","Windows","taskschd.msc"),
        new("Performance Monitor","Windows","perfmon.msc"),
        new("Resource Monitor","Windows","resmon.exe"),
        new("System Information","Windows","msinfo32.exe"),
        new("Windows Task Manager","Windows","Taskmgr.exe"),
        new("Control Panel","Windows","control.exe"),
        new("Take a screenshot","Capture","snip"),
        new("Screen recording","Capture","record"),
        new("Clipboard history","Windows","clipboard"),
        new("Lock PC","Session","lock"),new("Sign out","Session","logoff"),
        new("Restart","Session","restart"),new("Shut down","Session","shutdown")
    ];
    internal static bool Matches(string title,string detail,string query)=>
        query.Split(' ',StringSplitOptions.RemoveEmptyEntries).All(q=>title.Contains(q,StringComparison.CurrentCultureIgnoreCase)
            || detail.Contains(q,StringComparison.CurrentCultureIgnoreCase));
    internal static ProcessStartInfo? Program(string target)
    {
        if(!Actions.Any(a=>a.Target==target))return null;
        string dir=Environment.SystemDirectory;
        if(target.StartsWith("ms-settings:",StringComparison.Ordinal) || target=="ms-availablenetworks:")return new(target){UseShellExecute=true};
        if(target.EndsWith(".msc",StringComparison.Ordinal))
            return new(Path.Join(dir,"mmc.exe")){UseShellExecute=true,ArgumentList={Path.Join(dir,target)}};
        if(target.EndsWith(".exe",StringComparison.Ordinal))return new(Path.Join(dir,target)){UseShellExecute=true};
        if(target is "restart" or "shutdown" or "logoff")
        {
            var p=new ProcessStartInfo(Path.Join(dir,"shutdown.exe")){UseShellExecute=false,CreateNoWindow=true};
            p.ArgumentList.Add(target=="restart"?"/r":target=="logoff"?"/l":"/s");
            if(target!="logoff"){p.ArgumentList.Add("/t");p.ArgumentList.Add("0");}
            return p;
        }
        return null;
    }
    internal static SystemRow[] Inventory(bool services)
    {
        var hosts=services?new List<ServiceRow>():null;
        if(hosts!=null && ResourceProbe.Services(hosts)==null)throw new IOException("Service information unavailable.");
        var readings=ProcessMonitor.ReadProcesses(false,false).ToArray();
        if(hosts==null)return ProcessRows(readings);
        var memory=readings.Where(r=>r.WorkingSet!=null).ToDictionary(r=>r.Id,r=>(r.Name,r.WorkingSet!.Value));
        return GroupHosts(hosts,memory);
    }
    internal static SystemRow[] ProcessRows(ProcessMonitor.Reading[] readings)
    {
        var byId=readings.ToDictionary(row=>row.Id);
        return readings.OrderByDescending(row=>row.WorkingSet).Select(row=>{
            string parent=row.Id!=row.Parent && byId.TryGetValue(row.Parent,out var p) && p.Started<=row.Started
                ? $" · Parent {p.Name} ({p.Id})" : "";
            string ram=row.WorkingSet is long bytes?$"{bytes/1048576d:N1} MiB":"Unavailable";
            return new SystemRow(row.Name,$"{ram} · PID {row.Id} · {row.Threads} threads{parent}",row.WorkingSet??0){Process=row};
        }).ToArray();
    }
    internal static SystemRow[] GroupHosts(IEnumerable<ServiceRow> rows,IReadOnlyDictionary<int,(string Name,long Bytes)> memory)
    {
        var list=new List<SystemRow>();
        foreach(var group in rows.GroupBy(r=>r.Pid))
        {
            string Label(ServiceRow r)=>$"{r.Display} ({r.Name}) · {r.Status}";
            if(group.Key<=0)
            {
                list.AddRange(group.Select(r=>new SystemRow(r.Display,r.Name+" · "+r.Status){Services=[r]}));
                continue;
            }
            string name=memory.TryGetValue(group.Key,out var host)?$"{host.Name} · {host.Bytes/1048576d:N1} MiB":"Memory unavailable";
            list.Add(new($"{name} · PID {group.Key}",string.Join("   /   ",group.Select(Label)),host.Bytes){Services=group.ToArray()});
        }
        return list.OrderByDescending(r=>r.Bytes).ThenBy(r=>r.Name).ToArray();
    }
    [DllImport("user32.dll")]internal static extern bool LockWorkStation();
}
