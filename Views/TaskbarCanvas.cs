using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

// Thin bindings to the Windows SDK ID2D1HwndRenderTarget and IDWriteFactory
// ABIs. One UI thread owns the complete lifetime of a taskbar's device resources.
// Coordinates are physical client pixels (the target is always 96 DPI).
internal sealed unsafe class TaskbarCanvas : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private record struct PixelFormat(uint Format,uint Alpha);
    [StructLayout(LayoutKind.Sequential)] private record struct SizeU(uint Width,uint Height);
    [StructLayout(LayoutKind.Sequential)] private record struct XY(float X,float Y);
    [StructLayout(LayoutKind.Sequential)] private record struct R(float Left,float Top,float Right,float Bottom);
    [StructLayout(LayoutKind.Sequential)] private record struct Round(R Rect,float X,float Y);
    [StructLayout(LayoutKind.Sequential)] private record struct Ink(float Red,float Green,float Blue,float Alpha);
    [StructLayout(LayoutKind.Sequential)] private record struct BitmapInfo(PixelFormat Pixel,float DpiX,float DpiY);
    [StructLayout(LayoutKind.Sequential)] private record struct TargetInfo(uint Type,PixelFormat Pixel,float DpiX,float DpiY,uint Usage,uint Level);
    [StructLayout(LayoutKind.Sequential)] private record struct WindowInfo(nint Window,SizeU Size,uint Options);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("d2d1.dll",ExactSpelling=true)]
    private static extern int D2D1CreateFactory(int kind,in Guid iid,nint options,out nint factory);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("dwrite.dll",ExactSpelling=true)]
    private static extern int DWriteCreateFactory(int kind,in Guid iid,out nint factory);

    private nint _device,_paint,_fonts;
    private readonly Dictionary<(string,int,int),nint> _formats=[];
    private readonly Dictionary<BitmapSource,nint> _icons=new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<BitmapSource> _used=new(ReferenceEqualityComparer.Instance);
    private readonly List<BitmapSource> _retire=[];
    private SizeU _size;
    internal int BitmapCount=>_icons.Count;
    private static nint Slot(nint obj,int index)=> (*(nint**)obj)[index];
    private static void Release(nint obj)
    {
        if(obj!=0)((delegate* unmanaged[Stdcall]<nint,uint>)Slot(obj,2))(obj);
    }
    private static void Verify(int hr)
    {
        if(hr<0)throw new COMException("Windows graphics operation failed.",hr);
    }
    private static R Box(Rect r)=>new((float)r.Left,(float)r.Top,(float)r.Right,(float)r.Bottom);
    private static Ink ConvertInk(Color c,double opacity)=>new(c.R/255f,c.G/255f,c.B/255f,(float)(c.A*opacity/255d));

    internal TaskbarCanvas(nint window,int width,int height)
    {
        nint factory=0;
        try
        {
            Verify(D2D1CreateFactory(0,new Guid("06152247-6F50-465A-9245-118BFD3B6007"),0,out factory));
            Verify(DWriteCreateFactory(0,new Guid("B859EE5A-D838-4B5B-A2E8-1ADC7D93DB48"),out _fonts));
            _size=new((uint)width,(uint)height);
            // Software Direct2D avoids a dedicated 3D device per monitor.
            var spec=new TargetInfo(1,new(87,3),96,96,0,0);
            var surface=new WindowInfo(window,_size,0);
            nint target=0;
            Verify(((delegate* unmanaged[Stdcall]<nint,TargetInfo*,WindowInfo*,nint*,int>)Slot(factory,14))
                (factory,&spec,&surface,&target));
            _device=target;
            Ink initial=new(0,0,0,1);
            nint brush=0;
            Verify(((delegate* unmanaged[Stdcall]<nint,Ink*,nint,nint*,int>)Slot(target,8))(target,&initial,0,&brush));
            _paint=brush;
        }
        catch{Dispose();throw;}
        finally{Release(factory);}
    }

    internal void Begin(int width,int height,Color background)
    {
        SizeU size=new((uint)width,(uint)height);
        if(_size!=size)
        {
            Verify(((delegate* unmanaged[Stdcall]<nint,SizeU*,int>)Slot(_device,58))(_device,&size));
            _size=size;
        }
        _used.Clear();
        ((delegate* unmanaged[Stdcall]<nint,void>)Slot(_device,48))(_device);
        Ink clear=ConvertInk(background,1);
        ((delegate* unmanaged[Stdcall]<nint,Ink*,void>)Slot(_device,47))(_device,&clear);
    }

    internal void End()
    {
        Verify(((delegate* unmanaged[Stdcall]<nint,nint,nint,int>)Slot(_device,49))(_device,0,0));
        if(_used.Count==_icons.Count)return;
        _retire.Clear();
        foreach(var key in _icons.Keys)if(!_used.Contains(key))_retire.Add(key);
        foreach(var key in _retire){Release(_icons[key]);_icons.Remove(key);}
        _retire.Clear();
    }

    private void Set(Color color,double opacity)
    {
        var ink=ConvertInk(color,opacity);
        ((delegate* unmanaged[Stdcall]<nint,Ink*,void>)Slot(_paint,8))(_paint,&ink);
    }

    internal void Fill(Rect rect,Color color,double radius=0,double opacity=1,double stroke=0)
    {
        if(rect.IsEmpty || rect.Width<=0 || rect.Height<=0 || color.A==0 || opacity<=0)return;
        Set(color,opacity);
        Round box=new(Box(rect),(float)radius,(float)radius);
        if(stroke>0)
            ((delegate* unmanaged[Stdcall]<nint,Round*,nint,float,nint,void>)Slot(_device,18))
                (_device,&box,_paint,(float)stroke,0);
        else ((delegate* unmanaged[Stdcall]<nint,Round*,nint,void>)Slot(_device,19))(_device,&box,_paint);
    }

    internal void Line(Point start,Point end,Color color,double width,double opacity)
    {
        Set(color,opacity);
        ((delegate* unmanaged[Stdcall]<nint,XY,XY,nint,float,nint,void>)Slot(_device,15))
            (_device,new((float)start.X,(float)start.Y),new((float)end.X,(float)end.Y),_paint,(float)width,0);
    }
    internal void Push(Rect bounds)
    {
        var rect=Box(bounds);
        ((delegate* unmanaged[Stdcall]<nint,R*,int,void>)Slot(_device,45))(_device,&rect,1);
    }
    internal void Pop()=>((delegate* unmanaged[Stdcall]<nint,void>)Slot(_device,46))(_device);

    private nint Format(string family,int weight,int tenths)
    {
        var key=(family,weight,tenths);
        if(_formats.TryGetValue(key,out var format))return format;
        if(_formats.Count>=32){foreach(var value in _formats.Values)Release(value);_formats.Clear();}
        nint created=0;
        fixed(char* name=family, locale="en-us")
            Verify(((delegate* unmanaged[Stdcall]<nint,char*,nint,int,int,int,float,char*,nint*,int>)Slot(_fonts,15))
                (_fonts,name,0,weight,0,5,tenths/10f,locale,&created));
        _formats.Add(key,created);
        Verify(((delegate* unmanaged[Stdcall]<nint,int,int>)Slot(created,3))(created,2)); // centre
        Verify(((delegate* unmanaged[Stdcall]<nint,int,int>)Slot(created,4))(created,1));
        Verify(((delegate* unmanaged[Stdcall]<nint,int,int>)Slot(created,5))(created,1)); // no wrap
        return created;
    }

    internal void Text(Rect rect,string text,string family,int weight,double size,Color color,double opacity=1)
    {
        if(string.IsNullOrEmpty(text)||rect.Width<=0||rect.Height<=0)return;
        var format=Format(family,weight,(int)Math.Clamp(Math.Round(size*10),20,1600));
        Set(color,opacity);
        var box=Box(rect);
        fixed(char* value=text)
            ((delegate* unmanaged[Stdcall]<nint,char*,uint,nint,R*,nint,int,int,void>)Slot(_device,27))
                (_device,value,(uint)text.Length,format,&box,_paint,2,0);
    }

    internal void Icon(BitmapSource source,Rect rect,double opacity)
    {
        if(!_icons.TryGetValue(source,out var bitmap))
        {
            if(source.PixelWidth is <1 or >1024 || source.PixelHeight is <1 or >1024)return;
            BitmapSource pixels=source;
            if(pixels.Format!=PixelFormats.Pbgra32)
                pixels=new FormatConvertedBitmap(pixels,PixelFormats.Pbgra32,null,0);
            int pitch=pixels.PixelWidth*4;
            var data=System.Buffers.ArrayPool<byte>.Shared.Rent(pitch*pixels.PixelHeight);
            try
            {
                pixels.CopyPixels(data,pitch,0);
                BitmapInfo properties=new(new(87,1),96,96);
                nint created=0;
                fixed(byte* bytes=data)
                    Verify(((delegate* unmanaged[Stdcall]<nint,SizeU,byte*,uint,BitmapInfo*,nint*,int>)Slot(_device,4))
                        (_device,new((uint)pixels.PixelWidth,(uint)pixels.PixelHeight),bytes,(uint)pitch,&properties,&created));
                bitmap=created;
                _icons.Add(source,bitmap);
            }
            finally{System.Buffers.ArrayPool<byte>.Shared.Return(data);}
        }
        _used.Add(source);
        var dest=Box(rect);
        ((delegate* unmanaged[Stdcall]<nint,nint,R*,float,int,nint,void>)Slot(_device,26))
            (_device,bitmap,&dest,(float)opacity,1,0);
    }

    public void Dispose()
    {
        foreach(var ptr in _icons.Values)Release(ptr);
        foreach(var ptr in _formats.Values)Release(ptr);
        _formats.Clear();_icons.Clear();_used.Clear();_retire.Clear();
        Release(_paint);_paint=0;
        Release(_device);_device=0;
        Release(_fonts);_fonts=0;
    }
}
