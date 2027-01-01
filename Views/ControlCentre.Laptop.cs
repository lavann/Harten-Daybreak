using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Linq;

namespace Daybreak;

internal sealed partial class ControlCentre
{
    private LaptopModel? _laptop;
    private bool _wantLaptop, _samplingLaptop;
    private Task<LaptopModel?>? _detection;

    internal void ShowLaptop()
    {
        if (_laptop?.Portable==true) SelectPage(LaptopTab,new());
        else if (_laptop==null) _wantLaptop=true;
        else Report("Laptop hardware was not detected.");
    }

    private async void DetectLaptop()
    {
        if (_session==null || _inputs.IdentifyLaptop==null)return;
        var token=_session.Token;
        _detection ??= Task.Run(()=>Probe(_inputs.IdentifyLaptop));
        var model=await _detection;
        if (token.IsCancellationRequested)return;
        _laptop=model;
        if(model?.Portable!=true)
        {
            if(_wantLaptop) Report("Laptop hardware was not detected.");
            _wantLaptop=false;
            return;
        }
        LaptopTab.Visibility=Visibility.Visible;
        LaptopTitle.Text=model.Title;
        if(_wantLaptop)
        {
            _wantLaptop=false;
            SelectPage(LaptopTab,new());
        }
        else if(LaptopPage.IsVisible) RefreshLaptop();
    }

    private async void RefreshLaptop()
    {
        if (_session==null || _laptop is not {Portable:true} model || _samplingLaptop || _writing || !LaptopPage.IsVisible)return;
        var token=_session.Token;
        _samplingLaptop=true;
        if (HealthValue.Text.Length==0)
        {
            Updated.Text="Checking laptop…";
            Report("Reading local hardware status…");
        }
        try
        {
            var data=await Task.Run(()=>Probe(()=>LaptopControl.Read(model,token)));
            if(token.IsCancellationRequested || !LaptopPage.IsVisible || _writing)return;
            if(data==null)
            {
                Updated.Text="Reading unavailable";
                DirectControls.Visibility=XgCard.Visibility=ThermalCard.Visibility=Visibility.Collapsed;
                Tuning.Visibility=Visibility.Collapsed;
                _lastLaptop=null;
                Report("Couldn’t refresh laptop diagnostics. Try F5.",true);
                return;
            }
            PresentLaptop(data);
        }
        finally
        {
            _samplingLaptop=false;
            if(token.IsCancellationRequested && _session!=null && LaptopPage.IsVisible)RefreshLaptop();
        }
    }

    internal void PresentLaptop(LaptopReport data)
    {
        LaptopTitle.Text=data.Model.Title;
        LaptopCharge.Text=data.Charge;
        HealthValue.Text=data.Health is double h ? $"{h:0.#}%" : "Unavailable";
        HealthScale.ScaleX=Math.Clamp((data.Health??0)/100,0,1);
        HealthBar.Visibility=data.Health.HasValue ? Visibility.Visible : Visibility.Collapsed;
        static string Wh(double? n)=>n is double value ? $"{value:0.#} Wh" : "Unavailable";
        CapacityText.Text=$"Full charge   {Wh(data.Full)}     ·     Design   {Wh(data.Design)}";
        LaptopVoltage.Text=data.Volts is >0 ? $"{data.Volts:0.00} V" : "Unavailable";
        LaptopRate.Text=data.Rate switch
        {
            null=>"Unavailable", 0=>"No flow reported",
            >0=>$"{data.Rate:0.#} W charging", _=>$"{-data.Rate:0.#} W discharging"
        };
        LaptopPlan.Text="Windows power plan   ·   "+data.Plan;
        SensorText.Visibility=data.Native!=null && data.Sensors.Length==0 ? Visibility.Collapsed : Visibility.Visible;
        SensorText.Text=data.Sensors.Length>0 ? string.Join("\n",data.Sensors) :
            "No temperature or fan readings available. Daybreak can read an existing Libre Hardware Monitor or Open Hardware Monitor feed.";
        AsusCard.Visibility=data.Model.Asus ? Visibility.Visible : Visibility.Collapsed;
        AsusStatus.Text=data.Status;
        AsusDriver.Text=(data.Driver??"No healthy ASUS control driver found")+
            (data.Endpoint ? "   ·   ATKACPI detected" : "   ·   ATKACPI unavailable");
        Controllers.Text=$"G-Helper   {(data.Helper?"Running":"Not detected")}     ·     Armoury Crate   {(data.Armoury?"Running":"Not detected")}";
        ControllerWarning.Text=data.Warning??"";
        ControllerWarning.Visibility=data.Warning==null ? Visibility.Collapsed : Visibility.Visible;
        PresentAsus(data);
        UpdateMigration(data);
        Updated.Text=$"Updated {DateTime.Now:HH:mm:ss}";
        Report(DirectControls.Visibility==Visibility.Visible && (data.Helper || data.Armoury)
            ? "Monitoring only   ·   Another ASUS controller is running."
            : "Refreshes every 10 seconds while visible. Hardware changes require confirmation.");
    }

    private LaptopReport? _lastLaptop;
    private static readonly LaptopSelections Selections=new();

