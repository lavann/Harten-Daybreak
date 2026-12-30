using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

// One element holds an app's icon, pin, count and running indicator. Its
// parent remains the keyboard, tooltip, automation and jump-list target.
internal sealed class TaskbarTile : FrameworkElement
{
    private ImageSource? _icon;
    private string _fallback="",_count="";
    private bool _active,_minimised,_running,_pinned;
    private readonly bool _shell;
    internal TaskbarTile(bool shell=false)
    {
        _shell=shell;
        Width=shell?34:46;
        Height=shell?43:38;
        HorizontalAlignment=HorizontalAlignment.Center;
        VerticalAlignment=VerticalAlignment.Center;
        RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality);
    }
    internal void Set(ImageSource? icon,string initial,bool active,bool minimised,int total)
    {
        _icon=icon;
        _fallback=initial;
        _active=active;
        _minimised=minimised;
        _running=total>0;
        _count=total>1?(total>99?"99+":total.ToString(CultureInfo.InvariantCulture)):"";
        InvalidateVisual();
    }
    internal void Pin(bool pinned){if(_pinned==pinned)return;_pinned=pinned;InvalidateVisual();}
    internal void Icon(ImageSource source){_icon=source;InvalidateVisual();}

    protected override void OnRender(DrawingContext dc)
    {
        // Retain a hit area and a lightweight fallback for drag feedback,
        // high contrast and devices where Direct2D couldn't open a target.
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        Paint(null,dc,new Rect(RenderSize),1,1);
    }
    internal void Paint(TaskbarCanvas? native,DrawingContext? fallback,Rect bounds,double scale,double opacity)
    {
        var size=_shell?26:24;
        Rect Box(double x,double y,double w,double h)=>new(bounds.X+scale*x,bounds.Y+scale*y,w*scale,h*scale);
        void Label(Rect r,string text,double points,Brush ink,bool glyph=false)
        {
            string family=glyph?"Segoe Fluent Icons":"Segoe UI";
            if(native!=null)native.Text(r,text,family,glyph?400:600,points*scale,((SolidColorBrush)ink).Color,opacity);
            else
            {
                var font=new Typeface(new FontFamily(family),FontStyles.Normal,glyph?FontWeights.Normal:FontWeights.SemiBold,FontStretches.Normal);
                var label=new FormattedText(text,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,font,points,ink,VisualTreeHelper.GetDpi(this).PixelsPerDip);
                fallback!.DrawText(label,new Point(r.Left+(r.Width-label.Width)/2,r.Top+(r.Height-label.Height)/2));
            }
        }
        void Pill(Rect r,Brush ink,double radius,double alpha=1)
        {
            if(native!=null)native.Fill(r,((SolidColorBrush)ink).Color,radius*scale,alpha*opacity);
            else
            {
                fallback!.PushOpacity(alpha);
                fallback.DrawRoundedRectangle(ink,null,r,radius,radius);
                fallback.Pop();
            }
        }
        var icon=Box((Width-size)/2,(Height-size)/2,size,size);
        if(native!=null && _icon is BitmapSource source)native.Icon(source,icon,opacity);
        else if(fallback!=null&&_icon!=null)fallback.DrawImage(_icon,icon);
        else Label(icon,_fallback,_shell?21:17,_shell?Theme.BarCool:Theme.BarInk,_shell);
        if(_running)
        {
            double length=_active?22:_minimised?5:9;
            Pill(Box((Width-length)/2,Height-3,length,3),_active?Theme.BarAccent:Theme.BarMuted,1.5,
                _active?1:_minimised?.45:.78);
        }
        if(_pinned)Label(Box(0,0,11,11),"\uE718",10,Theme.BarCool,true);
        if(_count.Length>0)
        {
            double w=Math.Max(16,_count.Length*6+5);
            Rect badge=Box(Width-w,0,w,16);
            Pill(badge,Theme.BarCool,8);
            Label(badge,_count,10,Theme.Bar);
        }
    }
}
