using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Daybreak;

// The native HWND owns the pixels. Existing keyboard focus, automation peers,
// popups and pointer gestures share the original command anchors. A disabled
// child plus HTTRANSPARENT routes input to that same thread's parent HWND.
internal sealed class NativeTaskbar
{
    private const int ShowNoActivate=0x10, ShowWindow=0x40;
    private static readonly Dictionary<Window,NativeTaskbar> Bars=[];
    private static bool _enabled=Environment.GetEnvironmentVariable("DAYBREAK_TASKBAR")!="wpf";
    private readonly Window _host;
    private readonly FrameworkElement _root;
    private readonly TaskbarPainter _painter;
    private readonly Subclass _callback;
    private readonly MenuItem _choice;
    private readonly ContextMenu _menu;
    private nint _child;
    private TaskbarCanvas? _canvas;
    private bool _closed,_failed,_painting,_dragging,_shown;
    private DispatcherOperation? _refresh;
    private object? _over;
    internal int Frames{get;private set;}
    internal int Rebuilds{get;private set;}
    internal int DrawnButtons=>_painter.Buttons;
    internal int TextRuns=>_painter.TextRuns;
    internal int Bitmaps=>_canvas?.BitmapCount??0;
    internal nint Handle=>_child;
    internal bool Active=>_shown && _canvas!=null && _child!=0;
    internal static NativeTaskbar? Find(Window? window)=>window==null?null:Bars.GetValueOrDefault(window);
    internal static void Changed(Window? window)=>Find(window)?.Request();
    internal static void ChangedAll()
    {
        foreach(var bar in Bars.Values)bar.Request();
    }
    internal static async System.Threading.Tasks.Task VerifyAsync(Window? host)
    {
        if(!ShellTrial.Hosted || Find(host) is not {} bar)
            throw new InvalidOperationException("Missing test taskbar.");
        async System.Threading.Tasks.Task Painted()
        {
            for(int i=0;i<20;i++)
            {
                if(bar.Active && bar.DrawnButtons>=3 && bar.TextRuns>0 && bar.Bitmaps>0)return;
                await System.Threading.Tasks.Task.Delay(30);
            }
            throw new InvalidOperationException($"Native bar paint failed. Active {bar.Active}, buttons {bar.DrawnButtons}, text {bar.TextRuns}, images {bar.Bitmaps}.");
        }
        await Painted();
        int targets=bar.Rebuilds;
        bar.Discard();
        bar.Request();
        await Painted();
        if(bar.Rebuilds<=targets)throw new InvalidOperationException("Taskbar did not recreate the device.");
        UseNative(false);
        if(bar.Active||bar._root.Opacity!=1||bar.Bitmaps!=0)
            throw new InvalidOperationException("Taskbar fallback did not release its resources.");
        UseNative(true);
        await Painted();
    }
    internal static string Status
    {
        get
        {
            if(Bars.Count==0)return "No taskbar in this window session";
            int shown=0,failed=0,icons=0;
            foreach(var bar in Bars.Values)
            {
                if(bar.Active)shown++;
                if(bar._failed)failed++;
                icons+=bar.Bitmaps;
            }
            if(!_enabled || SystemParameters.HighContrast)return "WPF taskbar";
            if(failed>0)return $"Direct2D · {shown} active · {failed} on WPF fallback";
            return shown==0?"Direct2D taskbar · buffers released":$"Direct2D · {shown} active · {icons} cached icons";
        }
    }
    internal static void Attach(Window host,FrameworkElement controls,ContextMenu menu)
    {
        if(Bars.ContainsKey(host))return;
        Bars.Add(host,new NativeTaskbar(host,controls,menu));
    }
    private NativeTaskbar(Window host,FrameworkElement controls,ContextMenu menu)
    {
        _host=host;_root=controls;_menu=menu;
        _painter=new(host,controls);_callback=Message;
        _choice=new MenuItem{Header="Use Direct2D taskbars",IsCheckable=true,
            ToolTip=host is DesktopTaskbar?"Save the renderer for all Daybreak taskbars.":"Switch all taskbars for this shell session."};
        _choice.Click+=Toggle;
        menu.Items.Add(_choice);
        menu.Opened+=MenuOpened;
        host.Closed+=Close;
        host.ContentRendered+=Rendered;
        host.SizeChanged+=Resize;
        host.DpiChanged+=Dpi;
        controls.SizeChanged+=Resize;
        controls.IsVisibleChanged+=Visibility;
        host.PreviewMouseMove+=MouseMove;
        host.MouseLeave+=Leave;
        host.PreviewMouseDown+=Press;
        host.PreviewMouseUp+=Press;
        host.LostMouseCapture+=Leave;
        host.GotKeyboardFocus+=Focus;
        host.LostKeyboardFocus+=Focus;
        host.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler(Scrolled),true);
        SystemParameters.StaticPropertyChanged+=SystemChanged;
        if(host.IsVisible)Request();
    }

    private void SystemChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName==nameof(SystemParameters.HighContrast))Request();
    }
    private void MenuOpened(object? sender,RoutedEventArgs e)
    {
        _choice.IsChecked=_enabled&&!_failed&&!SystemParameters.HighContrast;
        _choice.IsEnabled=!SystemParameters.HighContrast;
    }
    private void Toggle(object sender,RoutedEventArgs e)
    {
        if(_host is DesktopTaskbar && !ShellTrial.Hosted && Application.Current is App app &&
            !app.StoreTaskbarRenderer(_choice.IsChecked)){_choice.IsChecked=_enabled;return;}
        UseNative(_choice.IsChecked);
    }
    internal static void UseNative(bool enabled)
    {
        _enabled=enabled;
        foreach(var bar in Bars.Values)
        {
            bar._failed=false;
            if(enabled)bar.Request();else bar.Hide();
        }
    }
    internal void Drag(bool active)
    {
        _dragging=active;
        // The WPF drag adorner needs to cross the HWND boundary.
        if(active)Hide();else Request();
    }
    private void MouseMove(object sender,MouseEventArgs e)
    {
        if(ReferenceEquals(e.OriginalSource,_over))return;
        _over=e.OriginalSource;Request();
    }
    private void Leave(object sender,MouseEventArgs e){_over=null;Request();}
    private void Press(object sender,MouseButtonEventArgs e)=>Request();
    private void Focus(object sender,KeyboardFocusChangedEventArgs e)=>Request();
    private void Scrolled(object sender,ScrollChangedEventArgs e)=>Request();
    private void Resize(object sender,SizeChangedEventArgs e)=>Request();
    private void Dpi(object sender,DpiChangedEventArgs e)=>Request();
    private void Rendered(object? sender,EventArgs e)=>Request();
    private void Visibility(object sender,DependencyPropertyChangedEventArgs e)
    {
        if(!_root.IsVisible)Hide();else Request();
    }
    private bool Eligible=>_enabled&&!_closed&&!_failed&&!_dragging&&_root.IsVisible&&
        _host.IsVisible&&!SystemParameters.HighContrast&&_host.ActualWidth>0&&_host.ActualHeight>0;
    internal void Request()
    {
        if(_closed||_failed||_refresh!=null||!_enabled)return;
        _refresh=_host.Dispatcher.InvokeAsync(Refresh,DispatcherPriority.Loaded);
    }
    private void Refresh()
    {
        _refresh=null;
        if(!Eligible){Hide();return;}
        try
        {
            var parent=new WindowInteropHelper(_host).Handle;
            if(parent==0||!GetClientRect(parent,out var bounds)||bounds.Right<1||bounds.Bottom<4)
            {Hide();return;}
            if(_child==0)
            {
                _child=CreateWindowExW(0x08000004,"STATIC","",0x4c000000,0,0,bounds.Right,bounds.Bottom,
                    parent,0,0,0);
                if(_child==0||!SetWindowSubclass(_child,_callback,1,0))
                {
                    if(_child!=0)DestroyWindow(_child);
                    _child=0;Fail();return;
                }
            }
            if(!GetClientRect(_child,out var current)||current.Right!=bounds.Right||current.Bottom!=bounds.Bottom)
                if(!SetWindowPos(_child,0,0,0,bounds.Right,bounds.Bottom,ShowNoActivate))
                {Fail();return;}
            if(!Paint()){Fail();return;}
            if(!_shown)
            {
                if(!SetWindowPos(_child,0,0,0,bounds.Right,bounds.Bottom,ShowNoActivate|ShowWindow))
                {Fail();return;}
                _shown=true;
                _root.Opacity=0;
                InvalidateRect(_child,0,false);
            }
        }
        catch(Exception ex) when(Recoverable(ex)){Fail();}
    }

    private static bool Recoverable(Exception ex)=>ex is not OutOfMemoryException;
    private bool Paint()
    {
        if(_painting)return true;
        if(!Eligible||_child==0||!GetClientRect(_child,out var size)||size.Right<=0||size.Bottom<=0)return false;
        _painting=true;
        try
        {
            for(int attempt=0;attempt<2;attempt++)
            {
                try
                {
                    if(_canvas==null){_canvas=new TaskbarCanvas(_child,size.Right,size.Bottom);Rebuilds++;}
                    _painter.Draw(_canvas,size.Right,size.Bottom);
                    Frames++;
                    return true;
                }
                catch(COMException ex) when(ex.HResult==unchecked((int)0x8899000C) && attempt==0)
                {Discard();}
            }
            return false;
        }
        finally{_painting=false;}
    }
    private nint Message(nint h,uint message,nint w,nint l,nuint id,nuint data)
    {
        try
        {
            switch(message)
            {
                case 0x84:return -1; // HTTRANSPARENT
                case 0x21:return 3; // MA_NOACTIVATE
                case 0x14:return 1; // clear once in BeginDraw
                case 0x0f:
                    ValidateRect(h,0);
                    if(_shown && !Paint())Hide();
                    return 0;
                case 0x82:
                    RemoveWindowSubclass(h,_callback,id);
                    _child=0;_shown=false;
                    Discard();
                    if(!_closed)_root.Opacity=1;
                    break;
            }
        }
        catch(Exception ex) when(Recoverable(ex)){Fail();return 0;}
        return DefSubclassProc(h,message,w,l);
    }
    internal void Discard(){_canvas?.Dispose();_canvas=null;}
    private void Hide()
    {
        if(_shown && _child!=0)ShowWindowNative(_child,0);
        _shown=false;
        if(_root.Opacity!=1)_root.Opacity=1;
        Discard();
    }
    private void Fail(){_failed=true;Hide();}
    private void Close(object? sender,EventArgs e)
    {
        _closed=true;
        _refresh?.Abort();_refresh=null;
        Hide();
        if(_child!=0)DestroyWindow(_child);
        _child=0;
        Bars.Remove(_host);
        _menu.Opened-=MenuOpened;
        _menu.Items.Remove(_choice);
        _root.SizeChanged-=Resize;
        _root.IsVisibleChanged-=Visibility;
        SystemParameters.StaticPropertyChanged-=SystemChanged;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds{internal int Left,Top,Right,Bottom;}
    private delegate nint Subclass(nint hwnd,uint message,nint w,nint l,nuint id,nuint data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern nint CreateWindowExW(int ex,string cls,string name,uint style,int x,int y,int width,int height,nint parent,nint menu,nint module,nint param);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd,out Bounds rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int w,int h,int flags);
    [DllImport("user32.dll",EntryPoint="ShowWindow")] private static extern bool ShowWindowNative(nint hwnd,int how);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ValidateRect(nint hwnd,nint rect);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(nint hwnd,nint rect,bool erase);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint hwnd,Subclass callback,nuint id,nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint hwnd,Subclass callback,nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd,uint message,nint w,nint l);
}
