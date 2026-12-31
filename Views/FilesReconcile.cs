using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Daybreak;

internal sealed partial class FilesWindow
{
    private sealed record ReviewItem(FileItem Incoming,string Existing,string Target)
    {
        internal bool Renamed=>Existing!=Target;
        public override string ToString()=>Renamed?Incoming.Name+"   →   "+Path.GetFileName(Target):Incoming.Name;
    }
    private ReviewItem[]? _moveReview;

    private async void PreviewMove(Transfer transfer,string directory,string detail)
    {
        var items=transfer.Rows;
        string[]? reviewed=null;
        ShowDialogCard($"Move {transfer.Label}?","Checking destination names…",null,"Move",_=>
        {
            if(reviewed==null)return;
            bool project=FileShares.IsShare(directory) && ProjectMove.IsChecked==true;
            Change("Move",(token,progress)=>_history.Transfer(items,directory,true,token,progress,reviewed,project),
                directory,items,transfer);
        },[]);
        if(FileShares.IsShare(directory))ProjectMove.Visibility=Visibility.Visible;
        Confirm.IsEnabled=false;
        int id=_dialog;
        using var job=_previewJob=new CancellationTokenSource();
        try
        {
            var targets=await Task.Run(()=>FileShares.MoveTargets(items,directory,job.Token),job.Token)
                .WaitAsync(TimeSpan.FromSeconds(30),job.Token);
            if(_closed || id!=_dialog)return;
            var plan=items.Select((item,i)=>new ReviewItem(item,Path.Join(directory,item.Name),targets[i])).ToArray();
            int count=plan.Count(r=>r.Renamed);
            Explanation.Text=detail;
            Explanation.ToolTip=detail;
            if(count>0)
            {
                DialogTitle.Text=count==1?"Keep both versions?":$"Keep both versions for {count:N0} conflicts?";
                DialogTitle.ToolTip=DialogTitle.Text;
                Confirm.Content=Confirm.ToolTip="Move and keep both";
                _moveReview=plan.OrderByDescending(item=>item.Renamed).ToArray();
                Plan.ItemsSource=_moveReview;
                ReviewVersions.Visibility=Visibility.Visible;
                Plan.SelectedIndex=0;
            }
            else Plan.ItemsSource=items.Select(item=>item.Path).ToArray();
            SizePlan();
            reviewed=targets;
            Confirm.IsEnabled=true;
        }
        catch(OperationCanceledException) when(job.IsCancellationRequested){}
        catch(Exception ex) when(Expected(ex))
        {
            job.Cancel();
            if(!_closed && id==_dialog)
            {
                Explanation.Text=ex is TimeoutException?"Destination didn’t respond. No items moved.":ex.Message;
                Explanation.ToolTip=Explanation.Text;
            }
        }
        finally{if(_previewJob==job)_previewJob=null;}
    }

    private void ReviewMoveClick(object sender,RoutedEventArgs args)
    {
        if(_moveReview==null || Plan.SelectedItem is not ReviewItem {Renamed:true} row)return;
        new ReconcileWindow(this,row.Incoming,null,row.Existing).ShowDialog();
    }

    private void AddReconcile(ContextMenu menu)
    {
        if(Current.Loading || Current.SelectedCount is <1 or >2 || FileShares.IsServer(Current.Folder))return;
        var selected=Current.Selection();
        var first=selected[0];
        FileItem? second=null;
        if(selected.Length==2)second=selected[1];
        else if(Other is {Loading:false,SelectedCount:1,Selected:{} other} && other.FileId!=Guid.Empty && other.Path!=first.Path)
            second=other;
        else if(FileReconcile.OriginalName(first) is {} name)
            second=Current.Items.Items.Cast<FileItem>().FirstOrDefault(i=>Same(i.Name,name));
        bool ready=second!=null && first.Path!=second.Path && first.IsFolder==second.IsFolder;
        var command=AddAction(menu,"Reconcile…",()=>
        {
            if(ready && !_closed && !_writing)new ReconcileWindow(this,first,second,null).ShowDialog();
        },ready);
        ToolTipService.SetShowOnDisabled(command,true);
        command.ToolTip=ready?$"Compare {first.Name} and {second!.Name} without changing either.":
            "Select two files or two folders. You can also select one in each pane.";
    }
}
