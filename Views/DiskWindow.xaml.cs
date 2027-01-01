using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class DiskWindow : Window
{
    private sealed record Row(SpaceItem Item,Brush Colour,int Tag)
    {
        public string Name=>Item.Name;
        public string Size=>DriveSpace.Size(Item.Bytes);
        public string Description=>(Item.Path??Name)+" · "+Size+(Tag==0?"":" · Tag "+Tag);
        public Brush Colour {get;}=Colour;
    }

    private readonly DiskSession _session;
    private WindowState _restoreState=WindowState.Normal;
    private bool _started;
    internal bool Scanning=>_job!=null || _delay.IsEnabled;
    internal int ScanCount {get;private set;}
    internal void BringForward()
    {
        if(_closed)return;
        if(WindowState==WindowState.Minimized)WindowState=_restoreState;
        if(!IsVisible)Show();
        Activate();
    }
    private readonly Dictionary<string,(SpaceItem Item,int Tag)> _tags=new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _worker=new(1);
    private readonly Dictionary<string,SpaceFrame> _parents=new(StringComparer.Ordinal);
    private readonly DispatcherTimer _delay=new(){Interval=TimeSpan.FromMilliseconds(550)};
    private CancellationTokenSource? _job;
    private DriveSpace? _space;
    private SpaceFrame? _frame;
    private SpaceItem? _selected;
    private string _folder;
    private bool _closed,_painting,_review,_stopped;
    internal string Drive {get;}
    internal string ScanRoot {get;}

    internal DiskWindow(DiskSession session,string start)
    {
        InitializeComponent();
        _session=session;
        ScanRoot=_folder=FileBrowser.Normalize(start);
        Drive=_folder[..3];
        Title="Disk usage · "+FilesWindow.LabelFor(ScanRoot)+" · Daybreak Files";
        Root.Content=ScanRoot==Drive?Drive:"Top folder";
        Root.ToolTip="Return to "+ScanRoot;
        Up.ToolTip="Go up within "+ScanRoot+" (Alt+Up)";
        Map.TagFor=TagFor;
        Map.Pick=item=>
        {
            if(item.Folder && item.Path!=null)Browse(item.Path);
            else
            {
                _selected=item;
                Paint();
                if(Rows.SelectedItem is {} row)Rows.ScrollIntoView(row);
            }
        };
        var area=SystemParameters.WorkArea;
        MinWidth=Math.Min(area.Width,MinWidth);
        MinHeight=Math.Min(area.Height,MinHeight);
        Width=Math.Min(area.Width,Width);
        Height=Math.Min(area.Height,Height);
        SizeChanged+=(_,_)=>Side.Width=new GridLength(ActualWidth<740?199:271);
        for(int i=1;i<=4;i++)
        {
            int tag=i;
            string title=$"Toggle tag {tag} (Ctrl+{tag})";
            var button=new Button {Style=(Style)FindResource("Small"),MinWidth=24,Height=27,Padding=new Thickness(4,0,4,0),
                Margin=new Thickness(3,0,0,0),Content=tag.ToString(),ToolTip=title,
                Background=DiskMap.Tags[i-1],Foreground=Brushes.Black};
            AutomationProperties.SetName(button,title);
            button.Click+=(_,_)=>ToggleTag(tag);
            Tags.Children.Add(button);
        }
        _delay.Tick+=(_,_)=>Scan();
        Filter.TextChanged+=(_,_)=>
        {
            _parents.Clear();
            Prompt.Visibility=Filter.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
            _job?.Cancel();
            _delay.Stop();
            _delay.Start();
            Progress.Text="Waiting for filter…";
        };
        Loaded+=(_,_)=>
        {
            if(_started)return;
            _started=true;
            Scan();
        };
        StateChanged+=(_,_)=>
        {
            if(WindowState!=WindowState.Minimized)
            {
                _restoreState=WindowState;
                if(IsVisible && _frame!=null)Paint();
            }
            _session.Changed?.Invoke();
        };
        IsVisibleChanged+=(_,_)=>{if(IsVisible && WindowState!=WindowState.Minimized && _frame!=null)Paint();};
        Activated+=(_,_)=>_session.Changed?.Invoke();
        Deactivated+=(_,_)=>_session.Changed?.Invoke();
        Closed+=(_,_)=>{_closed=true;_job?.Cancel();_delay.Stop();_tags.Clear();};
        Details.ToolTip="Folder sizes estimate allocated bytes. Filters use file length. Links, online-only files and protected folders may be skipped. Tags stay in this window.";
    }

    internal void SetCapacity(DriveSpace? value)
    {
        _space=value;
        Meter.Visibility=value==null?Visibility.Hidden:Visibility.Visible;
        Meter.ToolTip=value?.Summary;
        UsedLabel.Text=value==null?"":$"Used   {DriveSpace.Size(value.Used)}";
        FreeLabel.Text=value==null?"":$"Capacity   {DriveSpace.Size(value.Total)}";
        UsedPart.Width=new GridLength(1-(value?.Fraction??0),GridUnitType.Star);
        FreePart.Width=new GridLength(value?.Fraction??0,GridUnitType.Star);
        Paint();
    }

    private void Browse(string path)
    {
        // Keep the same boundary for toolbar actions, shortcuts and tagged items.
        if(path!=ScanRoot && !Below(path,ScanRoot))return;
        if(_frame is {Finished:true} && !_delay.IsEnabled && Below(path,_folder))
        {
            if(_parents.Count>=8)_parents.Remove(_parents.Keys.First());
            _parents[_folder]=_frame;
        }
        _folder=path;
        _review=false;
        Scan(navigation:true);
    }

    private static bool Below(string path,string parent)=>path.Length>parent.Length &&
        path.StartsWith(parent,StringComparison.Ordinal) && (parent.EndsWith('\\') || path[parent.Length]=='\\');

    private async void Scan(bool navigation=false)
    {
        _delay.Stop();
        if(_closed)return;
        ScanCount++;
        if(!navigation)_parents.Clear();
        _job?.Cancel();
        _job=null;
        _selected=null;
        _frame=null;
        _stopped=false;
        Heading.Text="Disk usage   "+FilesWindow.LabelFor(_folder);
        Heading.ToolTip=_folder;
        Location.Text=_folder==Drive?"Whole drive":_folder;
        Location.ToolTip=_folder;
        Up.IsEnabled=Root.IsEnabled=_folder!=ScanRoot;
        Root.Visibility=_folder==ScanRoot?Visibility.Collapsed:Visibility.Visible;
        Stop.IsEnabled=false;
        if(navigation && _parents.Remove(_folder,out var cached))
        {
            _frame=cached;
            Paint();
            return;
        }
        Paint();
        if(SpaceFilter.Parse(Filter.Text) is not {} filter)
        {
            Empty.Text="Check the filter.";
            Progress.Text="Use a name or pattern and optional sizes, such as *.mp4 >500mb <2gb.";
            return;
        }
        using var job=_job=new CancellationTokenSource();
        var token=job.Token;
        string folder=_folder;
        Stop.IsEnabled=true;
        Progress.Text="Reading folder sizes…";
        try
        {
            await _worker.WaitAsync(token);
            try
            {
                var space=await Task.Run(()=>DriveSpace.Read(Drive),token);
                if(token.IsCancellationRequested)return;
                SetCapacity(space);
                if(space==null)throw new IOException("Drive unavailable.");
                int scheduled=0;
                void Report(SpaceFrame frame)
                {
                    if(Interlocked.Exchange(ref scheduled,1)!=0)return;
                    Dispatcher.InvokeAsync(()=>
                    {
                        Interlocked.Exchange(ref scheduled,0);
                        if(_job!=job || token.IsCancellationRequested)return;
                        _frame=frame;
                        Paint();
                    },DispatcherPriority.Background);
                }
                var finished=await Task.Run(()=>FileInventory.ScanSpace(folder,filter,token,Report),token);
                if(token.IsCancellationRequested)return;
                _frame=finished;
                Paint();
                _session.Files?.RefreshSpace();
            }
            finally{_worker.Release();}
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception ex) when(FilesWindow.Expected(ex))
        {
            if(token.IsCancellationRequested)return;
            _frame=null;
            Paint();
            Progress.Text="Can’t scan this location. Check that the drive is connected and you have access.";
            Empty.Text="Folder unavailable";
        }
        finally
        {
            if(_job==job){_job=null;Stop.IsEnabled=false;}
        }
    }

    private int TagFor(SpaceItem item)=>item.Path!=null && _tags.TryGetValue(item.Path,out var tag)?tag.Tag:0;
    private void ToggleTag(int tag)
    {
        if(_selected is not {Path:{} path} item)return;
        if(tag==0 || TagFor(item)==tag)_tags.Remove(path);
        else _tags[path]=(item with {Children=[]},tag);
        Paint();
    }

    private void Paint()
    {
        if(_closed || !IsVisible || WindowState==WindowState.Minimized)return;
        var frame=_frame;
        bool filtered=!string.IsNullOrWhiteSpace(Filter.Text);
        if(_folder==Drive)
        {
            Free.Text=_space==null?"Space unavailable":$"{DriveSpace.Size(_space.Free)} free";
            Free.ToolTip=_space?.Summary;
            Percent.Text=_space==null?"":$"{_space.Fraction:P1} free";
        }
        else
        {
            var label=filtered?"in matches":frame?.Finished==true?"in folder":"mapped";
            Free.Text=frame==null?"Folder size":$"{DriveSpace.Size(frame.Bytes)} {label}";
            Free.ToolTip="Allocated space in "+_folder;
            Percent.Text=_space==null?"":$"{Drive}   {DriveSpace.Size(_space.Free)} free";
        }
        bool driveView=_folder==Drive && !filtered && _space!=null;
        ScaleDrive.Visibility=driveView?Visibility.Visible:Visibility.Collapsed;
        bool scaled=driveView && ScaleDrive.IsChecked==true;
        var items=frame?.Items??[];
        var map=items;
        if(scaled && _space is {} space && frame!=null)
        {
            // The free fraction always comes from the volume, never from the
            // sum of scanned files. Clamp over-counts only in the drawing.
            var portions=new List<SpaceItem>();
            if(frame.Bytes>space.Used)
            {
                decimal scale=(decimal)space.Used/frame.Bytes;
                foreach(var item in items) portions.Add(item with {Weight=(long)(item.Bytes*scale)});
            }
            else portions.AddRange(items);
            if(space.Used>frame.Bytes)
                portions.Add(new(frame.Finished?DiskMap.Other:DiskMap.Unknown,null,false,space.Used-frame.Bytes,[]));
            if(space.Free>0)portions.Add(new(DiskMap.EmptySpace,null,false,space.Free,[]));
            map=portions.Where(t=>t.Weight>0).OrderByDescending(t=>t.Weight).ToArray();
        }
        MapTitle.Text=scaled?"Drive map":Filter.Text.Trim().Length>0?"Matching files":"Folder map";
        Map.Set(map);
        Empty.Visibility=map.Length==0?Visibility.Visible:Visibility.Hidden;
        Empty.Text=_stopped?"Scan stopped":frame?.Finished==true?"No matching allocated files":"Scanning…";
        Review.Content=_review?"Show largest":$"Tagged  {_tags.Count}";
        ListTitle.Text=_review?"Tagged":"Largest items";
        ListTitle.Visibility=ActualWidth<740?Visibility.Collapsed:Visibility.Visible;
        var listing=_review?_tags.Values.OrderBy(t=>t.Tag).ThenByDescending(t=>t.Item.Bytes).Select(t=>t.Item):items.AsEnumerable();
        var rows=listing.Select(item=>new Row(item,Map.Colour(item),TagFor(item))).ToArray();
        _painting=true;
        Rows.ItemsSource=rows;
        Rows.SelectedItem=_selected?.Path is {} path?rows.FirstOrDefault(r=>r.Item.Path==path):null;
        _painting=false;
        if(Rows.SelectedItem is Row current)_selected=current.Item;
        else if(_review)_selected=null;
        ShowSelection();
        Details.Text="Click a folder to zoom in. Select an item and press Ctrl+1–4 to tag it. Tags clear on close.";
        if(frame==null)return;
        string state=_stopped?"Stopped":frame.Finished?"Complete":"Scanning";
        Progress.Text=$"{state}   ·   {DriveSpace.Size(frame.Bytes)} mapped   ·   {frame.Files:N0} files   ·   {frame.Folders:N0} folders   ·   {frame.Skipped:N0} skipped";
        if(frame.IdLimit)Details.Text="File ID limit reached. Some hard links may count more than once.";
        else if(frame.Partial)Details.Text="Partial map. A folder depth or queue limit was reached. Zoom in to scan a smaller area.";
        else if(driveView && _space!=null && frame.Bytes>_space.Used)Details.Text="Mapped sizes exceed used space. Tile areas are scaled to fit the drive.";
        else if(frame.Finished && driveView)Details.Text="Other used space includes system data, unavailable folders and storage the scan couldn’t measure.";
        else if(frame.Finished && frame.Skipped>0)Details.Text="Skipped entries can include protected locations, links and online-only files.";
        Progress.ToolTip=$"{frame.Repeated:N0} repeated file IDs omitted. {Details.ToolTip}";
    }

    private void ShowSelection()
    {
        Map.SelectedPath=_selected?.Path;
        Map.InvalidateVisual();
        Zoom.IsEnabled=_selected?.Folder==true;
        Reveal.IsEnabled=Tags.IsEnabled=_selected?.Path!=null;
        Selected.Text=_selected==null?"Click a folder to zoom in":_selected.Name+"   ·   "+DriveSpace.Size(_selected.Bytes);
        Selected.ToolTip=_selected?.Path;
    }
    private void Choose(object sender,SelectionChangedEventArgs args)
    {
        if(_painting)return;
        _selected=(Rows.SelectedItem as Row)?.Item;
        ShowSelection();
    }
    private void ZoomClick(object sender,RoutedEventArgs args)
    {
        if(_selected is {Folder:true,Path:{} path})Browse(path);
    }
    private void EnterItem(object sender,MouseButtonEventArgs args)
    {
        if(args.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(Rows,source) is ListBoxItem)
            ZoomClick(sender,args);
    }
    private void ShowFiles(object sender,RoutedEventArgs args)
    {
        if(_selected is not {Path:{} path} item || _session.Files?.Writing==true)return;
        string? folder=item.Folder?path:Path.GetDirectoryName(path);
        if(folder==null)return;
        string? selection=item.Folder?null:path;
        if(_session.Reveal!=null)_session.Reveal(folder,selection);
        else if(_session.Files is {} files)
        {
            if(files.WindowState==WindowState.Minimized)files.WindowState=WindowState.Normal;
            files.Reveal(folder,selection);
            files.Activate();
        }
    }
    private void UpClick(object sender,RoutedEventArgs args)
    {
        if(_folder!=ScanRoot && Path.GetDirectoryName(_folder) is {} parent)Browse(parent);
    }
    internal void ReturnToRoot()
    {
        if(_folder!=ScanRoot)Browse(ScanRoot);
    }
    private void RootClick(object sender,RoutedEventArgs args)=>ReturnToRoot();
    private void Reload(object sender,RoutedEventArgs args)=>Scan();
    private void ScaleClick(object sender,RoutedEventArgs args)=>Paint();
    private void ClearClick(object sender,RoutedEventArgs args){Filter.Clear();Filter.Focus();}
    private void ReviewClick(object sender,RoutedEventArgs args){_review=!_review;_selected=null;Paint();}
    private void StopClick(object sender,RoutedEventArgs args)
    {
        _job?.Cancel();
        _delay.Stop();
        _stopped=true;
        Stop.IsEnabled=false;
        Paint();
        if(_frame==null)Progress.Text="Scan stopped. Choose Rescan to try again.";
    }
    private void Keys(object sender,KeyEventArgs e)
    {
        var key=e.Key==Key.System?e.SystemKey:e.Key;
        if(Keyboard.Modifiers==ModifierKeys.Control && key>=Key.D0 && key<=Key.D4)
        {if(!e.IsRepeat)ToggleTag(key-Key.D0);}
        else if(Keyboard.Modifiers==ModifierKeys.Alt && key==Key.Up)UpClick(this,e);
        else if(Keyboard.Modifiers==ModifierKeys.None && key==Key.F5)Scan();
        else if(Keyboard.Modifiers==ModifierKeys.None && key==Key.Escape)Close();
        else if(Keyboard.Modifiers==ModifierKeys.None && key==Key.Enter && Filter.IsKeyboardFocused)Scan();
        else if(Keyboard.Modifiers==ModifierKeys.None && key==Key.Enter && Rows.IsKeyboardFocusWithin)ZoomClick(this,e);
        else return;
        e.Handled=true;
    }
}
