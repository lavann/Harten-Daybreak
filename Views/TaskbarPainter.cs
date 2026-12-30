using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Path=System.Windows.Shapes.Path;

namespace Daybreak;

// Use the command anchors' actual arranged bounds, including the scroll
// viewport, appbar density and monitor DPI. No copied window titles or extra
// window inventory. Both desktops draw through this one Direct2D traversal.
internal sealed class TaskbarPainter(Window host,FrameworkElement root)
{
    private sealed record Outline(Geometry Geometry,Size Size,PathGeometry Lines);
    private readonly ConditionalWeakTable<Path,Outline> _paths=new();
    private TaskbarCanvas _canvas=null!;
    private double _sx,_sy;
    private static Color Ink(Brush? brush)=>brush is SolidColorBrush b?b.Color:Colors.Transparent;
    internal int Buttons {get;private set;}
    internal int TextRuns {get;private set;}

    internal void Draw(TaskbarCanvas canvas,int width,int height)
    {
        _canvas=canvas;
        Buttons=TextRuns=0;
        _sx=width/host.ActualWidth;
        _sy=height/host.ActualHeight;
        canvas.Begin(width,height,Ink(Theme.Bar));
        try{DrawElement(root,1,new Rect(0,0,width,height));}
        finally{canvas.End();}
    }

    private void DrawElement(UIElement node,double opacity,Rect clip)
    {
        if(!node.IsVisible || node.RenderSize.Width<=0 || node.RenderSize.Height<=0)return;
        if(node!=root)opacity*=node.Opacity;
        if(opacity<=0)return;
        var visual=node.TransformToAncestor(host);
        var bounds=visual.TransformBounds(new Rect(node.RenderSize));
        bounds.Scale(_sx,_sy);
        if(!bounds.IntersectsWith(clip))return;
        double scale=bounds.Height/node.RenderSize.Height;
        switch(node)
        {
            case TaskbarTile tile:
                tile.Paint(_canvas,null,bounds,scale,opacity);
                return;
            case Button b:
                Buttons++;
                _canvas.Fill(bounds,Ink(b.Background),9*scale,opacity);
                if(b.IsEnabled && (b.IsMouseOver||b.IsPressed))
                    _canvas.Fill(bounds,b.IsPressed?Color.FromArgb(52,0,33,38):Color.FromArgb(40,255,255,255),9*scale,opacity);
                if(b.IsKeyboardFocused)
                {
                    var ring=bounds;ring.Inflate(-scale,-scale);
                    _canvas.Fill(ring,Ink(Theme.BarAccent),8*scale,1,2*scale);
                }
                if(b.Content is UIElement content && content.IsDescendantOf(host))
                    DrawElement(content,opacity,clip);
                else if(b.Content is string label)
                    _canvas.Text(bounds,label,"Segoe UI",600,b.FontSize*scale,Ink(b.Foreground),opacity);
                return;
            case ScrollViewer scroll when scroll.Content is UIElement children:
                var area=Rect.Intersect(clip,bounds);
                if(!area.IsEmpty && children.IsDescendantOf(host))
                {
                    _canvas.Push(area);
                    try{DrawElement(children,opacity,area);}
                    finally{_canvas.Pop();}
                }
                return;
            case Border border:
                _canvas.Fill(bounds,Ink(border.Background),border.CornerRadius.TopLeft*scale,opacity);
                if(border==root)
                {
                    var line=border.BorderThickness;
                    if(line.Top>0||line.Bottom>0)
                        _canvas.Fill(new Rect(0,line.Top>0?0:Math.Max(0,bounds.Bottom-1),host.ActualWidth*_sx,1),
                            Ink(border.BorderBrush),0,opacity);
                }
                if(border.Child is {} child)DrawElement(child,opacity,clip);
                return;
            case Panel panel:
                _canvas.Fill(bounds,Ink(panel.Background),0,opacity);
                foreach(UIElement item in panel.Children)DrawElement(item,opacity,clip);
                return;
            case TextBlock t when t.Text.Length>0:
                bool symbol=t.FontFamily.Source.Contains("Icons",StringComparison.OrdinalIgnoreCase) ||
                    t.FontFamily.Source.Contains("MDL2",StringComparison.OrdinalIgnoreCase);
                string family=symbol?"Segoe Fluent Icons":"Segoe UI";
                TextRuns++;
                // Allow for small differences between WPF display metrics and DirectWrite.
                bounds.Inflate(2*scale,2*scale);
                _canvas.Text(bounds,t.Text,family,t.FontWeight.ToOpenTypeWeight(),t.FontSize*scale,Ink(t.Foreground),opacity);
                return;
            case Image {Source:BitmapSource bitmap}:
                double ratio=Math.Min(bounds.Width/bitmap.PixelWidth,bounds.Height/bitmap.PixelHeight);
                double w=ratio*bitmap.PixelWidth,h=ratio*bitmap.PixelHeight;
                _canvas.Icon(bitmap,new Rect(bounds.Left+(bounds.Width-w)/2,bounds.Top+(bounds.Height-h)/2,w,h),opacity);
                return;
            case Path path when path.Data!=null:
                if(!_paths.TryGetValue(path,out var shape)||shape.Geometry!=path.Data||shape.Size!=path.RenderSize)
                {
                    shape=new(path.Data,path.RenderSize,path.RenderedGeometry.GetFlattenedPathGeometry(.25,ToleranceType.Absolute));
                    _paths.Remove(path);
                    _paths.Add(path,shape);
                }
                Point Map(Point p)
                {
                    var actual=visual.Transform(shape.Lines.Transform?.Transform(p)??p);
                    return new(actual.X*_sx,actual.Y*_sy);
                }
                foreach(var figure in shape.Lines.Figures)
                {
                    var start=Map(figure.StartPoint);
                    var previous=start;
                    void Stroke(Point point)
                    {
                        _canvas.Line(previous,point,Ink(path.Stroke),path.StrokeThickness*scale,opacity);
                        previous=point;
                    }
                    foreach(var segment in figure.Segments)
                    {
                        if(segment is LineSegment lineSegment)Stroke(Map(lineSegment.Point));
                        else if(segment is PolyLineSegment poly)
                            foreach(var point in poly.Points)Stroke(Map(point));
                    }
                    if(figure.IsClosed)Stroke(start);
                }
                return;
        }
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            if(VisualTreeHelper.GetChild(node,i) is UIElement inner)DrawElement(inner,opacity,clip);
    }
}
