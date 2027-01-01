using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Daybreak;

internal sealed partial class ControlCentre
{
    private readonly ThermalHistory _thermal=new();
    private byte[]? _reference, _draft;
    private bool _gpuDraft;
    private void ClearHistory(object sender,RoutedEventArgs e)
    {
        if(!ClearJournal())return;
        _thermal.Samples.Clear();
        PlotHistory();
    }
    private void HistorySize(object sender,SizeChangedEventArgs e)=>PlotHistory();

    private void PlotHistory()
    {
        if(HistoryPlot==null || !HistoryPlot.IsVisible)return;
        var samples=PlotSamples();
        HistoryPlot.Children.Clear();
        double width=HistoryPlot.ActualWidth-12,height=HistoryPlot.ActualHeight-10;
        if(width<=0 || height<=0)return;
        if(samples.Count==0)
        {
            CpuPeak.Text=GpuPeak.Text="";
            TimeSpanLabel.Text="Waiting for a temperature reading";
            return;
        }
        var span=samples[^1].Time-samples[0].Time;
        double seconds=Math.Max(_dayView?600:60,span.TotalSeconds);
        TimeSpanLabel.Text=samples.Count==1 ? (_dayView?"First minute":"First reading · sampling every 10 s") :
            _dayView ? $"{samples.Count} minutes · {samples[0].Time.LocalDateTime:HH:mm} – {samples[^1].Time.LocalDateTime:HH:mm}" :
            $"{samples.Count} samples · {samples[0].Time.LocalDateTime:HH:mm:ss} – {samples[^1].Time.LocalDateTime:HH:mm:ss}";
        foreach(int level in new[]{25,50,75,100})
        {
            double y=5+height*(1-level/125d);
            HistoryPlot.Children.Add(new Line{X1=6,X2=6+width,Y1=y,Y2=y,Stroke=Theme.Line,StrokeThickness=1});
        }
        string Series(Func<ThermalHistory.Point,int?> value,Brush colour)
        {
            Polyline? line=null;
            DateTimeOffset prior=default;
            int? peak=null;
            foreach(var sample in samples)
            {
                if(value(sample) is not int t){line=null;continue;}
                peak=Math.Max(peak??t,t);
                double x=6+width*(1-(samples[^1].Time-sample.Time).TotalSeconds/seconds);
                double y=5+height*(1-t/125d);
                bool connect=line!=null && (sample.Time-prior).TotalSeconds<(_dayView?90:25);
                if(!connect)
                {
                    line=new Polyline { Stroke=colour,StrokeThickness=2,StrokeLineJoin=PenLineJoin.Round };
                    HistoryPlot.Children.Add(line);
                }
                line!.Points.Add(new(x,y));
                if(!connect || sample==samples[^1])
                {
                    var dot=new Ellipse{Width=6,Height=6,Fill=colour};
                    Canvas.SetLeft(dot,x-3);Canvas.SetTop(dot,y-3);HistoryPlot.Children.Add(dot);
                }
                prior=sample.Time;
            }
            return peak is null ? "—" : $"{peak} °C";
        }
        CpuPeak.Text="CPU peak  "+Series(s=>s.Cpu,Theme.Accent);
        GpuPeak.Text="GPU peak  "+Series(s=>s.Gpu,Theme.Ink);
        AutomationProperties.SetName(HistoryPlot,$"{CpuPeak.Text}. {GpuPeak.Text}. {TimeSpanLabel.Text}");
    }

