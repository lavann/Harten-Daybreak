using System;
using System.Collections.Generic;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Daybreak;

// Virtual shell items on phones have no ordinary path. Keep all COM references on one STA.
internal sealed class PortableFolders:Window
{
    private readonly ListBox _items=new(){Background=Theme.Card,Foreground=Theme.Ink,BorderThickness=new Thickness(0)};
    private readonly TextBlock _status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,12,4,0)};
    private readonly Button _back=new(){Content="Up"};
    private readonly Button _copy=new(){Content="Copy to folder…"};
    private readonly TaskCompletionSource<Dispatcher> _worker=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Stack<object> _history=new();
    private readonly List<object> _entries=new();
    private dynamic? _shell,_folder;
    private bool _closed,_busy,_deviceFolder;
    private readonly Button _upload=new(){Content="Send files…",IsEnabled=false,Margin=new Thickness(6,0,0,0)};
    private bool CanCopy=>!_busy && _deviceFolder && _items.SelectedItems.Count>0;
    private sealed record Entry(string Caption,bool Folder);
    internal PortableFolders(FilesWindow owner)
    {
        Owner=owner;Title="Phones and cameras · Daybreak Files";
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=570;Height=520;MinWidth=360;MinHeight=270;Background=Theme.Surface;Foreground=Theme.Ink;
        var panel=new DockPanel{Margin=new Thickness(18)};
        var refresh=new Button{Content="Refresh",Margin=new Thickness(6,0,6,0)};
        var bar=new WrapPanel{Margin=new Thickness(0,0,0,12),Children={_back,refresh,_copy,_upload}};
        DockPanel.SetDock(bar,Dock.Top);DockPanel.SetDock(_status,Dock.Bottom);
        _items.DisplayMemberPath=nameof(Entry.Caption);
        panel.Children.Add(bar);panel.Children.Add(_status);panel.Children.Add(_items);Content=panel;
        _back.Click+=(_,_)=>Read(-2);
        refresh.Click+=(_,_)=>Read(-1);
        _items.MouseDoubleClick+=(_,_)=>Open();
        _items.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter)Open();};
        _items.SelectionMode=SelectionMode.Extended;
        _items.SelectionChanged+=(_,_)=>_copy.IsEnabled=CanCopy;
        _upload.Click+=(_,_)=>Upload();
        _copy.Click+=(_,_)=>Copy();
        Loaded+=(_,_)=>{
            var thread=new Thread(()=>{
                _worker.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
                _entries.Clear();_history.Clear();_folder=null;_shell=null;
            }){IsBackground=true,Name="Daybreak portable devices"};
            thread.SetApartmentState(ApartmentState.STA);thread.Start();Read(-1);
        };
        Closed+=async (_,_)=>{_closed=true;(await _worker.Task).BeginInvokeShutdown(DispatcherPriority.Background);};
    }
    private void Open(){if(_items.SelectedItem is Entry{Folder:true})Read(_items.SelectedIndex);}
    private void Busy(bool value)
    {
        _busy=value;_items.IsEnabled=!value;
        _copy.IsEnabled=CanCopy;
        _upload.IsEnabled=!value && _deviceFolder;
    }
    private async void Read(int index)
    {
        if(_busy || _closed)return;
        _deviceFolder=false;Busy(true);_status.Text="Reading devices…";
        try
        {
            var worker=await _worker.Task;
            var result=await worker.InvokeAsync(()=>{
                _shell??=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true)!)!;
                _folder??=_shell.NameSpace(17);
                if(index==-2 && _history.Count>0)_folder=_history.Pop();
                if(index>=0)
                {
                    dynamic child=_entries[index];
                    object next=child.GetFolder;
                    _history.Push(_folder!);_folder=next;
                }
                var labels=new List<Entry>();_entries.Clear();
                foreach(dynamic item in _folder!.Items())
                {
                    if(_history.Count==0 && ((bool)item.IsFileSystem || !(bool)item.IsFolder))continue;
                    bool folder=item.IsFolder;
                    labels.Add(new Entry((folder?"▸  ":"    ")+(string)item.Name,folder));_entries.Add(item);
                }
                return (labels,root:_history.Count==0);
            });
            if(_closed)return;
            _deviceFolder=!result.root;_items.ItemsSource=result.labels;_back.IsEnabled=!result.root;
            _status.Text=result.root?"Unlock your device and enable file transfer. Open a device to browse.":"Double-click to browse. Select files or folders to copy. Send files requires a writable folder.";
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){_items.ItemsSource=null;_status.Text=ex.Message;}
        finally{Busy(false);}
    }
    private async void Upload()
    {
        if(_closed || _busy || !_deviceFolder)return;
        var picker=new Microsoft.Win32.OpenFileDialog{Multiselect=true,Title="Choose files to send to this device folder"};
        if(picker.ShowDialog(this)!=true)return;
        var paths=picker.FileNames;
        if(MessageBox.Show(this,$"Send {paths.Length} file(s) to the current device folder?\n"+string.Join("\n",paths.Take(6)),
            "Copy to device",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        Busy(true);
        try
        {
            var worker=await _worker.Task;
            await worker.InvokeAsync(()=>{foreach(var path in paths)_folder!.CopyHere(path,0);});
            _status.Text="Upload requested. Check the device and Windows progress, then refresh.";
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){_status.Text=ex.Message;}
        finally{Busy(false);}
    }
    private async void Copy()
    {
        if(!CanCopy || _closed)return;
        var indexes=Enumerable.Range(0,_items.Items.Count).Where(i=>_items.SelectedItems.Contains(_items.Items[i])).ToArray();
        var picker=new Microsoft.Win32.OpenFolderDialog{Title="Copy selected device items to"};
        if(picker.ShowDialog(this)!=true)return;
        string target=picker.FolderName;
        Busy(true);
        try
        {
            var worker=await _worker.Task;
            await worker.InvokeAsync(()=>{dynamic folder=_shell!.NameSpace(target);foreach(int index in indexes)folder.CopyHere(_entries[index],0);});
            _status.Text="Copy requested. Check Windows progress and the destination for completion.";
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){_status.Text=ex.Message;}
        finally{Busy(false);}
    }
}
