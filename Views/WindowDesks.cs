using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Daybreak;

internal sealed partial class SnapSession
{
    internal bool Independent {get;init;}
    // Store transient identities and geometry only, never captions or application objects.
    private sealed record Member(string Id,nint Handle,Step Position);
    private readonly Dictionary<int,Member[]> _groupsBySlot=[];
    internal int CountGroup(int slot)=>_groupsBySlot.GetValueOrDefault(slot)?.Length??0;
    internal int SaveGroup(int slot,IEnumerable<ArrangeItem>? selection=null)
    {
        var displays=Screens();
        if(_disposed || displays.Count==0)return 0;
        var members=new List<Member>();
        foreach(var item in selection??Windows())
        {
            if(item.Inspect() is not {} pose || pose.State=="Minimized")continue;
            members.Add(new(item.Identity,item.Handle,new(pose,SnapLayout.Current(pose.Bounds,displays))));
        }
        if(members.Count>0)_groupsBySlot[slot]=members.ToArray();
        return members.Count;
    }
    internal async Task<string> Recall(int slot,bool isolate)
    {
        if(Busy || _disposed || !_groupsBySlot.TryGetValue(slot,out var saved))return "No available group.";
        Busy=true;
        try
        {
            var screens=Screens();
            if(screens.Count==0)return "No available display.";
            var live=Windows();
            int restored=0,hidden=0;
            foreach(var member in saved)
            {
                if(_disposed)break;
                var current=live.FirstOrDefault(w=>w.Handle==member.Handle && w.Identity==member.Id);
                if(current==null || current.Inspect() is not {} before)continue;
                var step=member.Position;
                var screen=screens.FirstOrDefault(s=>s.Device==step.Screen.Device)??screens[0];
                var bounds=screen.Area==step.Screen.Area?step.Pose.Bounds:SnapLayout.Move(step.Pose.Bounds,step.Screen.Area,screen.Area);
                if(!bounds.Valid || !Screens().Contains(screen))continue;
                if(current.Tool is {IsVisible:false})current.Reopen?.Invoke();
                if(!await WindowPlacement.ApplyAsync(current.Handle,()=>!_disposed && current.Owns(),bounds,step.Pose.State))continue;
                if(_disposed)break;
                _undo[current.Identity]=new(before,SnapLayout.Current(before.Bounds,screens));
                WindowPlacement.Reveal(current.Handle,current.Owns);
                restored++;
            }
            if(isolate && restored==saved.Length && !_disposed)
                foreach(var item in live)
                {
                    if(_disposed || saved.Any(m=>m.Handle==item.Handle) || item.Inspect() is not {} pose || pose.State=="Minimized")continue;
                    await ApplyCore(item,SnapLayout.Current(pose.Bounds,screens),"minimise");
                    if(item.Inspect()?.State=="Minimized")hidden++;
                }
            return $"Restored {restored} of {saved.Length} · {hidden} minimised";
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){return "Layout interrupted. Check open windows.";}
        finally{Busy=false;}
    }
}
internal sealed partial class ArrangeWindow
{
    private void DesksClick(object sender,RoutedEventArgs e)
    {
        if(_session.Busy)return;
        var menu=new ContextMenu{PlacementTarget=(Button)sender,Placement=PlacementMode.Top,Background=Theme.Card,Foreground=Theme.Ink};
        void Add(string label,Action action,bool enabled=true)
        {
            var item=new MenuItem{Header=label,IsEnabled=enabled,MinHeight=32};
            item.Click+=(_,_)=>{if(!_closed && !_session.Busy)action();};
            menu.Items.Add(item);
        }
        if(!_session.Independent)
        {
            void Shortcut(string key)
            {
                Dispatcher.InvokeAsync(()=>{if(!_closed && !SystemTray.Request(key))Status.Text="Windows shortcut unavailable. Release modifiers and retry.";});
            }
            Add("Windows Task View",()=>Shortcut("view"));
            Add("New Windows desktop",()=>Shortcut("new"));
            Add("Previous Windows desktop",()=>Shortcut("left"));
            Add("Next Windows desktop",()=>Shortcut("right"));
            menu.Items.Add(new Separator());
        }
        Add("Recall pair",()=>RecallDesk(0,false),_session.CountGroup(0)==2);
        for(int index=1;index<=4;index++)
        {
            int slot=index,count=_session.CountGroup(slot);
            Add($"Save visible windows to desk {slot}",()=>{
                int n=_session.SaveGroup(slot);
                Status.Text=n==0?"No visible windows to save.":$"Desk {slot} · {n} windows saved for this session.";
            });
            if(count==0)continue;
            Add($"Recall desk {slot} · {count} windows",()=>RecallDesk(slot,false));
            Add($"Switch to desk {slot} and minimise others…",()=>RecallDesk(slot,true));
        }
        menu.IsOpen=true;
    }
    private async void RecallDesk(int slot,bool isolate)
    {
        if(isolate && MessageBox.Show(this,"Restore these windows and minimise other eligible windows?","Switch desk",
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        Status.Text=await _session.Recall(slot,isolate);
        if(!_closed)Refresh();
    }
}
