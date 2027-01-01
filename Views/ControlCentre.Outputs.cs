using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace Daybreak;

internal sealed partial class ControlCentre
{
    private void OpenOutputs(object sender,RoutedEventArgs e)
    {
        if(!HasSystemAccess)return;
        var panel=new StackPanel{Margin=new Thickness(18)};
        var window=new Window{Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Title="Playback devices · Daybreak",Width=Math.Min(550,SystemParameters.WorkArea.Width),Height=Math.Min(510,SystemParameters.WorkArea.Height),
            Background=Theme.Surface,Foreground=Theme.Ink,Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}};
        var hint=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,12)};
        var cards=new StackPanel();panel.Children.Add(hint);panel.Children.Add(cards);
        async void Read(ControlDevices.Output? prior=null,int? volume=null,bool? muted=null)
        {
            if(!window.IsVisible || !HasSystemAccess || !panel.IsEnabled)return;
            if(prior!=null)
            {
                string action=volume!=null?$"Set volume to {volume}%":muted==true?"Mute":"Unmute";
                if(MessageBox.Show(window,$"{action} on {prior.Label}?","Playback device",MessageBoxButton.YesNo,
                    MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes || !HasSystemAccess)return;
            }
            panel.IsEnabled=false;hint.Text="Reading playback devices…";
            var rows=await Task.Run(()=>ControlDevices.Outputs(prior?.State,volume,muted));
            if(!window.IsVisible)return;
            panel.IsEnabled=true;cards.Children.Clear();
            hint.Text=rows.Length==0?"No available playback devices.":prior==null?
                "Choose an output to adjust. Windows controls default routing.":
                rows.Any(x=>x.State.DeviceId==prior.State.DeviceId && (volume==null?x.State.Muted==muted:x.State.Volume==volume))
                ?"Setting verified.":"Change not confirmed. Check the device and try again.";
            foreach(var output in rows.OrderByDescending(x=>x.Default))
            {
                var row=Card(cards);
                var header=new TextBlock{TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold};
                row.Children.Add(header);
                var slider=new Slider{Style=(Style)FindResource("Level"),Value=output.State.Volume,TickFrequency=1,IsSnapToTickEnabled=true};
                AutomationProperties.SetName(slider,output.Label+" volume");
                void Label()=>header.Text=$"{output.Label}{(output.Default?" · Default":"")} · {slider.Value:0}%";
                Label();slider.ValueChanged+=(_,_)=>Label();row.Children.Add(slider);
                row.Children.Add(new WrapPanel{Children={
                    ActionButton("Set volume","Review volume",()=>Read(output,(int)slider.Value)),
                    ActionButton(output.State.Muted?"Unmute":"Mute","Toggle mute",()=>Read(output,null,!output.State.Muted))}});
            }
        }
        panel.Children.Add(ActionButton("Refresh","Refresh playback devices",()=>Read()));
        window.Loaded+=(_,_)=>Read();window.ShowDialog();
    }

    private async void MonitorBrightness(WorkspaceScreen screen,string label)
    {
        if(!HasSystemAccess || _writing || _session==null)return;
        int x=screen.Area.Left+screen.Area.Width/2,y=screen.Area.Top+screen.Area.Height/2;
        bool Current()=>HasSystemAccess && PanelPage.IsVisible && WorkspaceWindows.Displays().Contains(screen);
        Report("Checking monitor brightness…");
        var state=await Task.Run(()=>ControlDevices.ExternalBrightness(x,y));
        if(!Current())return;
        if(state==null){Report("This monitor does not expose a single supported DDC brightness control.",true);return;}
        var panel=new StackPanel{Margin=new Thickness(18)};
        var window=new Window{Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,Title=label+" · DDC brightness",
            Background=Theme.Surface,Foreground=Theme.Ink,Width=420,SizeToContent=SizeToContent.Height,Content=panel};
        var caption=new TextBlock{TextWrapping=TextWrapping.Wrap};
        var level=new Slider{Style=(Style)FindResource("Level"),Minimum=state.Minimum,Maximum=state.Maximum,Value=state.Current,
            TickFrequency=1,IsSnapToTickEnabled=true};
        AutomationProperties.SetName(level,"Monitor brightness");
        void Update()=>caption.Text=$"{state.Label} · {state.Current} → {level.Value:0}  (range {state.Minimum}–{state.Maximum})";
        Update();level.ValueChanged+=(_,_)=>Update();panel.Children.Add(caption);panel.Children.Add(level);
        panel.Children.Add(ActionButton("Apply brightness","Confirm hardware change",()=>window.DialogResult=true));
        if(window.ShowDialog()!=true || !Current() || level.Value==state.Current)return;
        uint next=(uint)level.Value;
        var after=await Task.Run(()=>ControlDevices.ExternalBrightness(x,y,state,next));
        if(Current())Report(after==null?"Could not verify monitor brightness. Check the display.":"Monitor brightness verified.",after==null);
    }
}