    private LaptopRequest DockRequest()=>new(_lastLaptop?.Native?.DockActive==true ?
        LaptopOperation.Deactivate : LaptopOperation.Activate);
    private void AdvancedControls(LaptopReport report)
    {
        var r=report.Native;
        Tuning.Visibility=r?.Tuning!=null ? DirectControls.Visibility : Visibility.Collapsed;
        XgSwitch.Visibility=r?.OriginalDock==true ? DirectControls.Visibility : Visibility.Collapsed;
        if(r==null)return;
        _thermal.Add(DateTimeOffset.UtcNow,r.Cpu,r.Gpu);
        PlotHistory();
        XgSwitch.Content=r.DockActive==true ? "Review deactivation" : "Review activation";
        var dockReason=AsusLaptop.CheckRequest(report,DockRequest());
        DockGate.Text=XgSwitch.Visibility==Visibility.Visible ? dockReason??"Confirm all GPU work has stopped before switching." : "";
        XgSwitch.IsEnabled=dockReason==null;
        if(r.Tuning is not {} t || Tuning.Visibility!=Visibility.Visible)return;
        static string Watt(int? v)=>v is >0 and <=100 ? $"{v} W" : "Unavailable";
        PowerReadback.Text=$"Reported sustained   {Watt(t.Sustained)}   ·   Boost   {Watt(t.Boost)}";
        TuningGate.Text=report.Helper||report.Armoury ? "Draft only. Another controller is running." :
            "Experimental. Review each change. Nothing is applied at startup.";
        if(_reference==null)LoadCurve();
        CheckDraft();
    }
    private LaptopRequest FanRequest()=>new(_gpuDraft?LaptopOperation.GpuCurve:LaptopOperation.CpuCurve,
        _reference?.ToArray(),_draft?.ToArray());
    private LaptopRequest PowerRequest()=>new(LaptopOperation.Power,Watts:(int)SustainedDraft.Value,Boost:(int)BoostDraft.Value);

    private void SaveCurve(object sender,RoutedEventArgs e)
    {
        if(!CanSaveModes || _draft==null || _reference==null || !AsusLaptop.ValidTable(_draft,_reference))return;
        var target=ModeDraft.CurveTarget(_presets,_selectedPreset);
        string channel=_gpuDraft?"GPU":"CPU";
        var edited=ModeDraft.WithCurve(target,_gpuDraft,_draft,_reference) with {LastEditor=channel};
        double sustained=SustainedDraft.Value,boost=BoostDraft.Value;
        if(!SaveMode(edited))
        {
            CurveStatus.Text="Save failed. Check profile names, the 12-profile limit and local file access.";
            return;
        }
        SustainedDraft.Value=sustained;
        BoostDraft.Value=boost;
        CurveStatus.Text=$"Saved {channel} curve to {target.Name}, the default for {target.ModeName}. Hardware unchanged.";
    }

