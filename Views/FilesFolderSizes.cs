using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class FilesWindow
{
    private string? _sizeSettings;
    internal bool ShowFolderSizes {get;private set;}
    internal bool ShowHidden {get;private set;}
    internal bool CanSizeFolders=>ShowFolderSizes && !_closed && !_writing && _usage==null &&
        WindowState!=WindowState.Minimized;
    // The two panes share one reader, even if navigation cancels a slow read.
    internal SemaphoreSlim SizeReader {get;}=new(1,1);

    private void LoadSizeChoice()
    {
        // Keep the disposable trial and windowed shell preview isolated.
        if(_shell && DesktopActive==null)return;
        try
        {
            var prefs=FilesViewOptions.Load(Profile.Folder);
            ShowFolderSizes=prefs.ShowFolderSizes;
            ShowHidden=prefs.ShowHidden;
            SetView(prefs.ThumbnailSize,save:false);
            _sizeSettings=Profile.Folder;
        }
        catch(Exception e) when(Expected(e))
        {ShowNotice("Couldn’t load Files preferences. Changes will last for this window only.");}
    }

    internal void AddSizeChoice(ContextMenu menu)
    {
        var choice=AddAction(menu,"Show folder sizes",ToggleFolderSizes);
        choice.IsCheckable=true;
        choice.IsChecked=ShowFolderSizes;
        choice.ToolTip="Measure visible local folders in the background. Sorting by Size measures all folders in the filtered list.";
        if(choice.Icon is TextBlock icon)icon.Text=ShowFolderSizes?"\uE73E":"\uE739";
    }

    private void ToggleFolderSizes()
    {
        ShowFolderSizes=!ShowFolderSizes;
        SaveView();
        foreach(var pane in _pages.SelectMany(page=>page.Panes()))pane.SizeChoiceChanged();
    }

    private void SaveView()
    {
        if(_sizeSettings!=null)
        {
            try { new FilesViewOptions(ShowFolderSizes) { ShowHidden=ShowHidden, ThumbnailSize=_viewMode }.Save(_sizeSettings); }
            catch(Exception e) when(Expected(e))
            {ShowNotice("View changed for this window. Daybreak couldn’t save the preference.");}
        }
    }

    private void AddHiddenChoice(ContextMenu menu)
    {
        var choice=AddAction(menu,"Show hidden and system items",()=>
        {
            ShowHidden=!ShowHidden;
            SaveView();
            foreach(var pane in _pages.SelectMany(page=>page.Panes()))pane.RefreshVisibility();
        });
        choice.IsCheckable=true;
        choice.IsChecked=ShowHidden;
        choice.ToolTip="Show protected items in Files. This does not change Windows attributes or transfer options.";
        if(choice.Icon is TextBlock icon)icon.Text=ShowHidden?"\uE73E":"\uE739";
    }

    private void UpdateSizeWork()
    {
        if(!ShowFolderSizes || _current==null)return;
        foreach(var pane in _current.Panes())pane.QueueSizes();
    }
}

internal sealed partial class FilePane
{
    private readonly HashSet<TextBlock> _sizeCells=[];
    private Dictionary<FileItem,FolderSize>? _measured;
    private CancellationTokenSource? _sizing;
    private DispatcherTimer? _sizeDelay;

