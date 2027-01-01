using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Daybreak;

// Capture the canvas, not a marker. Markers are redrawn during a drag.
internal sealed class FanChart : Canvas
{
    private readonly AsusTuning _basis;
    private readonly Action<bool,byte[]> _change;
    private readonly Action<string> _describe;
    private byte[]? _cpu,_gpu;
    private bool _editingGpu;
    private int _index;
    private double _offset;
    private double WidthPx=>ActualWidth-74;
    private double HeightPx=>ActualHeight-48;
    private byte[]? Table=>_editingGpu?_gpu:_cpu;
    private byte[]? Floor=>_editingGpu?_basis.Gpu:_basis.Cpu;
    private string Channel=>_editingGpu?"GPU":"CPU";
    private int _min,_max;
    private double X(int t)=>48+(t-_min)*WidthPx/(_max-_min);
    private double Y(int percent)=>17+(100-percent)*HeightPx/100;

    internal FanChart(AsusTuning basis,Action<bool,byte[]> change,Action<string> describe)
    {
        _basis=basis;_change=change;_describe=describe;
        Height=222;Margin=new(0,8,0,6);Background=Theme.Surface;Focusable=true;
        ClipToBounds=true;
        SizeChanged+=(_,_)=>Draw();
        GotKeyboardFocus+=(_,_)=>Draw();
        LostKeyboardFocus+=(_,_)=>Draw();
        LostMouseCapture+=(_,_)=>Cursor=Cursors.Arrow;
        AutomationProperties.SetHelpText(this,"Left and right select points. Up and down adjust duty. Shift changes by five percent.");
    }

    internal void Display(byte[]? cpu,byte[]? gpu,bool editGpu)
    {
        if(_editingGpu!=editGpu)_index=0;
        _cpu=cpu;_gpu=gpu;_editingGpu=editGpu;
        if(Table!=null)_index=ModeDraft.Range(Table,Floor!,_index).First;
        Draw();
    }

    private void Draw()
    {
        Children.Clear();
        if(WidthPx<=0 || HeightPx<=0)return;
        var tables=new[]{_cpu,_gpu}.OfType<byte[]>().ToArray();
        if(tables.Length==0){_describe("Fan tables unavailable.");return;}
        _min=tables.Min(t=>t[0])/10*10;
        _max=(tables.Max(t=>t[7])+9)/10*10;
        void Put(UIElement element,double x,double y)
        {
            SetLeft(element,x);SetTop(element,y);Children.Add(element);
        }
        void Tick(string label,double x,double y)=>Put(new TextBlock{Text=label,FontSize=11,Foreground=Theme.Muted},x,y);
        for(int n=0;n<=100;n+=25)
        {
            Children.Add(new Line{X1=48,X2=48+WidthPx,Y1=Y(n),Y2=Y(n),Stroke=Theme.Line,StrokeThickness=1});
            Tick($"{n}%",7,Y(n)-8);
        }
        int step=_max-_min>50 && WidthPx<390?20:10;
        for(int t=_min;t<=_max;t+=step)Tick($"{t}°C",X(t)-13,Y(0)+7);
        void Series(bool gpu)
        {
            var table=gpu?_gpu:_cpu;
            if(table==null)return;
            bool active=gpu==_editingGpu;
            var ink=gpu?Theme.Ink:Theme.Accent;
            var line=new Polyline{Stroke=ink,StrokeThickness=active?2.8:2,Opacity=active?1:.65,StrokeLineJoin=PenLineJoin.Round};
            if(gpu)line.StrokeDashArray=new DoubleCollection{3,2};
            Children.Add(line);
            foreach(int i in Enumerable.Range(0,8).DistinctBy(i=>table[i]))
            {
                double x=X(table[i]),y=Y(table[8+i]);
                line.Points.Add(new(x,y));
                double size=active?13:9;
                if(active && i==_index)
                    Put(new Ellipse{Width=23,Height=23,Stroke=ink,StrokeThickness=IsKeyboardFocused?2:1,Opacity=.8},x-11.5,y-11.5);
                var dot=new Ellipse{Width=size,Height=size,Fill=gpu?Theme.Surface:ink,Stroke=ink,StrokeThickness=2.5,
                    ToolTip=$"{(gpu?"GPU":"CPU")} · {table[i]} °C · {table[8+i]}%",Cursor=Cursors.SizeNS};
                Put(dot,x-size/2,y-size/2);
            }
        }
        Series(!_editingGpu);Series(_editingGpu);
        if(Table is {} selected && Floor is {} floor)
        {
            var range=ModeDraft.Range(selected,floor,_index);
            var caption=$"{Channel}   ·   {selected[_index]} °C   ·   {selected[_index+8]}% duty   ·   Range {range.Min}–{range.Max}%";
            _describe(caption);
            AutomationProperties.SetName(this,caption);
        }
    }

    internal Action<bool>? SelectChannel;
    internal bool Begin(Point point)
    {
        if(WidthPx<=0 || HeightPx<=0)return false;
        var nearest=double.MaxValue;
        int index=-1;
        bool channel=_editingGpu;
        foreach(bool gpu in new[]{_editingGpu,!_editingGpu})
        {
            var table=gpu?_gpu:_cpu;
            if(table==null)continue;
            for(int i=0;i<8;i++)
            {
                double dx=X(table[i])-point.X,dy=Y(table[i+8])-point.Y;
                double distance=dx*dx+dy*dy;
                if(distance<=14*14 && distance<nearest)
                {nearest=distance;index=i;channel=gpu;}
            }
        }
        if(index<0)return false;
        if(channel!=_editingGpu)SelectChannel?.Invoke(channel);
        if(channel!=_editingGpu || Table==null)return false;
        _index=index;
        _offset=point.Y-Y(Table[index+8]);
        Draw();
        return true;
    }
    internal void DragPoint(double y)
    {
        if(HeightPx>0)Adjust((int)Math.Round(100*(1-(y-_offset-17)/HeightPx)));
    }
    private void Adjust(int value)
    {
        if(Table is not {} table || Floor is not {} floor)return;
        var revised=ModeDraft.Move(table,floor,_index,value);
        if(!table.SequenceEqual(revised))_change(_editingGpu,revised);
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if(!Begin(e.GetPosition(this)))return;
        Focus();CaptureMouse();Cursor=Cursors.SizeNS;e.Handled=true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if(!IsMouseCaptured)return;
        if(e.LeftButton!=MouseButtonState.Pressed){ReleaseMouseCapture();return;}
        DragPoint(e.GetPosition(this).Y);e.Handled=true;
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if(!IsMouseCaptured)return;
        DragPoint(e.GetPosition(this).Y);ReleaseMouseCapture();e.Handled=true;
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if(Table is not {} table || Floor is not {} floor)return;
        var range=ModeDraft.Range(table,floor,_index);
        switch(e.Key)
        {
            case Key.Left:_index=ModeDraft.Range(table,floor,Math.Max(0,range.First-1)).First;Draw();break;
            case Key.Right:_index=Math.Min(7,range.Last+1);Draw();break;
            case Key.Up:case Key.Down:
                Adjust(table[_index+8]+(e.Key==Key.Up?1:-1)*(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?5:1));break;
            default:return;
        }
        e.Handled=true;
    }
}
