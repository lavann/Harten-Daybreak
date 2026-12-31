using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

// The map has no per-file controls. Only the current snapshot's visible
// rectangles are drawn and hit tested. The adjacent list provides keyboard access.
internal sealed class DiskMap : FrameworkElement
{
    private static readonly Brush[] Accents=Palette("#7ABECF","#EDB065","#AA9CE5","#E68B79","#92AEDE","#C6BC83","#78B99C");
    internal static readonly Brush[] Tags=Palette("#F0B44D","#76B5FC","#D598EA","#FF8686");
    private static readonly Typeface Title=new(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
    private static readonly Typeface Normal=new("Segoe UI");
    private readonly List<(Rect Bounds,SpaceItem Item)> _regions=[];
    private SpaceItem[] _items=[];
    private SpaceItem? _pressed,_hover;
    internal Action<SpaceItem>? Pick;
    internal string? SelectedPath;
    internal Func<SpaceItem,int>? TagFor;
    internal const string EmptySpace="Free space",Other="Other used space",Unknown="Not yet mapped";

    private static Brush[] Palette(params string[] colours)=>Array.ConvertAll(colours,c=>
    {
        var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(c));
        brush.Freeze();
        return (Brush)brush;
    });
    internal Brush Colour(SpaceItem item)
    {
        if(item.Path==null)return item.Name==EmptySpace?Theme.Positive:Theme.Muted;
        int tag=TagFor?.Invoke(item)??0;
        if(tag>0)return Tags[tag-1];
        uint hash=17;
        foreach(char c in item.Name)hash=unchecked(hash*31+c);
        return Accents[hash%Accents.Length];
    }
    internal void Set(SpaceItem[] items)
    {
        _items=items;
        _hover=null;
        ToolTip=null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        _regions.Clear();
        if(ActualHeight<1 || ActualWidth<1)return;
        var boxes=SpaceRect.Layout(_items,ActualWidth,ActualHeight);
        for(int i=0;i<boxes.Length;i++)Tile(dc,_items[i],boxes[i],false);
    }

    private void Tile(DrawingContext dc,SpaceItem item,SpaceRect box,bool nested)
    {
        if(box.Width<4 || box.Height<4)return;
        var rect=new Rect(box.X+1,box.Y+1,box.Width-2,box.Height-2);
        var colour=Colour(item);
        bool selected=item.Path!=null && item.Path==SelectedPath;
        bool hot=ReferenceEquals(item,_hover);
        bool free=item.Path==null && item.Name==EmptySpace;
        bool temp=item.Path==null && item.Name is Unknown or Other;
        double radius=Math.Min(7,Math.Min(rect.Width,rect.Height)/5);
        dc.DrawRoundedRectangle(Theme.Surface,null,rect,radius,radius);
        dc.PushOpacity(temp?.07:free?.12:hot?.37:nested?.18:.24);
        dc.DrawRoundedRectangle(colour,null,rect,radius,radius);
        dc.Pop();
        dc.PushOpacity(selected || hot?1:.52);
        dc.DrawRoundedRectangle(null,new Pen(selected?Theme.Accent:colour,selected?2:1),rect,radius,radius);
        dc.Pop();
        if(free && rect.Width>=20 && rect.Height>=20)
        {
            dc.PushClip(new RectangleGeometry(rect,radius,radius));
            dc.PushOpacity(.18);
            var pen=new Pen(Theme.Positive,1.5);
            for(double x=rect.Left-rect.Height;x<rect.Right;x+=13)
                dc.DrawLine(pen,new Point(x,rect.Bottom),new Point(x+rect.Height,rect.Top));
            dc.Pop();
            dc.Pop();
        }
        _regions.Add((rect,item));
        if(rect.Width<36 || rect.Height<19)return;
        bool big=rect.Width>=128 && rect.Height>=62 && !nested;
        bool children=big && rect.Height>=114 && item.Children.Length>0;
        bool two=rect.Width>=74 && rect.Height>=44;
        double pad=big?10:5;
        double top=children?rect.Y+6:rect.Y+(rect.Height-(two?(big?44:35):18))/2;
        double size=big?16:12;
        double width=rect.Width-2*pad;
        void Line(string text,double y,double fontSize,Brush ink,Typeface type)
        {
            var line=new FormattedText(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,type,fontSize,ink,
                VisualTreeHelper.GetDpi(this).PixelsPerDip){MaxTextWidth=width,MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis};
            dc.DrawText(line,new Point(rect.X+pad,y));
        }
        Line(temp && item.Name==Other && width<148?"Other used":item.Name,top,size,free?Theme.Positive:Theme.Ink,Title);
        if(two)Line(DriveSpace.Size(item.Bytes),top+(big?22:17),big?14:12,
            free?Theme.Positive:Theme.Muted,Normal);
        if(!children)return;
        var nestedBoxes=SpaceRect.Layout(item.Children,rect.Width-10,rect.Height-57);
        for(int j=0;j<nestedBoxes.Length;j++)
        {
            var b=nestedBoxes[j];
            Tile(dc,item.Children[j],b with {X=b.X+rect.Left+5,Y=b.Y+rect.Top+51},true);
        }
    }

    private SpaceItem? At(Point point)
    {
        for(int i=_regions.Count-1;i>=0;i--)
            if(_regions[i].Bounds.Contains(point))return _regions[i].Item;
        return null;
    }
    private void Hover(SpaceItem? item)
    {
        if(ReferenceEquals(item,_hover))return;
        _hover=item;
        Cursor=item?.Path==null?Cursors.Arrow:Cursors.Hand;
        ToolTip=item==null?null:(item.Path??item.Name)+"\n"+DriveSpace.Size(item.Bytes)+
            (item.Folder?"  ·  Click to zoom in":item.Path!=null?"  ·  Click to select":"");
        InvalidateVisual();
    }
    protected override void OnMouseMove(MouseEventArgs e)=>Hover(At(e.GetPosition(this)));
    protected override void OnMouseLeave(MouseEventArgs e)=>Hover(null);
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _pressed=At(e.GetPosition(this));
        if(_pressed?.Path!=null){CaptureMouse();e.Handled=true;}
    }
    protected override void OnLostMouseCapture(MouseEventArgs e)=>_pressed=null;
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var item=At(e.GetPosition(this));
        bool invoke=item?.Path!=null && _pressed?.Path==item.Path && _pressed.Folder==item.Folder;
        if(IsMouseCaptured)ReleaseMouseCapture();
        if(invoke){e.Handled=true;Pick?.Invoke(item!);}
    }
}
