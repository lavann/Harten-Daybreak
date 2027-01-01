using System;
using System.Threading.Tasks;
using System.Windows;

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
        if (_session==null || _laptop is not {Portable:true} model || _samplingLaptop || !LaptopPage.IsVisible)return;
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
            if(token.IsCancellationRequested || !LaptopPage.IsVisible)return;
            if(data==null)
            {
                Updated.Text="Reading unavailable";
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
        SensorText.Text=data.Sensors.Length>0 ? string.Join("\n",data.Sensors) :
            "No temperature or fan readings available. Daybreak can read an existing Libre Hardware Monitor or Open Hardware Monitor feed.";
        AsusCard.Visibility=data.Model.Asus ? Visibility.Visible : Visibility.Collapsed;
        AsusStatus.Text=data.Status;
        AsusDriver.Text=(data.Driver??"No healthy ASUS control driver found")+
            (data.Endpoint ? "   ·   ATKACPI detected" : "   ·   ATKACPI unavailable");
        Controllers.Text=$"G-Helper   {(data.Helper?"Running":"Not detected")}     ·     Armoury Crate   {(data.Armoury?"Running":"Not detected")}";
        ControllerWarning.Text=data.Warning??"";
        ControllerWarning.Visibility=data.Warning==null ? Visibility.Collapsed : Visibility.Visible;
        Updated.Text=$"Updated {DateTime.Now:HH:mm:ss}";
        Report("Read-only diagnostics  ·  Refreshes every 10 seconds while visible.");
    }
}
