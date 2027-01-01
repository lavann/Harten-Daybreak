using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Daybreak;

internal sealed partial class ControlCentre
{
    internal string? DiagnosticsFolder {get;init;}
    private LaptopPreset[] _presets=[];
    private LaptopPreset? _selectedPreset;
    private ThermalJournal _journal=new();
    private bool _loadedProfiles,_dayView,_dirtyHistory;
    private string? LocalFolder=>DiagnosticsFolder??(_shell ? null : Profile.Folder);

    private void UpdateMigration(LaptopReport report)
    {
        bool real=LocalFolder!=null && _inputs.IdentifyLaptop!=null;
        ProfilesCard.Visibility=real && DirectControls.Visibility==Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        KeepHistory.Visibility=HistoryRange.Visibility=real ? Visibility.Visible : Visibility.Collapsed;
        if(!real)return;
        if(!_loadedProfiles)
        {
            _loadedProfiles=true;
            try { _journal=ThermalJournal.Load(LocalFolder!,DateTimeOffset.UtcNow); }
            catch(Exception e) when(e is not OutOfMemoryException){HistoryNotice.Text="Couldn’t read the local history.";}
            KeepHistory.IsChecked=_journal.Enabled;
            HistoryRange.IsEnabled=_journal.Enabled;
            try { _presets=LaptopProfiles.Load(LocalFolder!); }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                ProfileNote.Text="Saved profiles could not be read. Check the local file.";
                ProfilePanel.IsEnabled=false;
            }
            RebuildProfiles();
            BuildLights();
            if(_presets.FirstOrDefault(p=>p.Preferred && p.LastEditor is "CPU" or "GPU") is {} last)
            {
                _gpuDraft=last.LastEditor=="GPU";
                StageSavedProfile(last);
            }
            else CheckDraft();
        }
        ProfileActionsState();
        if(report.Native is { } r && _journal.Enabled)
        {
            var newMinute=_journal.Add(DateTimeOffset.UtcNow,r.Cpu,r.Gpu);
            _dirtyHistory=true;
            if(newMinute)FlushJournal();
            if(_dayView)PlotHistory();
        }
        bool busy=report.Helper||report.Armoury;
        LightKeys.IsEnabled=!busy && report.KeyboardLight;
        DockLights.IsEnabled=!busy && report.DockLight;
        LightNote.Text=busy?"Lighting is locked while another ASUS controller is running.":
            $"Keyboard {(report.KeyboardLight?"available":"unavailable")}   ·   XG light {(report.DockLight?"available":"unavailable")}";
    }

    private List<ThermalHistory.Point> PlotSamples()=>!_dayView?_thermal.Samples:
        _journal.Points.Select(p=>new ThermalHistory.Point(DateTimeOffset.FromUnixTimeSeconds(p.Start*60),p.Cpu,p.Gpu)).ToList();

    private void FlushJournal()
    {
        if(!_dirtyHistory || LocalFolder==null || !_journal.Enabled)return;
        try { _journal.Flush(LocalFolder);_dirtyHistory=false; }
        catch(Exception e) when(e is not OutOfMemoryException){HistoryNotice.Text="History could not be saved.";}
    }
    private bool ClearJournal()
    {
        if(!_journal.Enabled || LocalFolder==null)return true;
        if(!Approve("Clear the live chart and all saved laptop temperature readings?"))return false;
        try { _journal.Set(LocalFolder,true);_dirtyHistory=false;return true; }
        catch(Exception e) when(e is not OutOfMemoryException){HistoryNotice.Text="History could not be cleared.";return false;}
    }
    private void KeepHistoryClick(object sender,RoutedEventArgs e)
    {
        if(LocalFolder==null)return;
        bool enabled=KeepHistory.IsChecked==true;
        try
        {
            if(enabled || Approve("Turn off local history and remove saved temperatures?"))
            {
                _journal.Set(LocalFolder,enabled);
                _dirtyHistory=false;
                _dayView=false;
                HistoryNotice.Text=enabled?"One-minute peaks are stored on this PC while this page is open.":"";
                HistoryRange.Content="Show 24 h";
                PlotHistory();
            }
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){HistoryNotice.Text="Couldn’t change local history.";}
        KeepHistory.IsChecked=HistoryRange.IsEnabled=_journal.Enabled;
    }
    private void HistoryRangeClick(object sender,RoutedEventArgs e)
    {
        if(!_journal.Enabled)return;
        _dayView=!_dayView;
        HistoryRange.Content=_dayView?"Show live":"Show 24 h";
        HistoryNotice.Text=_dayView?"Last 24 hours · one-minute peaks while Laptop Control was visible.":"";
        PlotHistory();
        HistoryRange.BringIntoView();
    }
    private void LaptopShortcut(object sender,KeyEventArgs e)
    {
        if(!LaptopPage.IsVisible || _writing || e.IsRepeat || Keyboard.Modifiers!=ModifierKeys.Alt)return;
        var key=e.Key==Key.System?e.SystemKey:e.Key;
        int index=key-Key.D1;
        if(key==Key.H)HistoryRangeClick(this,new());
        else if(index>=0 && index<9 && index<_presets.Length && ProfilesCard.IsVisible)
        {
            ProfilePanel.IsExpanded=true;
            Stage(_presets[index]);
            ProfilePanel.BringIntoView();
        }
        else return;
        e.Handled=true;
    }

    private bool Approve(string prompt)=>MessageBox.Show(this,prompt,"Laptop Control",MessageBoxButton.YesNo,
        MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    private Button ActionTile(string name,RoutedEventHandler handler)
    {
        var button=new Button{Content=name,Style=(Style)FindResource("Action"),Margin=new Thickness(0,0,5,5),
            Padding=new Thickness(8,0,8,0)};
        button.Click+=handler;
        return button;
    }
    private void RebuildProfiles()
    {
        PresetButtons.Children.Clear();
        ProfileActions.Visibility=Visibility.Collapsed;
        for(int i=0;i<_presets.Length;i++)
        {
            var preset=_presets[i];
            var tile=ActionTile((i<9?$"{i+1}  ":"")+preset.Name,(_,_)=>Stage(preset));
            tile.Tag=preset;
            PresetButtons.Children.Add(tile);
        }
        DeletePreset.IsEnabled=_selectedPreset!=null;
        if(_selectedPreset==null)ProfileInfo.Text=_presets.Length==0?"No saved drafts.":"Choose a profile to inspect its settings.";
    }
    private void EditPreset(object sender,RoutedEventArgs e)
    {
        TuningPanel.IsExpanded=true;
        TuningPanel.BringIntoView();
    }
    private void ProfileActionsState()
    {
        if(_selectedPreset is not {} profile || _lastLaptop is not {} data)return;
        ProfileActions.Visibility=Visibility.Visible;
        PresetMode.Tag=profile.ModeName;
        PresetMode.Content="Review "+profile.ModeName;
        PresetMode.IsEnabled=CanSaveModes || AsusLaptop.Blocked(data,Enum.Parse<LaptopChoice>(profile.ModeName),data.Plugged)==null;
        PresetCharge.Visibility=profile.Charge is 60 or 80 or 100?Visibility.Visible:Visibility.Collapsed;
        if(PresetCharge.Visibility==Visibility.Visible)
        {
            PresetCharge.Tag="Charge"+profile.Charge;
            PresetCharge.Content=$"Review {profile.Charge}%";
            PresetCharge.IsEnabled=AsusLaptop.Blocked(data,Enum.Parse<LaptopChoice>((string)PresetCharge.Tag),data.Plugged)==null;
        }
    }
    private static string Summary(LaptopPreset p)
    {
        static string Value(int? value,string unit)=>value.HasValue?value+unit:"—";
        var limits=Value(p.Sustained," W")+" sustained · "+Value(p.Boost," W")+" boost";
        string light=p.DockLight switch {true=>"on",false=>"off",_=>"—"};
        return $"{p.ModeName}   ·   {limits}\nCharge {Value(p.Charge,"%")}   ·   Keyboard {Value(p.Keyboard,"/3")}   ·   XG light {light}"+
            (p.CanStagePower?"":"\nPower outside 15–30 W or missing. Power sliders unchanged.")+
            (p.Dock==null?"":"\nXG fan table saved for reference only.");
    }
    private void Stage(LaptopPreset preset)
    {
        if(_writing || !ProfilesCard.IsVisible)return;
        StageSavedProfile(preset);
    }
    private void StageSavedProfile(LaptopPreset preset)
    {
        _selectedPreset=preset;
        ProfileActionsState();
        DeletePreset.IsEnabled=true;
        foreach(Button b in PresetButtons.Children)b.Background=ReferenceEquals(b.Tag,preset)?Theme.Hover:Theme.Soft;
        ProfileInfo.Text=Summary(preset);
        if(preset.CanStagePower){SustainedDraft.Value=preset.Sustained!.Value;BoostDraft.Value=preset.Boost!.Value;}
        LoadCurve();
        ProfileNote.Text="Review the mode to apply its saved limits and laptop fan curves together. Charging and lighting are separate.";
    }
    private bool Store(LaptopPreset[] values)
    {
        if(LocalFolder==null)return false;
        try { LaptopProfiles.Save(LocalFolder,values);_presets=values;_selectedPreset=null;RebuildProfiles();return true; }
        catch(Exception ex) when(ex is not OutOfMemoryException){ProfileNote.Text="Couldn’t save profiles. Use unique names and at most 12 drafts.";return false;}
    }
    private void ImportProfiles(object sender,RoutedEventArgs e)
    {
        try
        {
            var imported=LaptopProfiles.Import(LaptopProfiles.ReadBounded(LaptopProfiles.Source,1024*1024));
            if(imported.Length==0){ProfileNote.Text="No supported G-Helper profiles found.";return;}
            if(!Approve(string.Join("\n\n",imported.Select(Summary))+
                "\n\nSave these drafts, replacing profiles with matching names? Startup actions and services are excluded. No hardware changes."))return;
            if(Store(imported.Concat(_presets.Where(p=>!imported.Any(q=>q.Name.Equals(p.Name,StringComparison.OrdinalIgnoreCase)))).ToArray()))
            {
                LoadCurve();
                ProfileNote.Text="Imported drafts. Select one to review.";
            }
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){ProfileNote.Text="G-Helper configuration missing, unreadable or unsupported.";}
    }
    private void SaveDraft(object sender,RoutedEventArgs e)
    {
        var label=DraftName.Text.Trim();
        if(label.Length==0 || _presets.Any(p=>p.Name.Equals(label,StringComparison.OrdinalIgnoreCase)))
        {ProfileNote.Text="Enter a new, unique draft name.";return;}
        if(BoostDraft.Value<SustainedDraft.Value || (_draft!=null && !AsusLaptop.ValidTable(_draft,_reference)))
        {ProfileNote.Text="Check the fan curve and boost limit first.";return;}
        var p=_selectedPreset;
        var item=new LaptopPreset(label,p?.Mode??0,(int)SustainedDraft.Value,(int)BoostDraft.Value,p?.Charge,p?.Keyboard,p?.DockLight,
            _gpuDraft?p?.Cpu:_draft?.ToArray(),_gpuDraft?_draft?.ToArray():p?.Gpu,p?.Dock);
        if(Store([.._presets,item])){DraftName.Clear();Stage(item);}
    }
    private void RemoveDraft(object sender,RoutedEventArgs e)
    {
        if(_selectedPreset is {} p && Approve($"Remove the Daybreak draft “{p.Name}”? The G-Helper file stays unchanged."))
            if(Store(_presets.Where(x=>x!=p).ToArray())){LoadCurve();ProfileNote.Text="Draft removed.";}
    }

    private void BuildLights()
    {
        for(int i=0;i<=3;i++)
        {
            int value=i;
            LightKeys.Children.Add(ActionTile(new[]{"Off","Low","Medium","High"}[i],(_,_)=>Light(false,value)));
        }
        DockLights.Children.Add(ActionTile("XG light off",(_,_)=>Light(true,0)));
        DockLights.Children.Add(ActionTile("XG light on",(_,_)=>Light(true,1)));
    }
    private async void Light(bool dock,int level)
    {
        if(_writing || _session==null || !ProfilesCard.IsVisible || _lastLaptop is not {} data ||
            !LaptopLighting.Supported(data,dock) || data.Helper || data.Armoury)return;
        var token=_session.Token;
        _writing=true;
        LockPage(true);
        try
        {
            string change=dock?("XG Mobile lighting "+(level==1?"on":"off")):$"keyboard brightness to {level}/3";
            if(!Approve("Set "+change+"? This sends a one-time device command."))return;
            var result=await Task.Run(()=>LaptopLighting.Apply(dock,level,token),token);
            if(!token.IsCancellationRequested)ProfileNote.Text=result;
        }
        catch(OperationCanceledException){}
        catch(Exception ex) when(ex is not OutOfMemoryException){ProfileNote.Text="Unable to confirm lighting. Check the device.";}
        finally{_writing=false;LockPage(false);if(!token.IsCancellationRequested)RefreshLaptop();}
    }
}
