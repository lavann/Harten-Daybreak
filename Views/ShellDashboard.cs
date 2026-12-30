using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class ShellHome
{
    private Board _dashboard=null!;
    private readonly Dictionary<string,Viewbox> _tiles=[];
    private readonly TextBlock _attentionSummary=new() { Foreground=Theme.Muted,TextTrimming=TextTrimming.CharacterEllipsis };
    private readonly TextBlock _attentionValue=new() { FontSize=21,FontWeight=FontWeights.SemiBold,Foreground=Theme.Accent };
    private readonly TextBlock _attentionHeading=new() { Text="My Attention",Foreground=Theme.Ink,FontWeight=FontWeights.SemiBold };
    private BriefingLink _briefingLink=null!;
    private string? _briefingSummary;
    private Profile _organiser=new() { CommandCentre=true };
    private readonly RefreshSchedule _meterSchedule = new();
    private long _nextWeather;
    private bool _probing;
    private CancellationTokenSource? _forecastJob;
    private Forecast? _forecast;
    private int _layer;

    private void InitShellWidgets()
    {
        _dashboard=new Board(shell:true);
        _dashboard.Command=key=>OpenTool(key switch
        {
            "date"=>"calendar","settings" or "credit"=>"weather","note"=>"notes",_=>key
        });
        Desktop.Children.Remove(Heading);
        Widgets.Children.Remove(TimeCard);
        Widgets.Visibility=Visibility.Collapsed;
        AddTile("Heading",Heading);
        TimeCard.HorizontalAlignment=HorizontalAlignment.Stretch;
        AddTile("Clock",TimeCard);
        _dashboard.CalendarTile.ToolTip="Open Calendar";
        foreach(var element in new FrameworkElement[]{_dashboard.CalendarTile,_dashboard.WeatherPanel,
            _dashboard.MeterTile,_dashboard.NoteTile,_dashboard.ReminderTile})
        {
            _dashboard.Children.Remove(element);
            AddTile(element.Name,element);
        }
        var top=new DockPanel();
        DockPanel.SetDock(_attentionValue,Dock.Right);
        top.Children.Add(_attentionValue);
        top.Children.Add(_attentionHeading);
        _attentionHeading.VerticalAlignment=VerticalAlignment.Center;
        _attentionSummary.Margin=new Thickness(0,1,0,3);
        _briefingLink=new BriefingLink(Theme.Accent,Theme.Muted,Theme.Line,()=>OpenTool("briefing"));
        _briefingLink.Update(_briefingSummary);
        var card=new Button { Width=316,Height=94,Style=(Style)FindResource("Tile"),Background=Theme.Glass,BorderBrush=Theme.Line,
            Padding=new Thickness(14,4,14,4),
            Content=new StackPanel{ VerticalAlignment=VerticalAlignment.Center, Children={top,_attentionSummary,_briefingLink} } };
        card.Click+=(_,_)=> OpenTool("attention");
        AutomationProperties.SetName(card,"Open My Attention");
        AddTile("ShellAttention",card);
        RefreshOrganiser();
    }

    internal void UpdateBriefingCard(string? summary)
    {
        // Keep the value when a theme change recreates the widget.
        _briefingSummary=summary;
        _briefingLink.Update(summary);
    }

    private void AddTile(string name,FrameworkElement child)
    {
        var box=new Viewbox { Child=child, Stretch=Stretch.Uniform };
        _tiles.Add(name,box);
        WidgetStage.Children.Add(box);
        Point origin=default;
        DpiScale dpi=default;
        _=new WidgetDrag(box,()=>
        {
            origin=new(Canvas.GetLeft(box),Canvas.GetTop(box));
            dpi=VisualTreeHelper.GetDpi(box);
            Panel.SetZIndex(box,++_layer);
        },(x,y)=>
        {
            Canvas.SetLeft(box,Math.Clamp(origin.X+x/dpi.DpiScaleX,0,Math.Max(0,WidgetStage.ActualWidth-box.Width)));
            Canvas.SetTop(box,Math.Clamp(origin.Y+y/dpi.DpiScaleY,0,Math.Max(0,WidgetStage.ActualHeight-box.Height)));
        },cancelled=>
        {
            if (!cancelled && !_closing)
            {
                var prefs=DesktopPreferences.Shell;
                var moved=new Dictionary<string,WidgetPosition>(prefs.ShellTiles ?? []);
                moved[name]=new(WidgetPosition.Fraction(Canvas.GetLeft(box),WidgetStage.ActualWidth-box.Width),
                    WidgetPosition.Fraction(Canvas.GetTop(box),WidgetStage.ActualHeight-box.Height));
                DesktopPreferences.Shell=prefs with { ShellTiles=moved };
            }
            LayoutShellWidgets();
        });
    }

    private void LayoutShellWidgets()
    {
        if (_tiles==null || _tiles.Count!=8 || _closing) return;
        double w=WidgetStage.ActualWidth,h=WidgetStage.ActualHeight;
        if(w<=24||h<1||!double.IsFinite(w)||!double.IsFinite(h))return;
        var prefs=DesktopPreferences.Shell;
        double inset=Math.Clamp(w*.054,10,105);
        double scale=Math.Min(1.12,Math.Min((w-2*inset-12)/632, h/535));
        bool compact=scale<.75;
        if (compact)
        {
            inset=10;
            scale=Math.Min(.91,Math.Min((w-2*inset-8)/632,h/266));
        }
        scale=Math.Max(.1,scale);
        double bottom=h-Math.Max(6,h*.065), top=bottom-316*scale, right=w-inset-316*scale;
        void At(string key,double x,double y,bool space=true)
        {
            var box=_tiles[key];
            box.Visibility=space&&!prefs.Hidden.Contains(key)?Visibility.Visible:Visibility.Collapsed;
            var item=(FrameworkElement)box.Child;
            box.Width=item.Width*scale;
            box.Height=item.Height*scale;
            var frame=WidgetArea.Restore(new Rect(0,0,w,h),new Rect(x,y,box.Width,box.Height),prefs.ShellTiles?.GetValueOrDefault(key));
            Canvas.SetLeft(box,Math.Max(0,frame.Left));
            Canvas.SetTop(box,Math.Max(0,frame.Top));
        }
        double headingScale=Math.Min(scale,(w-24)/720);
        Heading.Width=720*headingScale/scale;
        Heading.Height=62*headingScale/scale;
        At("Heading",(w-720*headingScale)/2,compact ? Math.Max(2,(h-200*scale)*.26) : Math.Max(2,(h-400*scale)*.34));
        At("CalendarTile",inset,top,!compact);
        At("WeatherPanel",inset+164*scale,top,!compact);
        At("MeterTile",inset,top+164*scale);
        At("ShellAttention",right,top+(compact?193:58)*scale);
        At("ReminderTile",right,top+164*scale,!compact);
        At("NoteTile",right+164*scale,top+164*scale,!compact);
        At("Clock",(w-205*scale)/2,bottom-110*scale,!compact&&w-2*inset>870*scale);
        AvoidShellWidgets();
    }

    private void RefreshOrganiser()
    {
        var display=ShellAgentProfile.PulsePrivate ? new Profile {CommandCentre=true} : _organiser;
        _dashboard.ShowProfile(display,true);
        _dashboard.ShowWeather(display.Weather?_forecast:null,_forecastJob!=null);
        if(ShellWeatherPaused && display.Weather) _dashboard.Condition.Text="Paused";
        _updateForecast?.Invoke();
        SyncSummary();
    }

    private void SyncSummary()
    {
        _attentionValue.Text=ShellAttentionCount.ToString();
        _attentionHeading.Text=ShellProjectName ?? "My Attention";
        _attentionSummary.Text=ShellAgentProfile.PulsePrivate ? "Private display" :
            ShellPulseSnapshot.Agents.Count==0 ? "Choose sources to follow" :
            $"{ShellAttentionSnapshot.Decisions} decisions   ·   {ShellAttentionSnapshot.Errors} errors   ·   {ShellAttentionSnapshot.Reviews} to review";
        _attentionSummary.ToolTip=ShellProfileName ?? "Open My Attention";
    }

    private void ShellPrivacyChanged(bool privacy)
    {
        ClearKeyboardTarget();
        if (_replacement) RefreshInstalledApps();
        ShellSwitchTick();
        if (privacy)
        {
            _recentTools.Clear();
            _searchScope=new();
            _forecastJob?.Cancel();
            foreach(string key in new[]{"notes","reminders","weather","calendar","search"}) Tool(key)?.Close();
        }
        RefreshOrganiser();
        RefreshShellDesktop();
    }

    private async void SampleDashboard()
    {
        var now=DateTime.Now;
        _dashboard.Tick(now);
        UpdateShellClock(now);
        long stamp=Environment.TickCount64;
        if (!ShellAgentProfile.PulsePrivate && !ShellWeatherPaused && _organiser.Weather &&
            stamp>=_nextWeather && _forecastJob==null) CheckForecast();
        if (ShellWeatherPaused && _forecastJob!=null) _forecastJob.Cancel();
        if (_probing) return;
        if (now.Date!=_lastDate) _meterSchedule.Reset();
        bool tile = _dashboard.MeterTile.IsVisible;
        var activity = VisualRefresh.Activity(MetricsButton, tile && VisualRefresh.Activity(_dashboard.MeterTile) != ViewActivity.Covered);
        if (!_meterSchedule.Due(stamp, Math.Max(1,ShellMeterSeconds), activity)) return;
        _probing=true;
        try
        {
            bool detailed=MeterSchedule.Detailed(stamp,_lastNetwork,_tiles["MeterTile"].Visibility==Visibility.Visible,ShellMeterSeconds>1);
            var readings=await Task.Run(()=>_meter.SampleDesktop(detailed));
            if (_closing) return;
            if (detailed) _lastNetwork=stamp;
            Present(now,readings[0],readings[1]);
            _dashboard.Readings(readings);
        }
        catch(Exception e) when(e is not OutOfMemoryException) { if(!_closing)Present(now,null,null); }
        finally {_probing=false;}
    }
    private long? _lastNetwork;

    private async void CheckForecast()
    {
        if (!_organiser.Weather||ShellWeatherPaused||ShellAgentProfile.PulsePrivate||_closing) return;
        _forecastJob?.Cancel();
        using var job=_forecastJob=new CancellationTokenSource();
        _nextWeather=Environment.TickCount64+1800000;
        RefreshOrganiser();
        var result=await WeatherClient.FetchAsync(_organiser.Latitude,_organiser.Longitude,job.Token);
        if (_forecastJob!=job) return;
        _forecastJob=null;
        if (_closing) return;
        if (!job.IsCancellationRequested) _forecast=result;
        else _nextWeather=0;
        RefreshOrganiser();
    }

    private void DisposeDashboard()
    {
        _forecastJob?.Cancel();
        _dashboard.Command=null;
        ReleaseShellKeyboard();
    }
}
