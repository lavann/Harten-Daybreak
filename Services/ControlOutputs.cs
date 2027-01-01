using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Daybreak;

internal static partial class ControlDevices
{
    internal sealed record Output(string Label,AudioState State,bool Default);
    [ComImport,Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOutputs
    {
        [PreserveSig]int GetCount(out uint count);
        [PreserveSig]int Item(uint index,out IDevice device);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey{public Guid Id;public uint Index;}
    [StructLayout(LayoutKind.Explicit,Size=24)]
    private struct Value{[FieldOffset(0)]public ushort Type;[FieldOffset(8)]public nint Pointer;}
    [ComImport,Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IProperties
    {
        void Count();void At();
        [PreserveSig]int GetValue(in PropertyKey key,out Value variant);
    }
    [DllImport("ole32.dll")]private static extern int PropVariantClear(ref Value value);
    private static string OutputLabel(IDevice device,ComObjects objects,int number)
    {
        if(device.OpenPropertyStore(0,out var store)==0)
        {
            objects.Hold(store);
            var key=new PropertyKey{Id=new("a45c254e-df1c-4efd-8020-67d146a850e0"),Index=14};
            if(store.GetValue(in key,out var v)==0)
            {
                try{if(v.Type==31 && Marshal.PtrToStringUni(v.Pointer) is {Length:>0} text)return text;}
                finally{PropVariantClear(ref v);}
            }
        }
        return "Output "+number;
    }
    internal static Output[] Outputs(AudioState? expected=null,int? level=null,bool? mute=null)=>Try<Output[]>(AudioGate,()=>
    {
        using var objects=new ComObjects();
        var devices=(IDeviceEnumerator)objects.Hold(new DeviceEnumerator());
        if(devices.EnumAudioEndpoints(0,1,out var collection)!=0)return [];
        objects.Hold(collection);
        if(collection.GetCount(out var count)!=0 || count>256)return [];
        string active=Native.ReadAudio()?.DeviceId??"";
        var result=new List<Output>();
        for(uint i=0;i<count;i++)
        {
            if(collection.Item(i,out var device)!=0)continue;
            objects.Hold(device);
            if(device.GetId(out var id)!=0 || !ValidId(id))continue;
            var iid=typeof(IEndpointVolume).GUID;
            if(device.Activate(in iid,1,0,out var raw)!=0)continue;
            var endpoint=(IEndpointVolume)objects.Hold(raw);
            AudioState? Read()=>endpoint.GetMasterVolumeLevelScalar(out float value)==0 && endpoint.GetMute(out bool muted)==0
                ?AudioReading(id,value,muted):null;
            var state=Read();
            if(state==null)continue;
            if(expected!=null && expected==state && level.HasValue!=mute.HasValue)
            {
                if(level is >=0 and <=100)endpoint.SetMasterVolumeLevelScalar(level.Value/100f,0);
                else if(mute.HasValue)endpoint.SetMute(mute.Value,0);
                state=Read();
                if(state==null)continue;
            }
            result.Add(new(OutputLabel(device,objects,(int)i+1),state,active==id));
        }
        return result.ToArray();
    })??[];

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct PanelHandle
    {
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Description;
    }
    [DllImport("user32.dll")]private static extern nint MonitorFromPoint(System.Drawing.Point point,uint flags);
    [DllImport("dxva2.dll")]private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint h,out uint count);
    [DllImport("dxva2.dll")]private static extern bool GetPhysicalMonitorsFromHMONITOR(nint h,uint count,[Out]PanelHandle[] panels);
    [DllImport("dxva2.dll")]private static extern bool DestroyPhysicalMonitors(uint count,[In]PanelHandle[] panels);
    [DllImport("dxva2.dll")]private static extern bool GetMonitorCapabilities(nint handle,out uint caps,out uint colours);
    [DllImport("dxva2.dll")]private static extern bool GetMonitorBrightness(nint handle,out uint low,out uint current,out uint high);
    [DllImport("dxva2.dll")]private static extern bool SetMonitorBrightness(nint handle,uint value);
    internal sealed record ExternalPanel(nint Monitor,string Label,uint Minimum,uint Current,uint Maximum);
    internal static bool ValidPanel(uint low,uint current,uint high)=>low<high && current>=low && current<=high;
    private static readonly object ExternalGate=new();
    internal static ExternalPanel? ExternalBrightness(int x,int y,ExternalPanel? expected=null,uint? value=null)=>Try<ExternalPanel?>(ExternalGate,()=>{
        nint monitor=MonitorFromPoint(new(x,y),0);
        if(monitor==0 || !GetNumberOfPhysicalMonitorsFromHMONITOR(monitor,out uint count)||count!=1)return null;
        var list=new PanelHandle[1];
        if(!GetPhysicalMonitorsFromHMONITOR(monitor,count,list))return null;
        try
        {
            var h=list[0].Handle;
            if(!GetMonitorCapabilities(h,out var flags,out _) || (flags&2)==0 ||
               !GetMonitorBrightness(h,out var min,out var current,out var max)||!ValidPanel(min,current,max))return null;
            var before=new ExternalPanel(monitor,list[0].Description,min,current,max);
            if(expected==null && value==null)return before;
            if(expected!=before || value is not uint target || !ValidPanel(min,target,max) ||
                !SetMonitorBrightness(h,target) || !GetMonitorBrightness(h,out min,out current,out max) ||
                current!=target || min!=before.Minimum || max!=before.Maximum)return null;
            return before with {Current=current};
        }
        finally{DestroyPhysicalMonitors(count,list);}
    });
}
