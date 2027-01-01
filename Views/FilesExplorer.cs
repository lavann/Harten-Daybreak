using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class FilesWindow
{
    internal Action<FilesWindow>? SpawnFiles;
    private void NewFiles(string? path)
    {
        if(!DesktopFiles || SpawnFiles==null)return;
        var child=new FilesWindow(_shell,path){PrivateSearch=PrivateSearch,WindowStartupLocation=WindowStartupLocation.Manual};
        var bounds=SystemParameters.WorkArea;
        child.Left=Math.Max(bounds.Left,Math.Min(Left+28,bounds.Right-child.Width));
        child.Top=Math.Max(bounds.Top,Math.Min(Top+28,bounds.Bottom-child.Height));
        SpawnFiles(child);
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct OpenAs { public string Path; public nint Class; public uint Flags; }
    [DllImport("shell32.dll")] private static extern int SHOpenWithDialog(nint owner,ref OpenAs data);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern bool SHObjectProperties(nint owner,uint type,string name,string? page);
    private void ChooseHandler(string path)
    {
        var data=new OpenAs{Path=path,Flags=5};
        int hr=SHOpenWithDialog(new WindowInteropHelper(this).Handle,ref data);
        if(hr<0 && hr!=unchecked((int)0x800704C7))ShowNotice("No application was selected.");
    }
    internal static bool ShowProperties(Window owner,string path)=>
        SHObjectProperties(new WindowInteropHelper(owner).Handle,2,path,null);
    private void WindowsProperties(string path)
    {
        if(DesktopFiles && !ShowProperties(this,path))
            ShowNotice("Windows properties unavailable.");
    }
    private void Terminal(string folder)
    {
        try
        {
            using var p=Process.Start(new ProcessStartInfo(Path.Join(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"))
                {WorkingDirectory=folder,UseShellExecute=true});
        }
        catch(Exception e) when(Expected(e)){ShowNotice(e.Message);}
    }

    // Ask the registered shell namespace for this item's verbs. Invoke only on a second explicit click.
    private void NativeMenu(string path)
    {
        if(!DesktopFiles)return;
        try
        {
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true)!)!;
            dynamic? dir=shell.NameSpace(Path.GetDirectoryName(path));
            dynamic? item=dir?.ParseName(Path.GetFileName(path));
            if(item==null){ShowNotice("Windows could not resolve that item.");return;}
            ShowVerbs(item);
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){ShowNotice(ex.Message);}
    }
    private void ShowVerbs(dynamic item)
    {
        try
        {
            var menu=FileMenu();
            foreach(dynamic action in item.Verbs())
            {
                string label=action.Name;
                if(string.IsNullOrWhiteSpace(label))continue;
                var button=new MenuItem{Header=label.Replace("&","").Replace("_","__")};
                button.Click+=(_,_)=>{
                    if(!DesktopFiles || Writing)return;
                    try{action.DoIt();}
                    catch(Exception ex) when(ex is not OutOfMemoryException){ShowNotice(ex.Message);}
                };
                menu.Items.Add(button);
            }
            if(menu.Items.Count==0){ShowNotice("No Windows actions available.");return;}
            menu.PlacementTarget=Current.Items;
            menu.Placement=System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            menu.IsOpen=true;
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){ShowNotice("Windows actions unavailable. "+ex.Message);}
    }

    private void OpenTree(object sender,RoutedEventArgs e)
    {
        if(!ReferenceEquals(sender,e.OriginalSource)||FolderTree.Items.Count>0)return;
        foreach(var path in Environment.GetLogicalDrives())FolderTree.Items.Add(Node(path));
    }
    private void CloseTree(object sender,RoutedEventArgs e)
    {
        if(ReferenceEquals(sender,e.OriginalSource))FolderTree.Items.Clear();
    }
    private TreeViewItem Node(string path)
    {
        var item=new TreeViewItem{Header=Path.GetFileName(path) is {Length:>0} name?name:path,ToolTip=path,Foreground=Theme.Ink};
        item.Items.Add("Loading…");
        item.Selected+=(_,e)=>{if(e.OriginalSource==item && !Overlay.IsVisible && !Writing)_=Current.Navigate(path);};
        int version=0;
        item.Collapsed+=(_,e)=>{if(e.OriginalSource==item){version++;item.Items.Clear();item.Items.Add("Loading…");}};
        item.Expanded+=async (_,e)=>{
            if(e.OriginalSource!=item)return;
            int request=++version;
            bool hidden=ShowHidden;
            try
            {
                var children=await Task.Run(()=>FileBrowser.Browse(path,default,hidden).Items.Where(x=>x.IsFolder)
                    .OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).Select(x=>x.Path).ToArray()).WaitAsync(TimeSpan.FromSeconds(15));
                if(_closed || request!=version)return;
                item.Items.Clear();
                foreach(var child in children)item.Items.Add(Node(child));
            }
            catch(Exception ex) when(Expected(ex))
            {
                if(request!=version)return;
                item.Items.Clear();item.Items.Add("Unavailable");
            }
        };
        return item;
    }

    internal bool DesktopFilesEnabled=>DesktopFiles;
    internal bool CanRefresh=>!Writing && !Overlay.IsVisible;
}

internal sealed partial class FilePane
{
    private FileSystemWatcher? _watch;
    private DispatcherTimer? _settle;
    private int _queued;
    private bool _refreshDue;
    internal void ResumeRefresh()
    {
        if(_refreshDue && !_closed && IsVisible && !Loading && _host.CanRefresh &&
            _settle is {IsEnabled:false})_settle.Start();
    }
    private void StopWatching()
    {
        _refreshDue=false;
        _watch?.Dispose();_watch=null;
        _settle?.Stop();_settle=null;
    }
    private void WatchLocation(string path)
    {
        if(_watch?.Path==path)return;
        StopWatching();
        if(FileShares.IsShare(path)||FileShares.IsServer(path)||!_host.DesktopFilesEnabled)return;
        try
        {
            var watch=_watch=new FileSystemWatcher(path);
            var timer=_settle=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(550)};
            timer.Tick+=async (_,_)=>{
                if(_closed || _watch!=watch || Folder!=path){timer.Stop();return;}
                if(!IsVisible || Loading || !_host.CanRefresh){timer.Stop();return;}
                timer.Stop();
                _refreshDue=false;
                var selection=Selection().Select(x=>x.Path).ToArray();
                await Navigate(path,selection.FirstOrDefault(),refresh:true);
                if(!_closed && Folder==path && selection.Length>1)SelectPaths(selection);
            };
            void Queue(object sender,EventArgs args)
            {
                if(Interlocked.Exchange(ref _queued,1)!=0)return;
                Dispatcher.InvokeAsync(()=>{
                    Interlocked.Exchange(ref _queued,0);
                    if(_watch!=watch || _closed)return;
                    _refreshDue=true;
                    timer.Stop();
                    ResumeRefresh();
                });
            }
            watch.Created+=Queue;watch.Deleted+=Queue;watch.Renamed+=Queue;watch.Changed+=Queue;watch.Error+=Queue;
            watch.EnableRaisingEvents=true;
        }
        catch(Exception ex) when(FilesWindow.Expected(ex)){StopWatching();}
    }
}
