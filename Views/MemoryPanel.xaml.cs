using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class MemoryPanel : UserControl
{
    private const double MiB=1024*1024;
    private readonly MemoryHistory _history=new();
    internal MemoryReading? Last {get;private set;}
    public MemoryPanel() => InitializeComponent();
    private static string Size(long? n)=>n.HasValue?$"{n/MiB:N2} MiB":"—";

    private static void SetRow(MemoryFootprint? value,TextBlock personal,TextBlock shared,TextBlock working,TextBlock commit)
    {
        static string Number(long? bytes)=>bytes.HasValue?$"{bytes/MiB:N2}":"—";
        personal.Text=Number(value?.Private);
        shared.Text=Number(value?.Shareable);
        working.Text=Number(value?.Resident);
        commit.Text=Number(value?.Commit);
    }

    private void Restart(object sender,RoutedEventArgs e)
    {
        _history.Reset();
        Refresh();
    }
    internal void Refresh()
    {
        using var scope=DaybreakCpu.Measure(CpuArea.Diagnostics);
        var reading=DaybreakMemory.Read();
        Last=reading;
        _history.Add(reading);
        Ram.Text=Size(reading.Private);
        Change.Text=_history.Change is long d ? $"{d/MiB:+0.00;-0.00;0.00} MiB":"—";
        Peak.Text=Size(_history.Peak);
        Renderer.Text=NativeTaskbar.Status+"\n"+StartCanvas.Status;
        Renderer.ToolTip="Start estimates four bytes per buffered pixel. Graphics buffers and private process memory can overlap.";
        var first=_history.First!;
        var duration=TimeSpan.FromMilliseconds(reading.At-first.At);
        string count=_history.Count==1?"1 sample":$"{_history.Count} samples";
        Period.Text=$"Baseline {duration.TotalSeconds:N0} s ago   ·   Chart shows {count}   ·   {DateTime.Now:HH:mm:ss}";
        Total.Text="Combined private commit  "+Size(reading.Commit);
        Guard.Text=reading.Helper??"No recovery helper";
        Desktop.ToolTip=$"PID {Environment.ProcessId} · Peak working set {Size(reading.Desktop?.PeakResident)}";
        Guard.ToolTip=reading.Helper==null?"Active only in a supervised session.":
            $"PID {reading.HelperId} · Peak working set {Size(reading.Recovery?.PeakResident)}";
        SetRow(reading.Desktop,DPrivate,DShared,DSet,DCommit);
        SetRow(reading.Recovery,GPrivate,GShared,GSet,GCommit);
        Heap.Text=Size(reading.Heap);
        Rate.Text=_history.Rate is double rate?$"{rate/MiB:N2} MiB/s":"—";
        Gc.Text=reading.CollectionIndex==0?"—":Size(reading.GcCommit);
        int Cycles(int i)=>reading.Collections[i]-first.Collections[i];
        Collections.Text=$"Collections since baseline    Gen 0   {Cycles(0)}      Gen 1   {Cycles(1)}      Gen 2   {Cycles(2)}";
        var sizes=reading.Generations;
        Distribution.Text=reading.CollectionIndex==0?"Waiting for a natural garbage collection.":
            $"After last collection    Gen 0  {Size(sizes[0])}    Gen 1  {Size(sizes[1])}    Gen 2  {Size(sizes[2])}\n"+
            $"Large objects  {Size(sizes[3])}    Pinned heap  {Size(sizes[4])}    Fragmentation  {Size(reading.Fragmented)}";
        Details.Text=$"Allocated since baseline  {Size(reading.Allocated-first.Allocated)}. Short-lived allocations count too. Managed memory is already included in desktop totals.";
        Draw();
    }

    private void ResizePlot(object sender,SizeChangedEventArgs e)=>Draw();
    private void Draw()
    {
        int count=_history.Count;
        double width=Plot.ActualWidth,height=Plot.ActualHeight;
        if(width<1 || height<4)return;
        long min=long.MaxValue,max=0;
        for(int i=0;i<count;i++)
            if(_history[i].Private is long value){min=Math.Min(min,value);max=Math.Max(max,value);}
        bool empty=count<2||min==long.MaxValue;
        Waiting.Visibility=empty?Visibility.Visible:Visibility.Collapsed;
        if(empty){Trend.Data=null;Low.Text=High.Text="";return;}
        long pad=Math.Max(524288,(max-min)/8);
        min=Math.Max(0,min-pad);max+=pad;
        High.Text=Size(max);Low.Text=Size(min);
        var graph=new StreamGeometry();
        using(var pen=graph.Open())
        {
            bool start=true;
            long at=_history[0].At,range=Math.Max(1,_history[count-1].At-at);
            for(int i=0;i<count;i++)
            {
                var item=_history[i];
                if(item.Private is not long value){start=true;continue;}
                Point p=new(width*(item.At-at)/range,1+(height-2)*(max-value)/(max-min));
                if(start)pen.BeginFigure(p,false,false);
                else pen.LineTo(p,true,false);
                start=false;
            }
        }
        graph.Freeze();
        Trend.Data=graph;
    }
}
