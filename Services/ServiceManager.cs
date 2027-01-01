using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Daybreak;

// Only the selected service, current access token, no dependent-service cascade.
internal static class ServiceManager
{
    internal sealed record State(string Name,uint Kind,uint Startup,uint Status,uint Controls,uint Pid,string Binary)
    {
        internal bool Supports(string op)=>(Kind&0x30)!=0 && Startup>=2 && (op switch
        {
            "Start"=>Status==1 && Startup!=4,
            "Stop"=>Status==4 && (Controls&1)!=0,
            "Manual"=>Startup!=3,
            "Automatic"=>Startup!=2,
            _=>false
        });
        internal string StartLabel=>Startup switch {2=>"Automatic",3=>"Manual",4=>"Disabled",_=>"System managed"};
    }
    private sealed class Handle:SafeHandleZeroOrMinusOneIsInvalid
    {
        public Handle():base(true){}
        protected override bool ReleaseHandle()=>CloseServiceHandle(handle);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct StatusInfo {public uint Kind,State,Controls,Code,Specific,Checkpoint,Wait,Pid,Flags;}
    [StructLayout(LayoutKind.Sequential)]
    private struct Config {public uint Kind,Start,Error;public nint File;}
    [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern Handle OpenSCManagerW(string? machine,string? database,uint access);
    [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern Handle OpenServiceW(Handle manager,string name,uint access);
    [DllImport("advapi32.dll")] private static extern bool CloseServiceHandle(nint h);
    [DllImport("advapi32.dll",SetLastError=true)] private static extern bool QueryServiceStatusEx(Handle h,int level,out StatusInfo status,int size,out int required);
    [DllImport("advapi32.dll",SetLastError=true,ExactSpelling=true)] private static extern bool QueryServiceConfigW(Handle h,nint config,int size,out int required);
    [DllImport("advapi32.dll",SetLastError=true,ExactSpelling=true)] private static extern bool StartServiceW(Handle h,int count,nint args);
    [DllImport("advapi32.dll",SetLastError=true)] private static extern bool ControlService(Handle h,int op,out StatusInfo status);
    [DllImport("advapi32.dll",SetLastError=true,ExactSpelling=true)] private static extern bool ChangeServiceConfigW(
        Handle h,uint kind,uint start,uint error,nint path,nint group,nint tag,nint dependencies,nint account,nint password,nint display);

    private static Handle Open(string name,uint access)
    {
        using var scm=OpenSCManagerW(null,null,1);
        if(scm.IsInvalid)throw new Win32Exception();
        var service=OpenServiceW(scm,name,access|5);
        if(service.IsInvalid)throw new Win32Exception();
        return service;
    }
    internal static State Inspect(string name){using var h=Open(name,0);return Read(name,h);}
    private static State Read(string name,Handle h)
    {
        if(!QueryServiceStatusEx(h,0,out var status,Marshal.SizeOf<StatusInfo>(),out _))throw new Win32Exception();
        var buffer=Marshal.AllocHGlobal(8192);
        try
        {
            if(!QueryServiceConfigW(h,buffer,8192,out _))throw new Win32Exception();
            var c=Marshal.PtrToStructure<Config>(buffer);
            return new(name,c.Kind,c.Start,status.State,status.Controls,status.Pid,Marshal.PtrToStringUni(c.File)??"");
        }
        finally{Marshal.FreeHGlobal(buffer);}
    }
    internal static State Apply(State expected,string operation)
    {
        if(!expected.Supports(operation))throw new InvalidOperationException("Action unavailable.");
        using var h=Open(expected.Name,operation switch{"Start"=>16u,"Stop"=>32u,_=>2u});
        if(Read(expected.Name,h)!=expected)throw new InvalidOperationException("Service changed. Refresh first.");
        bool ok=operation switch
        {
            "Start"=>StartServiceW(h,0,0),
            "Stop"=>ControlService(h,1,out _),
            _=>ChangeServiceConfigW(h,uint.MaxValue,operation=="Manual"?3u:2u,uint.MaxValue,0,0,0,0,0,0,0)
        };
        if(!ok)throw new Win32Exception();
        return Read(expected.Name,h);
    }
}
