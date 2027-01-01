using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

// One pass over actual visible commands. No tree walk, templates, text
// controls or per-app drawing surfaces, including in compatibility mode.
internal sealed class TaskbarPainter(TaskbarSurface root)
{
    internal int Buttons {get;private set;}
    internal int TextRuns {get;private set;}
    private TaskbarCanvas? _native;
    private DrawingContext? _dc;
    private double _scale,_alpha;
    private static Color ColorOf(Brush b)=>((SolidColorBrush)b).Color;

    internal void Draw(TaskbarCanvas canvas,int width,int height)
    {
        if(root.ActualWidth<=0||root.ActualHeight<=0)return;
        _native=canvas;
        canvas.Begin(width,height,ColorOf(Theme.Bar));
        try{Render(width/root.ActualWidth);}
        finally{_native=null;canvas.End();}
    }

    internal static void DrawFallback(TaskbarSurface bar,DrawingContext dc)
    {
        var paint=new TaskbarPainter(bar){_dc=dc};
        paint.Render(1);
    }

    private void Render(double dpi)
    {
        Buttons=TextRuns=0;
        _scale=root.Density*dpi;_alpha=1;
        double width=root.ActualWidth*dpi,height=root.ActualHeight*dpi;
        Fill(new Rect(0,0,width,height),Theme.Bar);
        Fill(new Rect(0,root.Top?height-1:0,width,1),Theme.BarAlt);
        foreach(var item in root.Display)
        {
            var r=item.Bounds;
            r.Scale(dpi,dpi);
            Draw(item,r);
        }
        if(root.Dragging && root.Pressed is {} source)
        {
            if(root.DropTarget is {} target)
            {
                double edge=(root.After?target.Bounds.Right:target.Bounds.Left)*dpi;
                Fill(new Rect(edge-_scale,height*.15,2*_scale,height*.7),Theme.BarAccent,1);
            }
            var r=source.Bounds;
            r.Scale(dpi,dpi);
            r.X=root.Pointer.X*dpi-r.Width*.5;
            r.Y=root.Pointer.Y*dpi-r.Height*.5;
            Draw(source,r,true);
        }
    }

