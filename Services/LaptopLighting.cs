using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Daybreak;

// Only the two original Flow X13 USB collections. Inspect descriptors
// without sending a feature report. Never expose a raw HID command.
internal static class LaptopLighting
{
    private const ushort Vendor=0x0b05,Keyboard=0x19b6,Dock=0x1970;
    [StructLayout(LayoutKind.Sequential)]
    private struct Identity {internal uint Size;internal ushort Vid,Pid,Revision;}
    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid id);
    [DllImport("cfgmgr32.dll",ExactSpelling=true)] private static extern uint CM_Get_Device_Interface_List_SizeW(out uint size,ref Guid id,nint name,uint flags);
    [DllImport("cfgmgr32.dll",ExactSpelling=true)] private static extern uint CM_Get_Device_Interface_ListW(ref Guid id,nint name,[Out] byte[] paths,uint size,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,nint security,uint create,uint flags,nint template);
    [DllImport("hid.dll")] private static extern byte HidD_GetAttributes(SafeFileHandle handle,ref Identity id);
    [DllImport("hid.dll")] private static extern byte HidD_GetPreparsedData(SafeFileHandle handle,out nint data);
    [DllImport("hid.dll")] private static extern byte HidD_FreePreparsedData(nint data);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(nint data,[Out] ushort[] caps);
    [DllImport("hid.dll")] private static extern int HidP_InitializeReportForID(int type,byte id,nint data,[Out] byte[] buffer,int size);
    [DllImport("hid.dll")] private static extern byte HidD_SetFeature(SafeFileHandle h,byte[] report,int size);

    internal static byte[][] Reports(bool dock,int level)
    {
        if(dock && level is 0 or 1)
            return [[0x5e,0xc5,(byte)(level*80)],[0x5e,0xbd,0,(byte)level]];
        if(!dock && level is >=0 and <=3)return [[0x5a,0xba,0xc5,0xc4,(byte)level]];
        throw new ArgumentOutOfRangeException(nameof(level));
    }

    private static IEnumerable<string> Paths(bool dock)
    {
        HidD_GetHidGuid(out var guid);
        if(CM_Get_Device_Interface_List_SizeW(out uint n,ref guid,0,0)!=0 || n is <2 or >1048576)yield break;
        // The W API counts UTF-16 code units. Allocate bytes explicitly.
        var chars=new byte[checked(n*2)];
        if(CM_Get_Device_Interface_ListW(ref guid,0,chars,n,0)!=0)yield break;
        string prefix=dock?@"\\?\hid#vid_0b05&pid_1970":@"\\?\hid#vid_0b05&pid_19b6";
        foreach(var path in System.Text.Encoding.Unicode.GetString(chars).Split('\0',StringSplitOptions.RemoveEmptyEntries))
            if(path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))yield return path;
    }
    private static int Size(SafeFileHandle handle,bool dock)
    {
        var id=new Identity{Size=(uint)Marshal.SizeOf<Identity>()};
        if(handle.IsInvalid || HidD_GetAttributes(handle,ref id)==0 || id.Vid!=Vendor || id.Pid!=(dock?Dock:Keyboard) ||
            HidD_GetPreparsedData(handle,out nint data)==0)return 0;
        try
        {
            var caps=new ushort[32];
            if(HidP_GetCaps(data,caps)!=0x110000 || caps[4] is <5 or >4096 || (dock && caps[4]<300))return 0;
            return HidP_InitializeReportForID(2,dock?(byte)0x5e:(byte)0x5a,data,new byte[caps[4]],caps[4])==0x110000 ? caps[4] : 0;
        }
        finally{HidD_FreePreparsedData(data);}
    }
    internal static string? Find(bool dock)
    {
        string? result=null;
        foreach(var path in Paths(dock))
        {
            using var h=CreateFileW(path,0,3,0,3,0,0);
            if(Size(h,dock)==0)continue;
            if(result!=null)return null;
            result=path;
        }
        return result;
    }

    internal static bool Supported(LaptopReport data,bool dock)=>data.AsusReady &&
        data.Model.Board.Equals("GV301QH",StringComparison.OrdinalIgnoreCase) &&
        (!dock || data.Native is {OriginalDock:true,Controller:true,DockConnected:true});
    internal static string Apply(bool dock,int level,CancellationToken token)
    {
        var reports=Reports(dock,level);
        var data=LaptopControl.Read(LaptopControl.Identify(),token);
        if(!Supported(data,dock)||data.Helper||data.Armoury)return "Hardware or controller status changed. Refresh first.";
        string? path=Find(dock);
        if(path==null)return "Compatible lighting controller unavailable.";
        using var h=CreateFileW(path,0xC0000000,3,0,3,0,0);
        int size=Size(h,dock);
        if(size==0||LaptopControl.ControllerBusy())return "No change made. Check hardware and active controllers.";
        token.ThrowIfCancellationRequested();
        foreach(var command in reports)
        {
            var report=new byte[size];
            command.CopyTo(report,0);
            if(HidD_SetFeature(h,report,size)==0)return "Lighting update incomplete. Check the device.";
        }
        return "Lighting request sent. Check the device for the result.";
    }
}
