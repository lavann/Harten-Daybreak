using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

// The desktop owns the inventory. Files can be closed and reopened without
// retaining its panes or ending the scanner.
internal sealed class DiskSession
{
    internal DiskWindow? Window;
    internal FilesWindow? Files;
    internal Action<DiskWindow>? Present;
    internal Action<string,string?>? Reveal;
    internal Action? Changed;
    internal void Show(DiskWindow window)
    {
        if(Present!=null)Present(window);
        else window.BringForward();
    }
}

internal sealed partial class FilesWindow
{
    private readonly Dictionary<string,Action<DriveSpace?>> _meters=new(StringComparer.OrdinalIgnoreCase);
    private DiskSession _diskSession=new();
    private DiskWindow? _usage=>_diskSession.Window;
    internal void AttachDisk(DiskSession session)
    {
        _diskSession=session;
        session.Files=this;
    }
    private bool _readingSpace;
    private readonly DispatcherTimer _spaceTimer=new(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(30)};

    private void TrackSpace()
    {
        _spaceTimer.Tick+=(_,_)=>{if(Sidebar.IsVisible || _usage?.IsVisible==true)RefreshSpace();};
        void Sync()
        {
            _spaceTimer.IsEnabled=IsVisible && !_closed && WindowState!=WindowState.Minimized;
        }
        Activated+=(_,_)=>RefreshSpace();
        StateChanged+=(_,_)=>Sync();
        IsVisibleChanged+=(_,_)=>Sync();
        Closed+=(_,_)=>_spaceTimer.Stop();
    }

    private void AddMeter(Button button,TextBlock icon,TextBlock label,string path)
    {
        ((DockPanel)button.Content).Children.Clear();
        button.Height=68;
        var free=new TextBlock {FontSize=12,VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.SemiBold};
        DockPanel.SetDock(free,Dock.Right);
        var heading=new DockPanel {Children={icon,free,label}};
        var track=new Grid {Height=5,Margin=new Thickness(0,5,0,4)};
        var used=new ColumnDefinition();
        var spare=new ColumnDefinition();
        track.ColumnDefinitions.Add(used);
        track.ColumnDefinitions.Add(spare);
        var available=new Border {CornerRadius=new CornerRadius(0,3,3,0)};
        Grid.SetColumn(available,1);
        track.Children.Add(new Border {Background=Theme.Line,CornerRadius=new CornerRadius(3,0,0,3)});
        track.Children.Add(available);
        var detail=new TextBlock {FontSize=11.5,Foreground=Theme.Muted,TextTrimming=TextTrimming.CharacterEllipsis};
        button.Content=new StackPanel {VerticalAlignment=VerticalAlignment.Center,Children={heading,track,detail}};
        AutomationProperties.SetAutomationId(button,"Drive"+path[0]);
        AutomationProperties.SetHelpText(button,"Right-click or press Shift+F10 to explore disk usage.");
        detail.Text="Checking space…";
        track.Visibility=Visibility.Hidden;
        _meters[path]=space=>
        {
            double fraction=space?.Fraction??0;
            used.Width=new GridLength(1-fraction,GridUnitType.Star);
            spare.Width=new GridLength(fraction,GridUnitType.Star);
            track.Visibility=space==null?Visibility.Hidden:Visibility.Visible;
            available.Background=free.Foreground=fraction<.1?Theme.Danger:Theme.Positive;
            free.Text=space==null?"":$"{fraction:P0} free";
            detail.Text=space?.Caption??"Space unavailable";
            string title=space?.Summary??path+" · Space unavailable";
            button.ToolTip=title+"\nRight-click to explore disk usage";
            AutomationProperties.SetName(button,title);
        };
    }

    internal async void RefreshSpace()
    {
        if(_closed || _readingSpace || _meters.Count==0)return;
        _readingSpace=true;
        try
        {
            string[] drives=_meters.Keys.ToArray();
            foreach(string path in drives)
            {
                var space=await Task.Run(()=>DriveSpace.Read(path));
                if(_closed)return;
                if(_meters.TryGetValue(path,out var render))render(space);
                if(_usage?.Drive==path)_usage.SetCapacity(space);
            }
        }
        finally{_readingSpace=false;}
    }

    private bool AddSpaceAction(ContextMenu menu,string? path)
    {
        if(path==null || FileShares.IsShare(path) || FileShares.IsMapped(path))return false;
        AddAction(menu,"Explore disk usage",()=>ExploreSpace(path));
        return true;
    }

    // Breadcrumbs and tabs can change folders without changing buttons.
    // Resolve on right-click, then keep that exact target until invocation.
    internal void AttachSpaceMenu(FrameworkElement anchor,Func<string?> folder)
    {
        var menu=FileMenu();
        anchor.ContextMenu=menu;
        anchor.ContextMenuOpening+=(_,e)=>
        {
            menu.Items.Clear();
            if(_closed || _writing || !AddSpaceAction(menu,folder()))e.Handled=true;
        };
    }

    private void ExploreSpace(string path)
    {
        if(_closed || _writing || Overlay.IsVisible)return;
        if(!WorkspaceTarget.TryCreate(WorkspaceTarget.Folder,path,null,out var target,out _) ||
            FileShares.IsMapped(path))
        {
            ShowNotice("Choose an available local folder to explore disk usage.");
            return;
        }
        path=target!.Value;
        var session=_diskSession;
        if(_usage is {} existing)
        {
            if(Same(existing.ScanRoot,path))
            {
                session.Show(existing);
                return;
            }
            if(existing.Scanning && MessageBox.Show(this,
                "Stop the current Disk Usage scan and replace its map with a new scan?","Disk usage",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            existing.Close();
            if(session.Window!=null)return;
        }
        session.Files=this;
        var window=new DiskWindow(session,path);
        session.Window=window;
        UpdateSizeWork();
        window.Closed+=(_,_)=>
        {
            if(session.Window==window)session.Window=null;
            session.Files?.UpdateSizeWork();
            session.Files?.RefreshSpace();
            session.Changed?.Invoke();
        };
        session.Show(window);
        session.Changed?.Invoke();
    }
}