    private void Draw(BarItem item,Rect r,bool shadow=false)
    {
        Buttons++;
        _alpha=shadow?.8:item.IsEnabled?1:.46;
        if(item.Active||shadow)Fill(r,Theme.BarAlt,9);
        if(root.Hover==item && item.IsEnabled)
            Fill(r,root.Pressed==item?Theme.BarAlt:Brushes.White,9,root.Pressed==item?.72:.14);
        if(root.IsKeyboardFocused&&root.FocusItem==item)Fill(r,Theme.BarAccent,8,1,true);
        double cx=r.Left+r.Width/2,cy=r.Top+r.Height/2;
        Rect Centred(double x,double y,double w,double h)=>new(x-w*_scale/2,y-h*_scale/2,w*_scale,h*_scale);
        if(item.Tag is "date" or "notifications-clock")
        {
            bool bell=item.Tag=="notifications-clock";
            if(bell && item.LabelVisible)cx-=17*_scale;
            bool date=(!bell||item.LabelVisible) && root.ActualWidth/root.Density>=400;
            Text(Centred(cx,cy+(date?-7:bell&&!item.LabelVisible?-10:0)*_scale,54,20),item.Label,date?14:12,Theme.BarInk);
            if(date)Text(Centred(cx,cy+9*_scale,55,16),item.Detail,11,Theme.BarMuted);
            if(!bell)return;
            cx=item.LabelVisible?r.Right-19*_scale:cx;
            if(!item.LabelVisible)cy+=8*_scale;
            Text(Centred(cx,cy,23,22),"\uEA8F",18,Theme.BarInk,true);
        }
        else
        {
            var ink=item.Ink??Theme.BarInk;
            if(item.LabelVisible)cx-=item.LabelWidth*_scale/2;
            if(item.Icon is BitmapSource bitmap)
            {
                double iconSize=item.Tag=="search" && !item.Running?28:root.Shell?26:24;
                var icon=Centred(cx,cy,iconSize,iconSize);
                if(_native!=null)_native.Icon(bitmap,icon,_alpha);
                else _dc!.DrawImage(bitmap,icon);
            }
            else if(item.Glyph.Length>0)
            {
                if(item.Tag=="daybreak-tray"&&item.LabelVisible)
                {
                    Text(Centred(cx-5*_scale,cy,19,21),"\uE70E",14,ink,true);
                    Text(Centred(cx+14*_scale,cy,21,23),"\uE774",17,ink,true);
                    Text(Centred(cx+33*_scale,cy,21,23),"\uE767",17,ink,true);
                }
                else Text(Centred(cx,cy,31,30),item.Glyph,20,ink,true);
            }
            else Text(Centred(cx,cy,30,30),item.Detail,17,ink);
            if(item.LabelVisible && item.Tag!="daybreak-tray")
                Text(Centred(cx+(item.Width+item.LabelWidth)*_scale/2-3*_scale,cy,item.LabelWidth,26),
                    item.Label,14,Theme.BarInk);
        }
        if(item.Running)
        {
            double length=item.Active?22:item.Minimised?5:9;
            Fill(Centred(r.Left+r.Width/2,r.Bottom-3*_scale,length,3),item.Active?Theme.BarAccent:Theme.BarMuted,
                1.5,item.Active?1:item.Minimised?.45:.78);
        }
        if(item.Pinned)Text(Centred(r.Left+6*_scale,r.Top+7*_scale,13,14),"\uE718",10,Theme.BarCool,true);
        if(item.Progress is double amount)
        {
            var line=Centred(cx,r.Bottom-4*_scale,Math.Max(10,r.Width/_scale-10),4);
            Fill(line,Theme.BarMuted,2,.6);
            line.Width=Math.Max(3*_scale,line.Width*Math.Clamp(amount,0,1));
            Fill(line,Theme.BarAccent,2);
        }
        if(item.Badge.Length>0)
        {
            double width=Math.Max(16,6*item.Badge.Length+6);
            var badge=Centred(r.Right-width*_scale/2,r.Top+11*_scale,width,16);
            Fill(badge,item.Tag.StartsWith("notifications",StringComparison.Ordinal)?Theme.BarAccent:Theme.BarCool,8);
            Text(badge,item.Badge,10,Theme.Bar);
        }
    }

    private void Fill(Rect r,Brush color,double radius=0,double opacity=1,bool outline=false)
    {
        if(_native!=null)
        {
            _native.Fill(r,ColorOf(color),radius*_scale,opacity*_alpha,outline?2*_scale:0);
            return;
        }
        _dc!.PushOpacity(opacity*_alpha);
        _dc.DrawRoundedRectangle(outline?null:color,outline?new Pen(color,2*_scale):null,r,radius*_scale,radius*_scale);
        _dc.Pop();
    }
    private void Text(Rect r,string value,double size,Brush color,bool glyph=false)
    {
        if(value.Length==0)return;
        TextRuns++;
        string family=glyph?"Segoe Fluent Icons":"Segoe UI";
        if(_native!=null){_native.Text(r,value,family,glyph?400:600,size*_scale,ColorOf(color),_alpha);return;}
        var font=new Typeface(new FontFamily(family),FontStyles.Normal,glyph?FontWeights.Normal:FontWeights.SemiBold,FontStretches.Normal);
        var text=new FormattedText(value,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,font,size*_scale,color,
            VisualTreeHelper.GetDpi(root).PixelsPerDip){MaxTextWidth=r.Width,MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis,TextAlignment=TextAlignment.Center};
        _dc!.PushOpacity(_alpha);
        _dc.DrawText(text,new Point(r.Left,r.Top+(r.Height-text.Height)/2));
        _dc.Pop();
    }
}
