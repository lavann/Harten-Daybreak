using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal record StartRow(string Key,string Title,string Icon,string Detail="")
{
    internal string Shortcut {get;init;}="";
    internal string Status {get;set;}="";
    internal bool Enabled {get;set;}=true;
    internal virtual string Name=>Title;
    internal virtual string Hint=>Detail.Length==0?Title:Title+" · "+Detail;
    internal virtual string Badge=>Shortcut;
    internal virtual Brush StatusInk=>Theme.Muted;
    internal virtual string? Excerpt=>null;
    internal virtual AppCatalog.IconKey? AppIcon=>null;
    internal virtual string OptionsText=>"";
    internal virtual string PinLabel=>"";
    internal virtual string PinIcon=>"";
    internal virtual Brush PinInk=>Theme.Muted;
}

internal enum StartPart { Open,Options,Pin,Context }
internal readonly record struct StartHit(int Index,StartPart Part=StartPart.Open);

// Both hosts share one layout for native paint, fallback, mouse, keyboard
// and UI Automation. Rows are data, even when offscreen.
internal sealed partial class StartSurface : Decorator
{
    private readonly StartIcons _icons;
    private Rect[] _bounds=[];
    private double _offset,_extent,_width;
    private int _columns=1;
    private int _selected=-1;
    private StartPart _part;
    private StartHit? _hover,_pressed;
    private double? _thumbDrag;
    private bool _double,_compatibility;
    internal bool Tabs {get;set;}
    internal bool Tiles {get;set;}
    internal bool DoubleClick {get;set;}
    internal bool Native=>Child is StartDisplay {Painted:true};
    internal IReadOnlyList<StartRow> Items {get;private set;}=[];
    internal Action<StartRow,StartPart>? Action;
    internal Action? SelectionChanged;
    internal int SelectedIndex
    {
        get=>_selected;
        set
        {
            _selected=value>=0 && value<Items.Count?value:-1;
            _part=StartPart.Open;
            SelectionChanged?.Invoke();
            Refresh();
        }
    }
    internal StartRow? SelectedItem=>_selected<0?null:Items[_selected];
    internal StartHit Current=>new(_selected,_part);
    internal void SetItems(IReadOnlyList<StartRow> rows,int selected=0,bool keepScroll=false)
    {
        Items=rows;
        _hover=_pressed=null;
        _thumbDrag=null;
        if(IsMouseCaptured)ReleaseMouseCapture();
        ToolTip=null;
        if(!keepScroll)_offset=0;
        _bounds=new Rect[rows.Count];
        LayoutRows(ActualWidth);
        SelectedIndex=selected;
        if(!keepScroll)Reveal();
        InvalidateMeasure();
        if(UIElementAutomationPeer.FromElement(this) is {} peer)
        {
            // A filter can replace every logical row without changing the
            // visual children. Discard the old provider list immediately.
            peer.ResetChildrenCache();
            peer.InvalidatePeer();
        }
    }
    internal void Categories(string[] labels,Action<string> select)
    {
        Tabs=true;
        SetItems(labels.Select(t=>new StartRow(t,t,"")).ToArray());
        Action=(item,_)=>select(item.Key);
    }
    private string _category="All";
    internal void SelectCategory(string name)
    {
        _category=name;
        for(int i=0;i<Items.Count;i++)if(Items[i].Key==name){SelectedIndex=i;break;}
    }

