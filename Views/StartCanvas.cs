using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

// Start is transient. Keep a single GDI back buffer per visible pane, with
// no graphics device or font collection surviving the menu. Coordinates
// and negative font heights are physical pixels.
internal sealed class StartCanvas(nint window) : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Box { internal int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        internal uint Size;
        internal int Width,Height;
        internal ushort Planes,Bits;
        internal uint Compression,Bytes;
        internal int X,Y;
        internal uint Colors,Important;
    }
    private static int Pixel(double v)=>(int)Math.Round(v);
    private static uint RGB(Color c)=>(uint)(c.R|(c.G<<8)|(c.B<<16));
    private static nint Check(nint h)=>h==0 || h==-1?throw new Win32Exception():h;
    private readonly Dictionary<(string,int,int),nint> _fonts=[];
    private nint _dc,_buffer,_oldBuffer,_initialFont,_icons,_icon,_oldIcon,_pixels;
    private int _width,_height,_iw,_ih;
    internal static long BufferBytes {get;private set;}
    internal static long PeakBytes {get;private set;}
    internal static string Status=>SystemParameters.HighContrast?"Start · high contrast fallback":
        BufferBytes>0?$"Win32 Start · {BufferBytes/1048576d:N2} MiB drawing buffers":
        PeakBytes>0?$"Win32 Start · buffers released · {PeakBytes/1048576d:N2} MiB peak":"Start · no active buffers";
    private static void Account(long pixels)
    {
        BufferBytes+=4*pixels;
        PeakBytes=Math.Max(BufferBytes,PeakBytes);
    }

    internal void Begin(int width,int height,Color background)
    {
        if(width!=_width || height!=_height)
        {
            Dispose();
            var screen=Check(GetDC(window));
            try
            {
                _dc=Check(CreateCompatibleDC(screen));
                _buffer=Check(CreateCompatibleBitmap(screen,width,height));
                _oldBuffer=Check(SelectObject(_dc,_buffer));
                SelectObject(_dc,GetStockObject(8)); // NULL_PEN
                SelectObject(_dc,GetStockObject(18)); // DC_BRUSH
                SetBkMode(_dc,1);
                _width=width;_height=height;
                Account((long)width*height);
            }
            finally{ReleaseDC(window,screen);}
        }
        Fill(new Rect(0,0,width,height),background,0);
    }
    internal void End()
    {
        var screen=Check(GetDC(window));
        try
        {
            if(!BitBlt(screen,0,0,_width,_height,_dc,0,0,0x00CC0020))throw new Win32Exception();
        }
        finally{ReleaseDC(window,screen);}
    }
    internal void Fill(Rect r,Color color,double radius,double stroke=0)
    {
        SetDCBrushColor(_dc,RGB(color));
        int diameter=Pixel(2*radius);
        int x=Pixel(r.Left),y=Pixel(r.Top),right=Pixel(r.Right),bottom=Pixel(r.Bottom);
        if(stroke<=0)
        {
            RoundRect(_dc,x,y,right+1,bottom+1,diameter,diameter);
            return;
        }
        var empty=SelectObject(_dc,GetStockObject(5));
        var pen=Check(CreatePen(0,Math.Max(1,Pixel(stroke)),RGB(color)));
        var previous=SelectObject(_dc,pen);
        RoundRect(_dc,x,y,right,bottom,diameter,diameter);
        SelectObject(_dc,previous);
        SelectObject(_dc,empty);
        DeleteObject(pen);
    }
    internal void Text(Rect r,string text,string family,int weight,double size,Color color,bool leading)
    {
        int pixels=Pixel(size);
        var key=(family,weight,pixels);
        if(!_fonts.TryGetValue(key,out var font))
        {
            font=Check(CreateFontW(-pixels,0,0,0,weight,0,0,0,1,0,0,5,0,family));
            _fonts.Add(key,font);
        }
        var previous=Check(SelectObject(_dc,font));
        if(_initialFont==0)_initialFont=previous;
        SetTextColor(_dc,RGB(color));
        Box box=new(){Left=Pixel(r.Left),Top=Pixel(r.Top),Right=Pixel(r.Right),Bottom=Pixel(r.Bottom)};
        // SINGLELINE, VCENTER, NOPREFIX (literal & in filenames), END_ELLIPSIS.
        DrawTextW(_dc,text,text.Length,ref box,0x8824u|(leading?0u:1u));
    }
    internal void Icon(BitmapSource icon,Rect rect)
    {
        int w=icon.PixelWidth,h=icon.PixelHeight;
        if(w is <1 or >1024 || h is <1 or >1024)return;
        if(_icons==0)_icons=Check(CreateCompatibleDC(_dc));
        if(w>_iw || h>_ih)
        {
            int iw=Math.Max(w,_iw),ih=Math.Max(h,_ih);
            BitmapHeader header=new(){Size=40,Width=iw,Height=-ih,Planes=1,Bits=32};
            var next=Check(CreateDIBSection(_icons,ref header,0,out var pixels,0,0));
            var old=SelectObject(_icons,next);
            if(old==0 || old==-1){DeleteObject(next);throw new Win32Exception();}
            if(_icon==0)_oldIcon=old;else DeleteObject(_icon);
            Account(iw*ih-_iw*_ih);
            _icon=next;_pixels=pixels;_iw=iw;_ih=ih;
        }
        if(icon.Format!=PixelFormats.Pbgra32)icon=new FormatConvertedBitmap(icon,PixelFormats.Pbgra32,null,0);
        GdiFlush();
        icon.CopyPixels(Int32Rect.Empty,_pixels,_iw*_ih*4,_iw*4);
        AlphaBlend(_dc,Pixel(rect.X),Pixel(rect.Y),Pixel(rect.Width),Pixel(rect.Height),_icons,0,0,w,h,0x01ff0000);
    }

    public void Dispose()
    {
        if(_oldIcon!=0)SelectObject(_icons,_oldIcon);
        if(_icon!=0)DeleteObject(_icon);
        if(_icons!=0)DeleteDC(_icons);
        if(_initialFont!=0)SelectObject(_dc,_initialFont);
        if(_oldBuffer!=0)SelectObject(_dc,_oldBuffer);
        if(_buffer!=0)DeleteObject(_buffer);
        if(_dc!=0)DeleteDC(_dc);
        foreach(var f in _fonts.Values)DeleteObject(f);
        _fonts.Clear();
        _icons=_icon=_oldIcon=_pixels=_initialFont=_dc=_buffer=_oldBuffer=0;
        Account(-((long)_width*_height+_iw*_ih));
        _iw=_ih=_width=_height=0;
    }

    [DllImport("user32")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32")] private static extern int ReleaseDC(nint hwnd,nint dc);
    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] private static extern nint CreateCompatibleBitmap(nint dc,int width,int height);
    [DllImport("gdi32")] private static extern nint CreateDIBSection(nint dc,ref BitmapHeader info,uint usage,out nint bits,nint section,uint offset);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32")] private static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32")] private static extern nint GetStockObject(int index);
    [DllImport("gdi32")] private static extern uint SetDCBrushColor(nint dc,uint color);
    [DllImport("gdi32")] private static extern nint CreatePen(int style,int width,uint color);
    [DllImport("gdi32")] private static extern uint SetTextColor(nint dc,uint color);
    [DllImport("gdi32")] private static extern int SetBkMode(nint dc,int mode);
    [DllImport("gdi32")] private static extern bool RoundRect(nint dc,int x,int y,int right,int bottom,int w,int h);
    [DllImport("gdi32")] private static extern bool BitBlt(nint dest,int x,int y,int w,int h,nint source,int sx,int sy,uint flags);
    [DllImport("gdi32")] private static extern bool GdiFlush();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("msimg32.dll",ExactSpelling=true)] private static extern bool AlphaBlend(nint dest,int x,int y,int w,int h,nint source,int sx,int sy,int sw,int sh,uint blend);
    [DllImport("gdi32",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern nint CreateFontW(int height,int width,int angle,int orientation,int weight,uint italic,uint underline,uint strike,uint charset,uint output,uint clip,uint quality,uint pitch,string face);
    [DllImport("user32",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int DrawTextW(nint dc,string text,int count,ref Box bounds,uint flags);
}
