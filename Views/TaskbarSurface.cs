using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

// One drawing/input host. Items aren't WPF controls. The Direct2D child and
// the compatibility drawing pass consume the same model and physical targets.
internal sealed partial class TaskbarSurface : FrameworkElement
{
    private static readonly Lazy<ImageSource> Artwork=new(()=>
    {
        using var file=Application.GetResourceStream(new Uri("Assets/Daybreak.ico",UriKind.Relative)).Stream;
        var image=new System.Windows.Media.Imaging.IconBitmapDecoder(file,System.Windows.Media.Imaging.BitmapCreateOptions.None,
            System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames.MinBy(x=>Math.Abs(x.PixelWidth-48))!;
        if(image.CanFreeze)image.Freeze();
        return image;
    });
    internal static ImageSource Logo=>Artwork.Value;
    internal readonly List<BarItem> Leading=[], Apps=[], Trailing=[];
    internal readonly List<BarItem> Display=[];
    internal readonly List<BarItem> Ordered=[];
    private readonly List<BarItem> _visibleApps=[];
    private readonly BarItem _back=new("previous","Previous applications","\uE76B");
    private readonly BarItem _next=new("next","Next applications","\uE76C");
    internal bool Shell,Top;
    internal double Density=1;
    internal string? Device;
    internal Func<string,string,bool,bool>? MoveItem;
    internal Action? HidePreviews;
    internal BarItem? Hover,Pressed,FocusItem,DropTarget;
    internal bool Dragging,After;
    internal Point Pointer;
    internal nint Foreground;
    internal bool HasMenu=>Ordered.Any(b=>b.ContextMenu?.IsOpen==true);
    private Point _origin;
    private int _first;
    private TaskbarLayout _layout;
    private readonly DispatcherTimer _timer=new(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(55)};
    private Window? _dragOwner;
    private bool _layingOut;

    public TaskbarSurface()
    {
        Focusable=true;
        AllowDrop=true;
        DragOver+=HoverFile;
        DragLeave+=(_,_)=>StopHoverFile();
        Drop+=(_,e)=>{StopHoverFile();e.Effects=DragDropEffects.None;e.Handled=true;};
        Unloaded+=(_,_)=>StopHoverFile();
        UseLayoutRounding=true;
        SnapsToDevicePixels=true;
        _back.Click+=(_,_)=>Scroll(-1);
        _next.Click+=(_,_)=>Scroll(1);
        _timer.Tick+=(_,_)=>AutoScroll();
        IsVisibleChanged+=(_,_)=>{if(!IsVisible){Cancel();Track(null);}else Sync();};
        IsEnabledChanged+=(_,_)=>{if(!IsEnabled)Cancel();InvalidateBar();};
        Unloaded+=(_,_)=>{Cancel();Track(null);};
    }

    internal void Add(BarItem item)
    {
        if(item.Parent!=null && item.Parent!=this)throw new InvalidOperationException("Item already belongs to another bar.");
        item.Parent=this;Apps.Add(item);
    }
    internal void Remove(BarItem item)
    {
        if(!Apps.Remove(item))return;
        if(Pressed==item || DropTarget==item)Cancel();
        if(Hover==item)Track(null);
        if(FocusItem==item)FocusItem=null;
        item.Detach();
    }
    internal void Place(BarItem item,int index)
    {
        if(index<Apps.Count && Apps[index]==item)return;
        Apps.Remove(item);
        item.Parent=this;
        Apps.Insert(index,item);
    }
    internal void Release()
    {
        Cancel();Track(null);
        foreach(var i in Ordered)i.Detach();
        Apps.Clear();Leading.Clear();Trailing.Clear();Ordered.Clear();Display.Clear();_visibleApps.Clear();
        FocusItem=null;
    }
    internal BarItem? Find(string name)=>Ordered.FirstOrDefault(x=>x.Name==name);
    internal BarItem? At(Point point)
    {
        foreach(var i in Display)if(i.Bounds.Contains(point))return i;
        return null;
    }
    internal void InvalidateBar()
    {
        var native=NativeTaskbar.Find(Window.GetWindow(this));
        if(native is {Active:true})native.Request();
        else {InvalidateVisual();native?.Request();}
    }
    protected override Size MeasureOverride(Size available)=>new(double.IsFinite(available.Width)?available.Width:0,
        double.IsFinite(available.Height)?available.Height:(Shell?64:52)*Density);
    protected override Size ArrangeOverride(Size finalSize)
    {
        LayoutItems(finalSize);
        return finalSize;
    }
    internal void Sync()=>LayoutItems(RenderSize);
    private void LayoutItems(Size area)
    {
        if(_layingOut)return;
        _layingOut=true;
        try
        {
            foreach(var b in Ordered)b.Bounds=Rect.Empty;
            Ordered.Clear();Display.Clear();_visibleApps.Clear();
            double scale=Density;
            double w=area.Width/scale,h=area.Height/scale;
            if(!double.IsFinite(w)||!double.IsFinite(h)||h<12||w<40)return;
            double height=Math.Min(h-2,Shell?49:40),top=(h-height)/2;
            double left=Shell?5:7,right=w-left;
            void Position(BarItem b,double x,double width)
            {
                b.Parent=this;
                double inset=Math.Min(2,Math.Max(0,(width-36)/2));
                b.Bounds=new Rect((x+inset)*scale,top*scale,(width-2*inset)*scale,height*scale);
                Display.Add(b);
            }
            void SizeItem(BarItem b)
            {
                b.LabelVisible=b.Label.Length!=0 && w>=b.LabelThreshold;
            }
            foreach(var b in Apps)
            {
                if(!b.Visible)continue;
                _visibleApps.Add(b);
            }
            for(int index=Trailing.Count-1;index>=0;index--)
            {
                var b=Trailing[index];
                if(!b.Visible||w<b.MinWidth)continue;
                SizeItem(b);
                double width=b.Width+(b.LabelVisible?b.LabelWidth:0);
                if(right-width<left+40)continue;
                Position(b,right-=width,width);
            }
            foreach(var b in Leading)
            {
                if(!b.Visible||w<b.MinWidth)continue;
                SizeItem(b);
                double width=b.Width+(b.LabelVisible?b.LabelWidth:0);
                if(left+width>right)continue;
                Position(b,left,width);
                left+=width;
                Ordered.Add(b);
            }
            double slot=Shell?45:48;
            double space=Math.Max(0,right-left);
            double extra=0;
            if(Shell)
                foreach(var b in _visibleApps)extra+=b.LabelWidth;
            bool labels=Shell && space>=_visibleApps.Count*slot+extra+8;
            _layout=TaskbarLayout.Fit(_visibleApps.Count,left,space,slot,_first);
            _first=_layout.First;
            if(_layout.Arrows)
            {
                _back.IsEnabled=_first>0;
                _next.IsEnabled=_first+_layout.Visible<_layout.Count;
                Position(_back,left,slot);
                left+=slot;
                Ordered.Add(_back);
            }
            for(int n=0;n<_visibleApps.Count;n++)
            {
                var b=_visibleApps[n];
                b.LabelVisible=labels && b.Label.Length!=0;
                Ordered.Add(b);
                if(n<_first || n>=_first+_layout.Visible)continue;
                double width=slot+(b.LabelVisible?b.LabelWidth:0);
                Position(b,left,width);
                left+=width;
            }
            if(_layout.Arrows)
            {
                Position(_next,right-slot,slot);
                Ordered.Add(_next);
            }
            foreach(var b in Trailing)if(!b.Bounds.IsEmpty)Ordered.Add(b);
            if(Pressed!=null && !Ordered.Contains(Pressed))Cancel();
            if(FocusItem!=null && !Ordered.Contains(FocusItem))FocusItem=null;
            if(Hover!=null && !Hover.IsVisible)Track(null);
            if(UIElementAutomationPeer.FromElement(this) is BarPeer peer)peer.InvalidatePeer();
            InvalidateBar();
        }
        finally{_layingOut=false;}
    }
    internal void Reveal(BarItem item)
    {
        int n=_visibleApps.IndexOf(item);
        if(n<0||_layout.Visible==0)return;
        int next=_layout.Reveal(n);
        if(next!=_first){_first=next;Sync();}
    }
    private void Scroll(int delta)
    {
        int target=Math.Clamp(_first+delta,0,_layout.Count-_layout.Visible);
        if(target==_first)return;
        _first=target;
        HidePreviews?.Invoke();
        Sync();
        if(!Dragging)Track(At(Mouse.GetPosition(this)));
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if(_layout.Count>_layout.Visible){Scroll(-Math.Sign(e.Delta));e.Handled=true;}
        base.OnMouseWheel(e);
    }
    private void Track(BarItem? item)
    {
        if(Hover==item)return;
        var old=Hover;Hover=item;
        old?.Leave?.Invoke();
        ToolTip=item is {Preview:false}?item.ToolTip:null;
        Cursor=item?.IsEnabled==true?Cursors.Hand:Cursors.Arrow;
        item?.Enter?.Invoke();
        InvalidateBar();
    }
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        Track(null);
        base.OnMouseLeave(e);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Pointer=e.GetPosition(this);
        if(Pressed==null){Track(At(Pointer));return;}
        if(e.LeftButton!=MouseButtonState.Pressed){Cancel();return;}
        if(!Apps.Contains(Pressed)||MoveItem==null)return;
        var delta=Pointer-_origin;
        if(!Dragging && (Math.Abs(delta.X)>=SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(delta.Y)>=SystemParameters.MinimumVerticalDragDistance))
        {
            Dragging=true;
            HidePreviews?.Invoke();ToolTip=null;
            _timer.Start();
            _dragOwner=Window.GetWindow(this);
            if(_dragOwner!=null)_dragOwner.PreviewKeyDown+=Escape;
        }
        if(Dragging)TrackDrop();
    }
    private void TrackDrop()
    {
        DropTarget=null;
        if(Pointer.Y>=-5 && Pointer.Y<=ActualHeight+5 && Pointer.X>=_layout.Left*Density &&
            Pointer.X<=ActualWidth)
        {
            foreach(var b in _visibleApps)
            {
                if(!b.IsVisible||!b.IsEnabled)continue;
                DropTarget=b;
                After=Pointer.X>=b.Bounds.X+b.Bounds.Width/2;
                if(!After)break;
            }
            var last=_visibleApps.LastOrDefault(b=>b.IsVisible);
            if(last!=null && Pointer.X>last.Bounds.Right+4)DropTarget=null;
        }
        Cursor=DropTarget==null?Cursors.No:Cursors.SizeWE;
        InvalidateBar();
    }
    private void AutoScroll()
    {
        if(!Dragging||!IsMouseCaptured||Mouse.LeftButton!=MouseButtonState.Pressed||Keyboard.IsKeyDown(Key.Escape)){Cancel();return;}
        if(!_layout.Arrows||Pointer.Y<0||Pointer.Y>ActualHeight)return;
        double left=_layout.Left*Density, right=_next.Bounds.Left;
        if(Pointer.X>=left-24 && Pointer.X<left+18)Scroll(-1);
        else if(Pointer.X>right-18 && Pointer.X<=right+24)Scroll(1);
        else return;
        TrackDrop();
    }
    private BarItem? _dragHover;
    private DispatcherTimer? _dragDelay;
    private void StopHoverFile(){_dragDelay?.Stop();_dragHover=null;}
    private void HoverFile(object sender,DragEventArgs e)
    {
        e.Handled=true;e.Effects=DragDropEffects.None;
        var item=At(e.GetPosition(this));
        if(item==null || item.RaiseTarget==null || !item.IsEnabled || !e.Data.GetDataPresent(DataFormats.FileDrop,false))
        {StopHoverFile();return;}
        if(item==_dragHover)return;
        StopHoverFile();_dragHover=item;
        if(_dragDelay==null)
        {
            _dragDelay=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
            _dragDelay.Tick+=(_,_)=>{
                _dragDelay.Stop();
                if(_dragHover is {IsVisible:true,IsEnabled:true} target && target.Parent==this)
                    target.RaiseTarget?.Invoke();
            };
        }
        _dragDelay.Start();
    }
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if(!e.Handled && e.ChangedButton==MouseButton.Middle &&
           At(e.GetPosition(this)) is {IsEnabled:true,Another:{} launch})
        {e.Handled=true;launch();}
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if(e.Handled || !IsEnabled)return;
        _origin=Pointer=e.GetPosition(this);
        var item=At(_origin);
        if(item?.IsEnabled!=true)return;
        HidePreviews?.Invoke();
        Foreground=WorkspaceWindows.Foreground;
        Pressed=item;
        if(!CaptureMouse()){Cancel();return;}
        e.Handled=true;
        InvalidateBar();
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if(Pressed is not {} item)return;
        e.Handled=true;
        Pointer=e.GetPosition(this);
        if(Dragging)TrackDrop();
        var target=DropTarget;
        bool drag=Dragging,after=After;
        bool valid=IsMouseCaptured && item.Parent==this && IsEnabled && item.IsEnabled;
        var foreground=Foreground;
        Cancel();
        if(!valid)return;
        if(drag)
        {
            if(target!=null && target!=item && target.Parent==this && !Keyboard.IsKeyDown(Key.Escape))
                MoveItem?.Invoke(item.Tag,target.Tag,after);
        }
        else if(At(Pointer)==item)
        {
            Foreground=foreground;
            try{item.Invoke();}
            finally{Foreground=0;}
        }
    }
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if(At(e.GetPosition(this))?.OpenMenu(false)==true)e.Handled=true;
    }
    private void Escape(object sender,KeyEventArgs e){if(e.Key==Key.Escape && Dragging){Cancel();e.Handled=true;}}
    protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);if(Pressed!=null)Cancel();}
    internal void Cancel()
    {
        if(Pressed==null&&!Dragging)return;
        Pressed=DropTarget=null;Dragging=false;
        Foreground=0;_timer.Stop();
        if(_dragOwner!=null)_dragOwner.PreviewKeyDown-=Escape;
        _dragOwner=null;
        if(IsMouseCaptured)ReleaseMouseCapture();
        Cursor=Hover==null?Cursors.Arrow:Cursors.Hand;
        InvalidateBar();
    }
    private BarItem? Neighbour(BarItem item,int delta)
    {
        int i=Apps.IndexOf(item);
        if(i<0||Dragging||!item.IsEnabled||!item.Visible||MoveItem==null)return null;
        for(i+=delta;i>=0 && i<Apps.Count;i+=delta)
            if(Apps[i].Visible && Apps[i].IsEnabled)return Apps[i];
        return null;
    }
    internal void InvokeSlot(DaybreakKeyAction action)
    {
        int index=(int)action-(int)DaybreakKeyAction.Slot1;
        if(index<0||index>9||Dragging)return;
        var item=Apps.Where(a=>a.Visible && a.IsEnabled).ElementAtOrDefault(index);
        if(item==null)return;
        item.BringIntoView();item.Invoke();
    }
    internal bool CanMove(BarItem item,int delta)=>Neighbour(item,delta)!=null;
    internal void Move(BarItem item,int delta)
    {
        if(Neighbour(item,delta) is not {} target)return;
        HidePreviews?.Invoke();
        if(MoveItem!(item.Tag,target.Tag,delta>0))Reveal(item);
    }
    internal void SelectItem(BarItem item)
    {
        if(item.Parent!=this||!item.IsEnabled||!item.Visible)return;
        FocusItem=item;
        Reveal(item);
        if(!IsKeyboardFocused)Focus();
        InvalidateBar();
        if(UIElementAutomationPeer.FromElement(this) is BarPeer peer)peer.ReportFocus(item);
    }
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        if(FocusItem==null && Ordered.FirstOrDefault(b=>b.IsEnabled) is {} b)SelectItem(b);
        InvalidateBar();
    }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e){base.OnLostKeyboardFocus(e);InvalidateBar();}
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if(e.Handled||Dragging)return;
        if(Keyboard.Modifiers==ModifierKeys.None && e.Key is >=Key.D0 and <=Key.D9)
        {
            int index=e.Key==Key.D0?9:e.Key-Key.D1;
            var app=Apps.Where(b=>b.Visible && b.IsEnabled).ElementAtOrDefault(index);
            if(app!=null){app.BringIntoView();app.Invoke();e.Handled=true;}
            return;
        }
        var item=FocusItem;
        if(item==null)return;
        int delta=e.Key==Key.Left?-1:1;
        if(e.Key is Key.Left or Key.Right && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift))Move(item,delta);
        else if(e.Key is Key.Enter or Key.Space)item.Invoke();
        else if(e.Key==Key.Apps || e.Key==Key.F10&&Keyboard.Modifiers==ModifierKeys.Shift)item.OpenMenu(true);
        else if(e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.Tab)
        {
            if(e.Key==Key.Tab)delta=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?-1:1;
            int index=Ordered.IndexOf(item)+delta;
            if(e.Key==Key.Home){index=0;delta=1;}
            if(e.Key==Key.End){index=Ordered.Count-1;delta=-1;}
            while(index>=0 && index<Ordered.Count && !Ordered[index].IsEnabled)index+=delta;
            if(index<0||index>=Ordered.Count)return;
            SelectItem(Ordered[index]);
        }
        else return;
        e.Handled=true;
    }
    protected override AutomationPeer OnCreateAutomationPeer()=>new BarPeer(this);
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        if(NativeTaskbar.Find(Window.GetWindow(this))?.Active!=true && RenderSize.Width>0 && RenderSize.Height>0)
            TaskbarPainter.DrawFallback(this,dc);
    }
}