    public StartSurface()
    {
        Focusable=true;
        ClipToBounds=true;
        _icons=new(this);
        Loaded+=(_,_)=>{SystemParameters.StaticPropertyChanged+=SystemChanged; SyncDisplay();};
        Unloaded+=(_,_)=>{SystemParameters.StaticPropertyChanged-=SystemChanged; Detach();};
        IsVisibleChanged+=(_,_)=>SyncDisplay();
        IsKeyboardFocusedChanged+=(_,_)=>Refresh();
        LostMouseCapture+=(_,_)=>{_pressed=null;_thumbDrag=null;Refresh();};
        SetResourceReference(BackgroundKey,"DbSurface");
    }
    private static readonly DependencyProperty BackgroundKey=DependencyProperty.Register("Palette",typeof(Brush),
        typeof(StartSurface),new PropertyMetadata(null,(obj,_)=>((StartSurface)obj).Refresh()));
    private void SystemChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName==nameof(SystemParameters.HighContrast))SyncDisplay();
    }
    private void SyncDisplay()
    {
        _compatibility=SystemParameters.HighContrast;
        if(!IsVisible || !IsLoaded || _compatibility){ Detach();return; }
        if(Child!=null)return;
        var display=new StartDisplay(this){IsHitTestVisible=false,Focusable=false,IsEnabled=false};
        try { Child=display;display.Refresh(); }
        catch(Exception ex) when(ex is not OutOfMemoryException){Fallback(display);}
    }
    private void Detach()
    {
        if(Child is StartDisplay display){Child=null;display.Dispose();}
        _icons.Begin();_icons.End();
        InvalidateVisual();
    }
    internal void Fallback(StartDisplay display)
    {
        _compatibility=true;
        if(Child==display)Detach();
        else display.Dispose();
        InvalidateVisual();
    }
    internal void Refresh()
    {
        if(Child is StartDisplay display)display.Refresh();
        else InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        if(_compatibility && Child==null && IsVisible && ActualWidth>0 && ActualHeight>0)Draw(null,dc,0,0);
    }

    private void LayoutRows(double width)
    {
        _width=width;
        double x=0,y=0;
        _columns=Tiles && width>=458?2:1;
        for(int i=0;i<Items.Count;i++)
        {
            if(Tabs)
            {
                double w=Math.Min(width,Items[i].Title switch
                {
                    "All"=>30,"Files"=>38,"Workspaces"=>88,"Recent"=>54,"Pinned"=>54,
                    "Agents"=>54,"Projects"=>59,"Folders"=>54,"Tools"=>42,"Chats"=>45,_=>44
                });
                if(x>0 && x+w>width){y+=36;x=0;}
                _bounds[i]=new(x,y,w,34);
                x+=w+1;
                continue;
            }
            double cell=Math.Max(0,width-12)/_columns;
            double height=Tiles?58:Items[i].Excerpt==null?61:78;
            _bounds[i]=new(cell*(i%_columns),y,cell,height);
            if((i+1)%_columns==0 || i==Items.Count-1)y+=height;
        }
        _extent=Tabs?y+36:y;
    }
    protected override Size MeasureOverride(Size available)
    {
        double width=double.IsFinite(available.Width)?available.Width:574;
        Child?.Measure(available);
        LayoutRows(width);
        return new(width,Math.Min(available.Height,_extent));
    }
    protected override Size ArrangeOverride(Size size)
    {
        if(_width!=size.Width)LayoutRows(size.Width);
        _offset=Math.Clamp(_offset,0,Math.Max(0,_extent-size.Height));
        Child?.Arrange(new Rect(size));
        Refresh();
        return size;
    }
    private double Limit=>Math.Max(0,_extent-ActualHeight);
    private Rect Thumb
    {
        get
        {
            if(Tabs || Limit<=0 || ActualHeight<25 || ActualWidth<16)return Rect.Empty;
            double h=Math.Max(22,ActualHeight*ActualHeight/_extent);
            return new(ActualWidth-9,(ActualHeight-h)*_offset/Limit,6,h);
        }
    }
    private void Scroll(double y)
    {
        _offset=Math.Clamp(y,0,Limit);
        _hover=null;
        ToolTip=null;
        Refresh();
    }
    internal void Reveal()
    {
        if(_selected<0 || Tabs || ActualHeight<=0)return;
        var rect=_bounds[_selected];
        if(rect.Top<_offset)Scroll(rect.Top);
        else if(rect.Bottom>_offset+ActualHeight)Scroll(rect.Bottom-ActualHeight);
    }
    internal Rect Bounds(StartHit hit)
    {
        var r=_bounds[hit.Index];
        r.Y-=_offset;
        var row=Items[hit.Index];
        double pin=row.PinIcon.Length>0?34:0;
        double options=row.OptionsText.Length>0?34:0;
        if(hit.Part==StartPart.Pin)return new(r.Right-pin,r.Y,pin,r.Height);
        if(hit.Part==StartPart.Options)return new(r.Right-pin-options,r.Y,options,r.Height);
        r.Width=Math.Max(0,r.Width-options-pin);
        return r;
    }
    internal void ShowMenu(ContextMenu menu)
    {
        if(SelectedItem==null)return;
        menu.PlacementTarget=this;
        menu.PlacementRectangle=Bounds(Current);
        menu.Placement=PlacementMode.Bottom;
        menu.IsOpen=true;
    }
    private StartHit? Hit(Point point)
    {
        if(!new Rect(RenderSize).Contains(point))return null;
        for(int i=0;i<Items.Count;i++)
        {
            if(!_bounds[i].Contains(point.X,point.Y+_offset))continue;
            if(Items[i].PinIcon.Length>0 && Bounds(new(i,StartPart.Pin)).Contains(point))return new(i,StartPart.Pin);
            if(Items[i].OptionsText.Length>0 && Bounds(new(i,StartPart.Options)).Contains(point))return new(i,StartPart.Options);
            return new(i);
        }
        return null;
    }
    internal string Label(StartHit hit)=>hit.Part switch
    {
        StartPart.Options=>Items[hit.Index].OptionsText,StartPart.Pin=>Items[hit.Index].PinLabel,
        _=>Items[hit.Index].Name
    };
    private void Hover(StartHit? hit)
    {
        if(_hover==hit)return;
        _hover=hit;
        ToolTip=hit is not {} h?null:h.Part==StartPart.Open?Items[h.Index].Hint:Label(h);
        Refresh();
    }
    protected override void OnMouseLeave(MouseEventArgs e)=>Hover(null);
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if(Tabs)return;
        Scroll(_offset-e.Delta*.8);
        e.Handled=true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p=e.GetPosition(this);
        if(_thumbDrag is double dy && !Thumb.IsEmpty)Scroll((p.Y-dy)*Limit/(ActualHeight-Thumb.Height));
        else Hover(Hit(p));
    }
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        var p=e.GetPosition(this);
        if(e.ChangedButton==MouseButton.Left && !Thumb.IsEmpty && p.X>=ActualWidth-12)
        {
            if(p.Y>=Thumb.Top && p.Y<=Thumb.Bottom){_thumbDrag=p.Y-Thumb.Top;CaptureMouse();}
            else Scroll(_offset+(p.Y<Thumb.Top?-ActualHeight:ActualHeight));
            e.Handled=true;
            return;
        }
        if(Hit(p) is not {} hit || !Items[hit.Index].Enabled)return;
        if(e.ChangedButton==MouseButton.Right && !Tabs)
        {
            Invoke(hit with {Part=StartPart.Context});
            e.Handled=true;
            return;
        }
        if(e.ChangedButton!=MouseButton.Left)return;
        _double=e.ClickCount==2;
        _pressed=hit;
        CaptureMouse();
        if(!Tabs)Select(hit);
        Refresh();
        e.Handled=true;
    }
    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=MouseButton.Left || !IsMouseCaptured)return;
        var down=_pressed;
        ReleaseMouseCapture();
        if(down is {} hit && hit==Hit(e.GetPosition(this)) && (!DoubleClick || _double || hit.Part!=StartPart.Open))
            Invoke(hit);
        e.Handled=true;
    }
    internal void Select(StartHit hit)
    {
        SelectedIndex=hit.Index;
        _part=hit.Part;
        Refresh();
    }
    internal void Invoke(StartHit hit)
    {
        if(hit.Index<0 || hit.Index>=Items.Count || !Items[hit.Index].Enabled)return;
        if(!Tabs)Select(hit);
        Action?.Invoke(Items[hit.Index],hit.Part);
    }
    internal void FocusRow(StartHit hit)
    {
        Select(hit);
        Reveal();
        Focus();
        (UIElementAutomationPeer.FromElement(this) as StartPeer)?.ReportFocus(hit);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if(Items.Count==0)return;
        if(e.Key==Key.Apps || e.Key==Key.F10 && Keyboard.Modifiers==ModifierKeys.Shift)
        {
            if(!Tabs && !e.IsRepeat)Invoke(Current with {Part=StartPart.Context});
            e.Handled=true;
            return;
        }
        if(Keyboard.Modifiers!=ModifierKeys.None)return;
        int i=Math.Max(_selected,0);
        int step=Math.Max(1,(int)(ActualHeight/61))*_columns;
        switch(e.Key)
        {
            case Key.Home:i=0;break;
            case Key.End:i=Items.Count-1;break;
            case Key.Down:i+=_columns;break;
            case Key.Up:i-=_columns;break;
            case Key.PageUp:i-=step;break;
            case Key.PageDown:i+=step;break;
            case Key.Left:case Key.Right:
                if(Tabs || Tiles)i+=e.Key==Key.Left?-1:1;
                else
                {
                    var parts=Parts(i).ToList();
                    FocusRow(parts[Math.Clamp(parts.IndexOf(Current)+(e.Key==Key.Right?1:-1),0,parts.Count-1)]);
                    e.Handled=true;
                    return;
                }
                break;
            case Key.Enter:case Key.Space:
                if(!e.IsRepeat)Invoke(Current);
                e.Handled=true;
                return;
            default:return;
        }
        FocusRow(new(Math.Clamp(i,0,Items.Count-1)));
        e.Handled=true;
    }
    internal IEnumerable<StartHit> Parts(int i)
    {
        yield return new(i);
        if(Items[i].OptionsText.Length>0)yield return new(i,StartPart.Options);
        if(Items[i].PinIcon.Length>0)yield return new(i,StartPart.Pin);
    }
    protected override AutomationPeer OnCreateAutomationPeer()=>new StartPeer(this);
}