    private void InitSizes()
    {
        var menu=FilesWindow.FileMenu();
        SizeHeader.ContextMenu=menu;
        SizeHeader.ContextMenuOpening+=(_,_)=>{menu.Items.Clear();_host.AddSizeChoice(menu);};
        SizeHeaderHint();
        IsVisibleChanged+=(_,_)=>QueueSizes();
        SizeHeader.IsVisibleChanged+=(_,_)=>QueueSizes();
        Items.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((_,e)=>
        {
            if(_host.ShowFolderSizes && _order!="Size" && (e.VerticalChange!=0 || e.ViewportHeightChange!=0))
                QueueSizes();
        }));
    }

    private void SizeHeaderHint()
    {
        SizeHeader.ToolTip=_host.ShowFolderSizes?
            "Folder sizes on. Sort to measure all matching folders. Right-click to turn off.":
            "Sort by size. Right-click to show folder sizes.";
        SizeHeader.Foreground=_host.ShowFolderSizes?Theme.Accent:Theme.Muted;
    }

    internal void SizeChoiceChanged()
    {
        StopSizes(clear:true);
        SizeHeaderHint();
        PaintSizes();
        if(_order=="Size" && !Loading && IsVisible)_=Filter(false);
        else QueueSizes();
    }

    private void SizeCellLoaded(object sender,RoutedEventArgs args)
    {
        var cell=(TextBlock)sender;
        _sizeCells.Add(cell);
        PaintSize(cell);
    }
    private void SizeCellUnloaded(object sender,RoutedEventArgs args)=>_sizeCells.Remove((TextBlock)sender);
    private void SizeCellChanged(object sender,DependencyPropertyChangedEventArgs args)=>PaintSize((TextBlock)sender);

    private void PaintSize(TextBlock cell)
    {
        cell.ToolTip=null;
        if(cell.DataContext is not FileItem item){cell.Text="";return;}
        if(!item.IsFolder || !_host.ShowFolderSizes || item.OnShare)
        {
            cell.Text=item.SizeLabel;
            return;
        }
        if(_measured!=null && _measured.TryGetValue(item,out var measured))
        {
            cell.Text=measured.Label;
            cell.ToolTip=measured.Hint;
        }
        else
        {
            cell.Text="…";
            cell.ToolTip="Calculating the size of local files in this folder…";
        }
    }

    private void PaintSizes()
    {
        foreach(var cell in _sizeCells)PaintSize(cell);
    }

    private void StopSizes(bool clear=false)
    {
        _sizeDelay?.Stop();
        _sizing?.Cancel();
        _sizing=null;
        if(clear)_measured=null;
    }

    private bool CanMeasure=>_host.CanSizeFolders && !_closed && !Loading &&
        IsVisible && SizeHeader.IsVisible &&
        Folder is {} folder && !FileShares.IsShare(folder);

    internal void QueueSizes()
    {
        StopSizes();
        if(!CanMeasure)return;
        if(_sizeDelay==null)
        {
            _sizeDelay=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(275)};
            _sizeDelay.Tick+=MeasureRows;
        }
        _sizeDelay.Start();
    }

    private bool InView(TextBlock cell)
    {
        if(!cell.IsVisible || !Items.IsAncestorOf(cell))return false;
        var y=cell.TranslatePoint(new Point(),Items).Y;
        return y+cell.ActualHeight>0 && y<Items.ActualHeight;
    }

    private async void MeasureRows(object? sender,EventArgs args)
    {
        _sizeDelay!.Stop();
        if(!CanMeasure || Items.ItemsSource is not FileItem[] rows)return;
        var cache=_measured??=new(ReferenceEqualityComparer.Instance);
        bool needed(FileItem item)=>item.IsFolder && !item.OnShare && !cache.ContainsKey(item);
        var visible=_sizeCells.Where(InView).OrderBy(cell=>cell.TranslatePoint(new Point(),Items).Y)
            .Select(cell=>cell.DataContext).OfType<FileItem>().Where(needed).ToArray();
        var work=_order=="Size"?visible.Concat(rows.Where(needed)).Distinct<FileItem>(ReferenceEqualityComparer.Instance).ToArray():visible;
        if(work.Length==0)return;
        using var job=_sizing=new CancellationTokenSource();
        var token=job.Token;
        try
        {
            int index=0;
            // Complete small folders together. Return to the dispatcher between
            // batches so a large sort doesn't crowd out input or the other pane.
            var batch=new List<(FileItem Item,FolderSize Total)>(32);
            while(index<work.Length)
            {
                token.ThrowIfCancellationRequested();
                await _host.SizeReader.WaitAsync(token);
                batch.Clear();
                try
                {
                    await Task.Run(()=>
                    {
                        long start=Stopwatch.GetTimestamp();
                        do
                        {
                            var item=work[index++];
                            void Progress(long bytes)=>Dispatcher.InvokeAsync(()=>
                            {
                                if(_sizing!=job || token.IsCancellationRequested || cache.ContainsKey(item))return;
                                foreach(var cell in _sizeCells)
                                    if(ReferenceEquals(cell.DataContext,item))cell.Text=FileItem.FormatLength(bytes)+"…";
                            },DispatcherPriority.Background);
                            batch.Add((item,FileInventory.MeasureFolder(item,token,Progress)));
                        }
                        while(index>visible.Length && index<work.Length && batch.Count<32 &&
                            Stopwatch.GetElapsedTime(start).TotalMilliseconds<35);
                    },token);
                }
                finally{_host.SizeReader.Release();}
                if(token.IsCancellationRequested || _sizing!=job)return;
                foreach(var (item,total) in batch)cache[item]=total;
                foreach(var cell in _sizeCells)
                    if(cell.DataContext is FileItem {IsFolder:true} item && cache.ContainsKey(item))PaintSize(cell);
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
            // Reorder once after the batch, never under every arriving result.
            if(_sizing==job && _order=="Size")await Filter(false);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception e) when(FilesWindow.Expected(e))
        {
            if(_sizing==job)_host.ShowNotice("Some folder sizes are unavailable. Refresh to retry.");
        }
        finally{if(_sizing==job)_sizing=null;}
    }
}
