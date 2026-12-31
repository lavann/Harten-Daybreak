using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Daybreak;

// WPF arranges the child HWND and owns focus/IME. A disabled, transparent
// hit target lets the single parent handle pointer, touch and accessibility.
internal sealed class StartDisplay(StartSurface owner) : HwndHost
{
    private StartCanvas? _canvas;
    private DispatcherOperation? _frame;
    internal bool Painted => _canvas!=null && IsVisible;
    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        var hwnd=CreateWindowExW(0x08000004,"STATIC","",0x4c000000,0,0,1,1,parent.Handle,0,0,0);
        if(hwnd==0)throw new System.ComponentModel.Win32Exception();
        return new(this,hwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _frame?.Abort();
        _frame=null;
        Release();
        DestroyWindow(hwnd.Handle);
    }
    private void Release(){_canvas?.Dispose();_canvas=null;}
    internal void Refresh()
    {
        if(_frame!=null)return;
        _frame=Dispatcher.InvokeAsync(()=>
        {
            _frame=null;
            if(IsVisible && Handle!=0)Paint(Handle);
        },DispatcherPriority.Loaded);
    }
    protected override IntPtr WndProc(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled)
    {
        switch(msg)
        {
            // HwndHost normally clamps a move to its WPF layout slot. During
            // teardown the root visual or its composition target can be gone
            // before the final native WM_WINDOWPOSCHANGING arrives.
            case 0x46 when Dispatcher.HasShutdownStarted ||
                PresentationSource.FromVisual(this) is not { RootVisual:not null, CompositionTarget:not null }:
                return 0;
            case 0x84: handled=true;return -1; // HTTRANSPARENT
            case 0x21: handled=true;return 3; // MA_NOACTIVATE
            case 0x14: handled=true;return 1;
            case 0x05: Refresh();break;
            case 0x0f:
                handled=true;
                ValidateRect(hwnd,0);
                Paint(hwnd);
                return 0;
        }
        return base.WndProc(hwnd,msg,w,l,ref handled);
    }

    private void Paint(nint hwnd)
    {
        if(!owner.IsVisible || owner.Child!=this || !GetClientRect(hwnd,out var r) || r.Width<1 || r.Height<1)return;
        try
        {
            _canvas??=new StartCanvas(hwnd);
            owner.Draw(_canvas,null,r.Width,r.Height);
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            Release();
            Dispatcher.InvokeAsync(()=>owner.Fallback(this));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { internal int Left,Top,Width,Height; }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    private static extern nint CreateWindowExW(int ex,string cls,string name,uint style,int x,int y,int width,int height,nint parent,nint menu,nint module,nint param);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd,out Bounds rect);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ValidateRect(nint hwnd,nint rect);
}