    private void HighlightChoices(int? reportedCharge)
    {
        ModeCaption.Text=Selections.Mode is {} mode ? $"Performance mode   ·   Last set: {mode}" : "Performance mode";
        ChargeCaption.Text=reportedCharge is int current ? $"Charge limit   ·   Reported: {current}%" :
            Selections.Charge is int last ? $"Charge limit   ·   Last set: {last}%" : "Charge limit   ·   Current value unavailable";
        foreach(var button in DirectControls.Children.OfType<UniformGrid>().SelectMany(g=>g.Children.OfType<Button>()))
        {
            var choice=Enum.Parse<LaptopChoice>((string)button.Tag);
            bool selected=Selections.Selected(choice,reportedCharge);
            button.Background=selected?Theme.Accent:Theme.Soft;
            button.Foreground=selected?Theme.AccentInk:Theme.Ink;
            AutomationProperties.SetItemStatus(button,selected?"Selected":"");
        }
    }
    private void PresentAsus(LaptopReport data)
    {
        _lastLaptop=data;
        var r=data.Native;
        XgCard.Visibility=r?.ShowDock==true ? Visibility.Visible : Visibility.Collapsed;
        ThermalCard.Visibility=r!=null ? Visibility.Visible : Visibility.Collapsed;
        DirectControls.Visibility=r!=null && data.AsusReady && data.Model.Board.Equals("GV301QH",StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible : Visibility.Collapsed;
        AdvancedControls(data);
        if(r==null)return;
        XgState.Text=r.DockState;
        XgHardware.Text=(r.Adapter==null ? "" : r.Adapter+"   ·   ")+(r.Controller?"USB controller detected":"USB controller not detected");
        XgAdvice.Text=r.DockAdvice;
        static string Heat(int? t)=>t.HasValue ? $"{t} °C" : "Unavailable";
        static string Fan(int? rpm)=>rpm.HasValue ? $"Fan   {rpm:N0} RPM" : "Fan unavailable";
        CpuHeat.Text=Heat(r.Cpu);GpuHeat.Text=Heat(r.Gpu);
        CpuSpeed.Text=Fan(r.CpuFan);GpuSpeed.Text=Fan(r.GpuFan);
        if(DirectControls.Visibility!=Visibility.Visible)return;
        HighlightChoices(r.Limit);
        foreach(var button in DirectControls.Children.OfType<UniformGrid>().SelectMany(g=>g.Children.OfType<Button>()))
        {
            var choice=Enum.Parse<LaptopChoice>((string)button.Tag);
            var reason=AsusLaptop.Blocked(data,choice,data.Plugged);
            bool editor=CanSaveModes && choice is LaptopChoice.Silent or LaptopChoice.Balanced or LaptopChoice.Turbo;
            button.IsEnabled=editor || reason==null;
            button.ToolTip=editor ? (reason==null ? "Edit fan curves and power limits" : "Edit only. "+reason) : reason??"Review this change";
            ToolTipService.SetShowOnDisabled(button,true);
        }
        if(data.Helper || data.Armoury)
            HardwareResult.Text="Monitoring only while another controller is running. Refresh after exiting it.";
        else if(HardwareResult.Text.StartsWith("Monitoring only",StringComparison.Ordinal) || HardwareResult.Text.Length==0)
            HardwareResult.Text="Changes apply once. Daybreak does not reapply them at startup.";
    }

    private bool CanSaveModes=>LocalFolder!=null && _loadedProfiles && ProfilePanel.IsEnabled;
    private bool SaveMode(LaptopPreset preset)
    {
        if(!CanSaveModes || _closed)return false;
        try
        {
            var profiles=ModeDraft.SaveForMode(_presets,preset);
            if(!Store(profiles))return false;
            _gpuDraft=preset.LastEditor=="GPU";
            StageSavedProfile(profiles.Single(p=>p.Mode==preset.Mode && p.Preferred));
            return true;
        }
        catch(Exception e) when(e is not OutOfMemoryException){return false;}
    }

    private async void ApplyLaptop(object sender,RoutedEventArgs e)
    {
        if(_session==null || _writing || _lastLaptop is not {} data || !LaptopPage.IsVisible || !DirectControls.IsVisible ||
           sender is not Button { IsEnabled:true,Tag:string tag } button ||
           !Enum.TryParse<LaptopChoice>(tag,out var choice))return;
        var token=_session.Token;
        _writing=true;
        LockPage(true);
        try
        {
            bool charging=tag.StartsWith("Charge",StringComparison.Ordinal);
            (LaptopChoice? Accepted,string Message) outcome;
            if(charging)
            {
                if(AsusLaptop.Blocked(data,choice,data.Plugged)!=null)return;
                if(!Approve($"Set the battery charge limit to {tag[6..]}%? This can stop charging until the battery falls below the limit.\n\nThis setting may remain after closing Daybreak. GPU routing will stay unchanged."))return;
                outcome=await Task.Run(()=>AsusLaptop.Apply(choice,token),token);
            }
            else
            {
                var reference=await Task.Run(()=>AsusLaptop.ModeReference(choice),token);
                if(token.IsCancellationRequested || !LaptopPage.IsVisible)return;
                var review=new ModeReview(choice,data,reference,_presets,_selectedPreset,
                    CanSaveModes ? SaveMode : null,(Style)FindResource("Level")){Owner=this};
                if(review.ShowDialog()!=true || token.IsCancellationRequested)return;
                var plan=review.Plan;
                outcome=await Task.Run(()=>AsusLaptop.ApplyMode(plan,token),token);
            }
            Selections.Record(outcome.Accepted);
            if(!token.IsCancellationRequested)
            {
                if(outcome.Accepted!=null)HighlightChoices(charging?null:data.Native?.Limit);
                HardwareResult.Text=outcome.Message;
                if(button==PresetMode || button==PresetCharge)ProfileNote.Text=outcome.Message;
            }
        }
        catch(OperationCanceledException) { }
        catch(Exception error) when(error is not OutOfMemoryException)
        { HardwareResult.Text="Could not verify the ASUS response. Check the device before retrying."; }
        finally
        {
            _writing=false;
            LockPage(false);
            if(!token.IsCancellationRequested)RefreshLaptop();
        }
    }
}
