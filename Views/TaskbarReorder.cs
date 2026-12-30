using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

// Internal button moves only. Until the pointer crosses the drag threshold
// ButtonBase owns the press and its normal minimise/restore behaviour.
internal sealed class TaskbarReorder : IDisposable
{
    private readonly Panel _strip;
    private readonly Func<Button,string?> _key;
    private readonly Func<string,string,bool,bool> _move;
    private readonly Action _hidePreviews;
    private readonly ScrollViewer? _scroll;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Input) { Interval=TimeSpan.FromMilliseconds(45) };
    private Button? _button;
    private string? _source;
    private Point _origin;
    private AdornerLayer? _layer;
    private Indicator? _indicator;
    private Window? _window;
    private bool _dragging, _disposed;
    internal bool Busy => _dragging;

    internal TaskbarReorder(Panel strip, Func<Button,string?> key, Func<string,string,bool,bool> move,
        Action hidePreviews, ScrollViewer? scroll = null)
    {
        (_strip,_key,_move,_hidePreviews,_scroll)=(strip,key,move,hidePreviews,scroll);
        strip.AddHandler(Mouse.MouseDownEvent, new MouseButtonEventHandler(Press), true);
        strip.AddHandler(Mouse.PreviewMouseMoveEvent, new MouseEventHandler(Track), true);
        strip.AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler(Release), true);
        strip.AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler(Lost), true);
        strip.PreviewKeyDown+=KeyDown;
        strip.IsVisibleChanged+=VisibilityChanged;
        _timer.Tick+=Tick;
    }

    private bool Eligible(Button b) => !_disposed && b.Parent==_strip && b.IsVisible && b.IsEnabled &&
        b.ActualWidth>0 && _key(b)!=null;

    private Button? Neighbour(Button b,int delta)
    {
        if (!Eligible(b) || (delta!=1 && delta!=-1)) return null;
        for(int i=_strip.Children.IndexOf(b)+delta;i>=0 && i<_strip.Children.Count;i+=delta)
            if (_strip.Children[i] is Button other && Eligible(other)) return other;
        return null;
    }

    internal bool CanMove(Button b,int delta) => !Busy && Neighbour(b,delta)!=null;

    internal bool Move(Button b,int delta)
    {
        if (Busy || Neighbour(b,delta) is not { } target || _key(b) is not { } source ||
            _key(target) is not { } destination) return false;
        _hidePreviews();
        bool focused=b.IsKeyboardFocusWithin;
        if (!_move(source,destination,delta>0)) return false;
        if (b.Parent==_strip)
        {
            b.BringIntoView();
            if (focused) b.Focus();
        }
        return true;
    }

    private void KeyDown(object sender,KeyEventArgs e)
    {
        if (Keyboard.Modifiers!=(ModifierKeys.Control|ModifierKeys.Shift) ||
            e.Key is not (Key.Left or Key.Right) || Keyboard.FocusedElement is not Button b || !Eligible(b)) return;
        e.Handled=true;
        Move(b,e.Key==Key.Left ? -1:1);
    }

    private void Press(object sender,MouseButtonEventArgs e)
    {
        if (_button!=null) { Cancel(); return; }
        if (e.ChangedButton!=MouseButton.Left || Mouse.Captured is not Button b ||
            e.StylusDevice?.TabletDevice.Type==TabletDeviceType.Touch || b.ContextMenu?.IsOpen==true || !Eligible(b)) return;
        _button=b;
        _source=_key(b);
        _origin=e.GetPosition(_strip);
    }

    private bool Valid => _button is { } b && Eligible(b) && b.ContextMenu?.IsOpen!=true && _source!=null && _key(b)==_source;

    private void Track(object sender,MouseEventArgs e)
    {
        if (_button==null || e.LeftButton!=MouseButtonState.Pressed) return;
        if (!Valid) { Cancel(); return; }
        var point=e.GetPosition(_strip);
        if (!_dragging)
        {
            if (Mouse.Captured!=_button) { Cancel(); return; }
            var delta=point-_origin;
            if (Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance) return;
            // Taking capture from the button cancels its click, even if the
            // pointer later returns to the original icon or the drag is aborted.
            _dragging=true;
            if (!_strip.CaptureMouse() || !Valid) { Cancel(); return; }
            _hidePreviews();
            _window=Window.GetWindow(_strip);
            NativeTaskbar.Find(_window)?.Drag(true);
            if (_window!=null) _window.PreviewKeyDown+=Escape;
            _layer=AdornerLayer.GetAdornerLayer(_strip);
            if (_layer!=null) _layer.Add(_indicator=new Indicator(_strip,_button!));
            _timer.Start();
        }
        e.Handled=true;
        Paint(point);
    }

    private (Button? Target,bool After) Hit(Point point)
    {
        if (point.Y < -5 || point.Y > _strip.ActualHeight+5) return default;
        var bounds=_scroll as FrameworkElement ?? _strip;
        var relative=_strip.TranslatePoint(point,bounds);
        if (relative.X<0 || relative.X>bounds.ActualWidth) return default;
        Button? last=null;
        foreach (var item in _strip.Children.OfType<Button>())
        {
            if (!Eligible(item)) continue;
            double centre=item.TranslatePoint(new Point(item.ActualWidth/2,0),_strip).X;
            if (point.X<centre || (point.X==centre && point.X<_origin.X)) return (item,false);
            last=item;
        }
        return (last,true);
    }

    private void Paint(Point point)
    {
        var (target,after)=Hit(point);
        _strip.Cursor=target==null ? Cursors.No : Cursors.SizeWE;
        _indicator?.Draw(point,target,after);
    }

    private void Tick(object? sender,EventArgs e)
    {
        if (!Valid || !_strip.IsMouseCaptured || Mouse.LeftButton!=MouseButtonState.Pressed ||
            Keyboard.IsKeyDown(Key.Escape)) { Cancel(); return; }
        if (_scroll==null || _scroll.ScrollableWidth<=0) return;
        var p=Mouse.GetPosition(_scroll);
        if (p.Y<0 || p.Y>_scroll.ActualHeight || p.X<0 || p.X>_scroll.ActualWidth) return;
        double edge=Math.Min(28,_scroll.ActualWidth*.25);
        int direction=p.X<edge ? -1 : p.X>_scroll.ActualWidth-edge ? 1:0;
        if (direction==0) return;
        _scroll.ScrollToHorizontalOffset(_scroll.HorizontalOffset+direction*12);
        Paint(Mouse.GetPosition(_strip));
    }

    private void Release(object sender,MouseButtonEventArgs e)
    {
        if (e.ChangedButton!=MouseButton.Left || _button==null) return;
        if (!_dragging) { Cancel(); return; }
        e.Handled=true;
        var (target,after)=Hit(e.GetPosition(_strip));
        var source=_source;
        string? destination=target!=null ? _key(target):null;
        bool commit=Valid && _strip.IsMouseCaptured && !Keyboard.IsKeyDown(Key.Escape);
        Cancel();
        if (commit && source!=null && destination!=null && source!=destination) _move(source,destination,after);
    }

    private void Escape(object sender,KeyEventArgs e)
    {
        if (e.Key==Key.Escape && _dragging) { e.Handled=true; Cancel(); }
    }
    private void Lost(object sender,MouseEventArgs e)
    {
        if (e.OriginalSource==(_dragging ? (object)_strip : _button)) Cancel();
    }
    private void VisibilityChanged(object sender,DependencyPropertyChangedEventArgs e)
    {
        if (!_strip.IsVisible) Cancel();
    }

    internal void Cancel()
    {
        _button=null;
        _source=null;
        if (!_dragging) return;
        _dragging=false;
        _timer.Stop();
        if (_window!=null) _window.PreviewKeyDown-=Escape;
        NativeTaskbar.Find(_window)?.Drag(false);
        _window=null;
        if (_indicator!=null) _layer?.Remove(_indicator);
        _indicator=null;
        _layer=null;
        _strip.ClearValue(FrameworkElement.CursorProperty);
        if (_strip.IsMouseCaptured) _strip.ReleaseMouseCapture();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed=true;
        Cancel();
        _strip.RemoveHandler(Mouse.MouseDownEvent,new MouseButtonEventHandler(Press));
        _strip.RemoveHandler(Mouse.PreviewMouseMoveEvent,new MouseEventHandler(Track));
        _strip.RemoveHandler(Mouse.PreviewMouseUpEvent,new MouseButtonEventHandler(Release));
        _strip.RemoveHandler(Mouse.LostMouseCaptureEvent,new MouseEventHandler(Lost));
        _strip.PreviewKeyDown-=KeyDown;
        _strip.IsVisibleChanged-=VisibilityChanged;
        _timer.Tick-=Tick;
    }

    // Show a lifted copy and an insertion mark without moving the buttons
    // under the mouse. Cancelling leaves both layout and pin storage untouched.
    private sealed class Indicator : Adorner
    {
        private readonly Button _icon;
        private readonly VisualBrush _copy;
        private Point _point;
        private double? _mark;

        internal Indicator(Panel panel,Button icon) : base(panel)
        {
            IsHitTestVisible=Focusable=false;
            _icon=icon;
            _copy=new VisualBrush(icon) { Stretch=Stretch.Uniform };
        }

        internal void Draw(Point point,Button? target,bool after)
        {
            _point=point;
            _mark=target?.TranslatePoint(new Point(after ? target.ActualWidth : 0,0),AdornedElement).X;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_icon.Parent!=AdornedElement) return;
            var original=new Rect(_icon.TranslatePoint(default,AdornedElement),_icon.RenderSize);
            dc.PushOpacity(.67);
            dc.DrawRoundedRectangle(Theme.Bar,null,original,8,8);
            dc.Pop();
            double size=Math.Max(1,Math.Min(39,ActualHeight-4));
            var ghost=new Rect(_point.X-size/2,(ActualHeight-size)/2,size,size);
            dc.PushOpacity(.9);
            dc.DrawRoundedRectangle(Theme.BarAlt,new Pen(Theme.BarMuted,1),ghost,9,9);
            dc.DrawRectangle(_copy,null,ghost);
            dc.Pop();
            if (_mark is double x)
                dc.DrawRoundedRectangle(Theme.BarAccent,null,new Rect(Math.Clamp(x-1.5,0,Math.Max(0,ActualWidth-3)),
                    2,3,Math.Max(1,ActualHeight-4)),1.5,1.5);
        }
    }
}
