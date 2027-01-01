using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Daybreak;

internal sealed partial class FilePane
{
    private bool _grouped;
    internal void GroupByType(bool enabled)
    {
        _grouped=enabled;
        if(Items.ItemsSource==null)return;
        var view=CollectionViewSource.GetDefaultView(Items.ItemsSource);
        if(!view.CanGroup)return;
        if(Items.GroupStyle.Count==0)Items.GroupStyle.Add(new GroupStyle{HeaderTemplate=(DataTemplate)_host.FindResource("FileGroupTitle")});
        using(view.DeferRefresh())
        {
            view.GroupDescriptions.Clear();
            if(enabled)view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(FileItem.Type)));
        }
    }
}

internal sealed partial class FilesWindow
{
    private readonly List<string> _recentTabs=[];
    private Page? _tabDrag;
    private bool _details;
    private FileItem? _inspected;
    private CancellationTokenSource? _inspecting;
    private WindowState? _beforeFull;
    private WindowStyle _style;

    private void FullView()
    {
        if(_beforeFull is {} prior){WindowState=WindowState.Normal;WindowStyle=_style;WindowState=prior;_beforeFull=null;}
        else{_beforeFull=WindowState;_style=WindowStyle;WindowState=WindowState.Normal;WindowStyle=WindowStyle.None;WindowState=WindowState.Maximized;}
    }
    private void ReopenTab()
    {
        if(_recentTabs.Count==0 || _pages.Count>=FilesSession.Limit)return;
        string path=_recentTabs[0];_recentTabs.RemoveAt(0);
        NewPage(path);
    }
    private void WireTab(Page page,Button choose)
    {
        Point? start=null;
        choose.PreviewMouseLeftButtonDown+=(_,e)=>start=e.GetPosition(choose);
        choose.PreviewMouseMove+=(_,e)=>{
            if(start is not {} anchor || e.LeftButton!=MouseButtonState.Pressed || Writing ||
                (e.GetPosition(choose)-anchor).Length<8)return;
            start=null;_tabDrag=page;
            try{DragDrop.DoDragDrop(choose,new DataObject("Daybreak.LocalTab","move"),DragDropEffects.Move);}
            finally{_tabDrag=null;}
        };
        page.Header.PreviewDragOver+=(_,e)=>{
            if(_tabDrag==null)return;
            e.Handled=true;e.Effects=DragDropEffects.Move;
        };
        page.Header.PreviewDrop+=(_,e)=>{
            if(_tabDrag==null)return;
            e.Handled=true;e.Effects=DragDropEffects.Move;
            MoveTab(_tabDrag,_pages.IndexOf(page));
        };
        choose.ContextMenuOpening+=(_,_)=>{
            var menu=FileMenu();
            AddAction(menu,"Move left",()=>MoveTab(page,_pages.IndexOf(page)-1),_pages.IndexOf(page)>0);
            AddAction(menu,"Move right",()=>MoveTab(page,_pages.IndexOf(page)+1),_pages.IndexOf(page)<_pages.Count-1);
            if(DesktopFiles)AddAction(menu,"Move folder to new window",()=>Detach(page),
                page.Second==null && !page.Active.Loading && page.Active.Folder!=null && !Writing);
            AddAction(menu,"Reopen closed folder",ReopenTab,_recentTabs.Count>0,"Ctrl+Shift+T");
            AddAction(menu,"Close tab",()=>ClosePage(page),!Writing,"Ctrl+W");
            choose.ContextMenu=menu;
        };
        choose.ContextMenu=FileMenu();
    }
    private async void Detach(Page page)
    {
        if(!DesktopFiles || Writing || SpawnFiles==null || page.Second!=null || page.Active.Folder is not {} path)return;
        var other=new FilesWindow(_shell,path){PrivateSearch=PrivateSearch,InitialSelection=page.Active.Selected?.Path};
        SpawnFiles(other);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        if(other._opening!=null)await other._opening;
        if(!_closed && !Writing && !other._closed && other._current!=null && Same(other.Current.Folder,path)
            && Same(page.Active.Folder,path) && page.Second==null)ClosePage(page);
    }
    private void MoveTab(Page page,int index)
    {
        int from=_pages.IndexOf(page);
        if(Writing || from<0 || index<0 || index>=_pages.Count || from==index)return;
        _pages.RemoveAt(from);_pages.Insert(index,page);
        Tabs.Children.Remove(page.Header);Tabs.Children.Insert(index,page.Header);SelectPage(page);
    }
    private void HideInspector(object sender,RoutedEventArgs e){Inspector.Visibility=Visibility.Collapsed;StopInspector();Adapt();}
    private void StopInspector()
    {
        _inspecting?.Cancel();_inspecting=null;_inspected=null;
        ItemPhoto.Source=null;ItemInfo.Clear();ItemName.Text="";
    }
    private void ToggleInspector(bool details)
    {
        if(Inspector.Visibility==Visibility.Visible && _details==details){HideInspector(this,new());return;}
        StopInspector();_details=details;InspectorHeading.Text=details?"Details":"Preview";
        Inspector.Visibility=Visibility.Visible;Adapt();UpdateInspector();
    }
    private async void UpdateInspector()
    {
        if(_closed || Inspector.Visibility!=Visibility.Visible)return;
        var item=Current.SelectedCount==1?Current.Selected:null;
        if(item!=null && ReferenceEquals(item,_inspected))return;
        StopInspector();_inspected=item;
        ItemInfo.Visibility=Visibility.Visible;
        if(item==null){ItemInfo.Text=Current.SelectedCount==0?"Select an item.":CountLabel(Current.SelectedCount);return;}
        ItemName.Text=item.Name;
        string info=$"{item.Type}   {item.SizeLabel}\n{item.ModifiedLabel}\n{item.Indicator}\n\n{item.Path}";
        ItemInfo.Text=info;
        if(_details || item.IsFolder || item.OnlineOnly || item.OnShare)return;
        using var job=_inspecting=new CancellationTokenSource();
        try
        {
            await Task.Delay(170,job.Token);
            if(FileThumbnail.Supported(item))
            {
                var picture=await FileThumbnail.Load(item,1000,job.Token);
                if(job!=_inspecting)return;
                if(picture!=null){ItemInfo.Visibility=Visibility.Collapsed;ItemPhoto.Source=picture;return;}
            }
            var body=await Task.Run(()=>FileBrowser.Preview(item,job.Token),job.Token);
            if(_inspecting==job)ItemInfo.Text=body??info;
        }
        catch(OperationCanceledException){}
        catch(Exception ex) when(Expected(ex)){if(_inspecting==job)ItemInfo.Text=info;}
        finally{if(_inspecting==job)_inspecting=null;}
    }
    private void CreateLocal(string folder,FileItem? target)
    {
        if(!DesktopFiles || Writing)return;
        ShowDialogCard(target==null?"New text document":"Create shortcut",target?.Path??folder,
            target==null?"New document.txt":target.Name+".lnk","Create",name=>{
            if(_closed || Writing || !DesktopFiles)return;
            try
            {
                string path=FileOperations.Child(folder,name);
                if(target==null){using var created=File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);}
                else
                {
                    if(!path.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))throw new IOException("Use a .lnk extension.");
                    var temp=Directory.CreateTempSubdirectory("db-link-");
                    string link=Path.Join(temp.FullName,"new.lnk");
                    try
                    {
                        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
                        dynamic shortcut=shell.CreateShortcut(link);
                        shortcut.TargetPath=target.Path;shortcut.Save();
                        File.Move(link,path,false);
                    }
                    finally{File.Delete(link);temp.Delete();}
                }
                Current.Reload();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException){ShowNotice(ex.Message);}
        });
    }
}
