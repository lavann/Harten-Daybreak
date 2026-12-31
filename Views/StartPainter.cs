using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class StartSurface
{
    internal void Draw(StartCanvas? canvas,DrawingContext? dc,int width,int height)
    {
        if(ActualWidth<=0 || ActualHeight<=0)return;
        double scale=canvas==null?1:width/ActualWidth;
        static Color Ink(Brush b)=>((SolidColorBrush)b).Color;
        Rect Pixels(Rect rect){rect.Scale(scale,scale);return rect;}
        void Fill(Rect rect,Brush brush,double radius=0,bool outline=false)
        {
            if(rect.IsEmpty || rect.Width<=0 || rect.Height<=0)return;
            if(canvas!=null)canvas.Fill(Pixels(rect),Ink(brush),radius*scale,outline?scale*1.5:0);
            else dc!.DrawRoundedRectangle(outline?null:brush,outline?new Pen(brush,1.5):null,rect,radius,radius);
        }
        void Text(Rect r,string text,double size,Brush brush,bool center=false,bool glyph=false,int weight=400)
        {
            if(r.Width<1 || text.Length==0)return;
            var family=glyph?"Segoe Fluent Icons":"Segoe UI";
            if(canvas!=null){canvas.Text(Pixels(r),text,family,weight,size*scale,Ink(brush),leading:!center);return;}
            var font=new Typeface(new FontFamily(family),FontStyles.Normal,FontWeight.FromOpenTypeWeight(weight),FontStretches.Normal);
            var run=new FormattedText(text,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,font,size,brush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip){MaxTextWidth=r.Width,MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis,
                TextAlignment=center?TextAlignment.Center:TextAlignment.Left};
            dc!.DrawText(run,new Point(r.X,r.Y+(r.Height-run.Height)/2));
        }
        canvas?.Begin(width,height,Ink(Theme.Surface));
        _icons.Begin();
        try
        {
            for(int i=0;i<Items.Count;i++)
            {
                var full=_bounds[i];
                full.Y-=_offset;
                if(full.Top>=ActualHeight)break;
                if(full.Bottom<=0 || full.Width<4)continue;
                var row=Items[i];
                var r=Bounds(new(i));
                bool selected=Tabs?row.Key==_category:i==_selected;
                bool over=_hover?.Index==i;
                full.Inflate(Tiles?-2:-1,Tiles?-2:-1);
                if(selected || over || Tiles)
                    Fill(full,selected && Tabs?Theme.Accent:selected || over && Tiles?Theme.Hover:
                        over?Theme.Soft:Theme.Card,9);
                if(IsKeyboardFocused && i==_selected)
                {
                    var focus=Bounds(Current);
                    if(focus.Width>4){focus.Inflate(-2,-2);Fill(focus,Theme.Accent,8,true);}
                }
                if(Tabs)
                {
                    Text(full,row.Title,13,selected?Theme.AccentInk:Theme.Ink,true,weight:600);
                    continue;
                }
                double y=r.Y+r.Height/2;
                if(selected)Fill(new(full.X+2,y-14,3,28),Theme.Accent,1.5);
                if(r.Width>=42)
                {
                    var icon=new Rect(r.X+(Tiles?6:12),y-18,36,36);
                    if(!Tiles){Fill(icon,Theme.Card,9);Fill(icon,Theme.Line,9,true);}
                    if(row.AppIcon is {} key && _icons.Get(key) is {} image)
                    {
                        icon.Inflate(-6,-6);
                        if(canvas!=null)canvas.Icon(image,Pixels(icon));
                        else dc!.DrawImage(image,icon);
                    }
                    else Text(icon,row.Icon,18,Tiles?Theme.Accent:row.StatusInk,true,true);
                }
                double left=r.Left+(Tiles?44:58),right=r.Right-5;
                var badge=row.Badge;
                double badgeWidth=badge.Length*7+6;
                if(badge.Length!=0 && right-left-badgeWidth>=84)
                {
                    Text(new(right-badgeWidth,y-12,badgeWidth,24),badge,12,row.StatusInk,true,weight:600);
                    right-=badgeWidth+5;
                }
                if(right>left)
                {
                    double w=right-left,h=row.Excerpt==null?10:19;
                    Text(new(left,y-h-10,w,20),row.Title,14,row.Enabled?Theme.Ink:Theme.Muted,weight:600);
                    if(row.Excerpt is {} excerpt)Text(new(left,y-9,w,18),excerpt,12.5,Theme.Ink);
                    Text(new(left,y+h-9,w,18),row.Status.Length>0?row.Status:row.Detail,12,Theme.Muted);
                }
                void Button(StartPart part,string glyph,Brush brush)
                {
                    StartHit hit=new(i,part);
                    var b=Bounds(hit);
                    b.Y=y-17;b.Height=34;
                    if(_hover==hit)Fill(b,Theme.Soft,7);
                    Text(b,glyph,16,brush,true,true);
                }
                if(row.OptionsText.Length!=0)Button(StartPart.Options,"\uE712",Theme.Muted);
                if(row.PinIcon.Length!=0)Button(StartPart.Pin,row.PinIcon,row.PinInk);
            }
            Fill(Thumb,Theme.Muted,3);
        }
        finally{_icons.End();canvas?.End();}
    }
}
