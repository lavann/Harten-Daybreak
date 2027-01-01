using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Daybreak;

internal partial class TaskManagerWindow
{
    private void ManageClick(object sender,RoutedEventArgs e)
    {
        if(!_canFocus())return;
        var window=new SystemToolsWindow(_canFocus,_shell){Owner=this};
        window.Loaded+=(_,_)=>window.ServicesPage();
        window.ShowDialog();
    }
}
internal sealed partial class SystemToolsWindow
{
    internal void ServicesPage()=>LoadPage(1);
    private Window ReviewWindow(string title,StackPanel body)=>new Window{Owner=this,Title=title,Background=Theme.Surface,Foreground=Theme.Ink,
        WindowStartupLocation=WindowStartupLocation.CenterOwner,Width=Math.Min(560,SystemParameters.WorkArea.Width),
        SizeToContent=SizeToContent.Height,MaxHeight=SystemParameters.WorkArea.Height,ShowInTaskbar=false,
        Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}};
    private static TextBlock Caption(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
    private Button Command(string label)=>new(){Content=label,Style=(Style)FindResource("Pill"),Margin=new Thickness(0,5,6,0)};
    private void ManageServices(SystemRow row)
    {
        var body=new StackPanel{Margin=new Thickness(18)};
        var win=ReviewWindow("Manage services",body);
        var picker=new ComboBox{ItemsSource=row.Services,DisplayMemberPath="Display",MinHeight=32};
        var info=Caption("");var note=Caption("Uses your current Windows permissions. No forced stops.");
        var actions=new WrapPanel();var refresh=Command("Refresh");var close=Command("Close");close.IsCancel=true;
        body.Children.Add(Caption(row.Name));body.Children.Add(picker);body.Children.Add(info);
        body.Children.Add(actions);body.Children.Add(note);body.Children.Add(new WrapPanel{Children={refresh,close}});
        int version=0;
        async void Read()
        {
            if(picker.SelectedItem is not ServiceRow selected || !_allowed())return;
            int current=++version;
            actions.Children.Clear();info.Text="Reading…";
            try
            {
                var state=await Task.Run(()=>ServiceManager.Inspect(selected.Name));
                if(current!=version || !win.IsVisible)return;
                var live=selected with {State=(int)state.Status};
                info.Text=$"{state.Name} · {live.Status} · {state.StartLabel}"+(state.Pid>0?$" · PID {state.Pid}":"");
                foreach(string verb in new[]{"Start","Stop","Manual","Automatic"})
                {
                    var button=Command(verb);button.IsEnabled=state.Supports(verb) && !ShellTrial.Hosted;
                    button.Click+=async (_,_)=>{
                        if(!_allowed() || current!=version || !state.Supports(verb))return;
                        string prompt=verb switch
                        {
                            "Start"=>"Start now? Required dependencies may also start.",
                            "Stop"=>"Stop now? Apps using the service may lose work.",
                            _=>$"Change startup from {state.StartLabel} to {verb}? This persists across reboots."
                        };
                        if(MessageBox.Show(win,$"{selected.Display} ({state.Name})\n\n{prompt}","Confirm change",
                            MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes || !_allowed())return;
                        body.IsEnabled=false;
                        try
                        {
                            var result=await Task.Run(()=>ServiceManager.Apply(state,verb));
                            note.Text=$"Request accepted. Startup {result.StartLabel}. Refresh for pending transitions.";
                        }
                        catch(Exception ex) when(FilesWindow.Expected(ex)){note.Text=ex.Message;}
                        finally{body.IsEnabled=true;if(win.IsVisible)Read();}
                    };
                    actions.Children.Add(button);
                }
            }
            catch(Exception ex) when(FilesWindow.Expected(ex)){if(current==version)info.Text=ex.Message;}
        }
        picker.SelectionChanged+=(_,_)=>Read();refresh.Click+=(_,_)=>Read();
        win.Loaded+=(_,_)=>picker.SelectedIndex=0;
        win.ShowDialog();if(!_closed)LoadPage(1);
    }
    private void ProcessDetails(ProcessMonitor.Reading process)
    {
        var body=new StackPanel{Margin=new Thickness(18)};
        var win=ReviewWindow("Process details",body);
        body.Children.Add(Caption($"{process.Name} · PID {process.Id} · {process.Threads} threads"));
        var rows=_data.Select(x=>x.Process).OfType<ProcessMonitor.Reading>().ToArray();
        var lines=new List<string>();var seen=new HashSet<int>();
        void Walk(ProcessMonitor.Reading parent,int level)
        {
            if(!seen.Add(parent.Id)||level>32)return;
            lines.Add(new string(' ',level*3)+parent.Name+" · "+parent.Id);
            foreach(var child in rows.Where(x=>x.Parent==parent.Id && x.Started>=parent.Started))Walk(child,level+1);
        }
        Walk(process,0);
        body.Children.Add(new ListBox{ItemsSource=lines,MaxHeight=195,Background=Theme.Card,Foreground=Theme.Ink});
        body.Children.Add(Caption("Processor affinity · until this process exits"));
        var note=Caption("Avoid restricting active workloads.");
        try
        {
            var masks=ProcessActions.Affinity(process);
            var choices=new WrapPanel();body.Children.Add(choices);
            for(int i=0;i<64;i++)
            {
                ulong bit=1UL<<i;
                if((masks.System&bit)!=0)choices.Children.Add(new CheckBox{Content=$"CPU {i}",Tag=bit,
                    IsChecked=(masks.Current&bit)!=0,Foreground=Theme.Ink,Margin=new Thickness(0,4,12,6)});
            }
            var apply=Command("Apply affinity…");apply.IsEnabled=!ShellTrial.Hosted;
            apply.Click+=(_,_)=>{
                ulong mask=choices.Children.OfType<CheckBox>().Where(b=>b.IsChecked==true).Aggregate(0UL,(n,b)=>n|(ulong)b.Tag);
                if(!ProcessActions.ValidAffinity(mask,masks.System)){note.Text="Select at least one CPU.";return;}
                if(mask==masks.Current || !_allowed() || MessageBox.Show(win,$"Change CPU affinity for {process.Name} ({process.Id})? This can reduce performance.",
                    "Apply affinity",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                try{masks=ProcessActions.Affinity(process,mask,masks.Current);note.Text="Processor selection verified.";}
                catch(Exception ex) when(FilesWindow.Expected(ex)){note.Text=ex.Message;}
            };
            body.Children.Add(apply);
        }
        catch(Exception ex) when(FilesWindow.Expected(ex)){note.Text=ex.Message;}
        body.Children.Add(note);var close=Command("Close");close.IsCancel=true;body.Children.Add(close);win.ShowDialog();
    }
}