    private void CheckDraft()
    {
        var target=ModeDraft.CurveTarget(_presets,_selectedPreset);
        SaveFan.Content=$"Save {(_gpuDraft?"GPU":"CPU")} curve to {target.Name}";
        SaveFan.IsEnabled=CanSaveModes && _reference!=null && AsusLaptop.ValidTable(_draft,_reference);
        if(_lastLaptop==null || _draft==null)
        {
            SendFan.IsEnabled=false;
            FanNote.Text="No usable reference curve.";
        }
        else
        {
            string? issue=AsusLaptop.CheckRequest(_lastLaptop,FanRequest());
            SendFan.IsEnabled=issue==null && !_draft.SequenceEqual(_reference!);
            FanNote.Text=issue??(SendFan.IsEnabled ? "Draft ready for review." : "Showing the reference curve.");
        }
        if(_lastLaptop==null)return;
        var reason=AsusLaptop.CheckRequest(_lastLaptop,PowerRequest());
        SendPower.IsEnabled=reason==null;
        SendPower.ToolTip=reason??"Review both limits";
        ToolTipService.SetShowOnDisabled(SendPower,true);
    }
    private void PickCurve(object sender,RoutedEventArgs e)
    {
        if(_gpuDraft==(sender==EditGpu))return;
        if(_draft!=null && !_draft.SequenceEqual(LaptopPreset.Map(_gpuDraft?_selectedPreset?.Gpu:_selectedPreset?.Cpu,_reference)??_reference!) &&
            MessageBox.Show(this,"Discard this draft and switch fans?","Laptop Control",MessageBoxButton.YesNo,
                MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        _gpuDraft=sender==EditGpu;
        LoadCurve();
    }
    private void ReloadCurve(object sender,RoutedEventArgs e)=>LoadCurve();

    private void LoadCurve()
    {
        var t=_lastLaptop?.Native?.Tuning;
        var table=_gpuDraft?t?.Gpu:t?.Cpu;
        _reference=AsusLaptop.ValidTable(table) ? table!.ToArray() : null;
        _draft=LaptopPreset.Map(_gpuDraft?_selectedPreset?.Gpu:_selectedPreset?.Cpu,_reference)??_reference?.ToArray();
        EditCpu.Background=_gpuDraft?Theme.Soft:Theme.Hover;
        EditGpu.Background=_gpuDraft?Theme.Hover:Theme.Soft;
        CurveStatus.Text=_selectedPreset?.Preferred==true ? $"Default for {_selectedPreset.ModeName} · {_selectedPreset.Name}" : "";
        FanPoints.Children.Clear();
        if(_reference!=null && _draft is {} draft)
        foreach(var group in Enumerable.Range(0,8).GroupBy(i=>draft[i]))
        {
            int floor=_reference[group.First()+8];
            var row=new DockPanel{Margin=new Thickness(0,3,0,3)};
            var value=new TextBlock{Width=54,TextAlignment=TextAlignment.Right,Text=$"{draft[group.First()+8]}%"};
            DockPanel.SetDock(value,Dock.Right);
            row.Children.Add(value);
            row.Children.Add(new TextBlock{Text=$"{group.Key} °C",Width=64});
            var slider=new Slider{Style=(Style)FindResource("Level"),Minimum=0,Maximum=100,Value=draft[group.First()+8],TickFrequency=1,IsSnapToTickEnabled=true,
                ToolTip=$"Reference {floor}%"};
            AutomationProperties.SetName(slider,$"Fan duty at {group.Key} degrees Celsius, percent");
            slider.ValueChanged+=(_,_)=>{
                if(slider.Value<floor){slider.Value=floor;return;}
                foreach(int i in group)draft[i+8]=(byte)slider.Value;
                CurveStatus.Text="Unsaved changes";
                value.Text=$"{slider.Value:0}%";
                CheckDraft();
            };
            row.Children.Add(slider);FanPoints.Children.Add(row);
        }
        CheckDraft();
    }

    private void SwitchDock(object sender,RoutedEventArgs e)=>Review(DockRequest());
    private void ReviewFan(object sender,RoutedEventArgs e)=>Review(FanRequest());
    private void ReviewPower(object sender,RoutedEventArgs e)=>Review(PowerRequest());

    private async void Review(LaptopRequest request)
    {
        if(_writing || _session==null || !LaptopPage.IsVisible || _lastLaptop==null ||
            AsusLaptop.CheckRequest(_lastLaptop,request)!=null)return;
        var token=_session.Token;
        string prompt=request.Operation switch
        {
            LaptopOperation.Activate=>"Activate XG Mobile? Save work first. Keep the dock locked and connected. Displays may briefly go blank.",
            LaptopOperation.Deactivate=>"Deactivate XG Mobile? Save work, stop GPU workloads and close apps using the dock first. Daybreak cannot verify every app is idle. Leave the cable locked until the connector light turns white.",
            LaptopOperation.Power=>$"Apply {request.Watts} W sustained and {request.Boost} W boost? These are separate firmware requests. One may succeed without the other. Previous limits may be unavailable for rollback.",
            _=>$"Apply the {(_gpuDraft?"GPU":"CPU")} laptop fan curve?\n\n"+
                string.Join("\n",Enumerable.Range(0,8).Select(i=>$"{request.Curve![i]} °C    {request.Baseline![8+i]}% → {request.Curve[8+i]}%"))
        };
        var output=request.Dock?DockOutcome:TuneOutcome;
        _writing=true;
        LockPage(true);
        try
        {
            if(MessageBox.Show(this,prompt+"\n\nThis change may persist after closing Daybreak. Continue?",
                "Laptop Control",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            output.Visibility=Visibility.Visible;
            output.Text=request.Dock?"Checking transition. Keep the cable connected…":"Rechecking hardware…";
            var outcome=await Task.Run(()=>AsusLaptop.ApplyAdvanced(request,token),token);
            if(!token.IsCancellationRequested)output.Text=outcome;
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {output.Text=request.Dock?"Unable to verify. Leave the dock connected.":"Unable to verify. Check the firmware settings.";}
        finally
        {
            _writing=false;
            LockPage(false);
            if(!token.IsCancellationRequested)RefreshLaptop();
        }
    }
}
