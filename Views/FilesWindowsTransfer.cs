using System;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

using static Daybreak.FileClipboard;
namespace Daybreak;

internal sealed partial class FilesWindow
{
    private System.Threading.CancellationTokenSource? _snapshotCancel;
    private uint _clipboardNumber;
    private static readonly System.Collections.Generic.Dictionary<FilesWindow,(int Done,int Total)> Jobs=[];
    internal static double? TotalProgress=>Jobs.Count==0?null:
        Jobs.Values.Sum(j=>(double)j.Done)/Jobs.Values.Sum(j=>(double)j.Total);
    private void FileProgress(int done,int total)
    {
        if(total>0)Jobs[this]=(done,total);else Jobs.Remove(this);
        TaskbarItemInfo??=new System.Windows.Shell.TaskbarItemInfo();
        TaskbarItemInfo.ProgressState=total==0?System.Windows.Shell.TaskbarItemProgressState.None:
            done==0?System.Windows.Shell.TaskbarItemProgressState.Indeterminate:System.Windows.Shell.TaskbarItemProgressState.Normal;
        if(total>0)TaskbarItemInfo.ProgressValue=(double)done/total;
    }
    private bool _transferring,_pauseNext,_stopNext;
    private TaskCompletionSource<bool>? _pauseSignal;
    private bool DesktopFiles=>!_shell || DesktopActive?.Invoke()==true;
    private bool HasPaste=>_pending!=null || DesktopFiles && IsClipboardFormatAvailable(15);
    private static string LedgerFolder=>Path.Join(Profile.Folder,"file-transfers");

    private void PublishFiles(Transfer selection)
    {
        if(!DesktopFiles)return;
        _clipboardNumber=0;
        FileClipboard.Publish(selection.Rows.Select(r=>r.Path).ToArray(),selection.Move);
        _clipboardNumber=GetClipboardSequenceNumber();
    }

    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    private void CancelPending()
    {
        // Never clear a newer selection made by another application.
        uint owned=_clipboardNumber;
        _pending=null;
        _clipboardNumber=0;
        if(owned==0 || !OpenClipboard(new WindowInteropHelper(this).Handle))return;
        try { if(GetClipboardSequenceNumber()==owned)EmptyClipboard(); }
        finally { CloseClipboard(); }
    }

    private void ClipboardUpdate()
    {
        if(!DesktopFiles || _current==null || _closed)return;
        if(!_transferring && _clipboardNumber!=0 && GetClipboardSequenceNumber()!=_clipboardNumber)
        {
            _pending=null;
            _clipboardNumber=0;
        }
        Changed(Current);
    }

    private void PasteWindows(string folder)
    {
        try
        {
            uint before=GetClipboardSequenceNumber();
            if(_pending!=null && before!=0 && before==_clipboardNumber)
            {
                ReviewWindows(new(_pending.Rows.Select(i=>i.Path).ToArray(),folder,_pending.Move));
                return;
            }
            if(!IsClipboardFormatAvailable(15)){ShowNotice("Copy or cut files first.");return;}
            var paths=FileClipboard.Paths();
            bool move=RequestedMove();
            if(before!=GetClipboardSequenceNumber()){ShowNotice("Clipboard changed. Paste again.");return;}
            ReviewWindows(new(paths,folder,move));
        }
        catch(Exception e) when(Expected(e)){ShowNotice("File clipboard unavailable. Try again.");}
    }

    private void ReviewWindows(TransferReceipt job,string? receipt=null)
    {
        if(!DesktopFiles || _writing || _transferring || _closed){ShowNotice("Finish the current transfer first.");return;}
        if(!job.Valid || job.Next==job.Sources.Length){ShowNotice("No valid remaining items.");return;}
        if(job.Uncertain)
        {
            if(receipt==null)return;
            string uncertain=job.Sources[job.Next];
            ShowDialogCard("Check the interrupted item", $"Daybreak cannot tell whether this item finished. Check both locations. Skip leaves both copies untouched. To retry, select the item yourself.\n{uncertain}",null,"Skip this item",_=>{
                try
                {
                    using var claim=TransferReceipt.Claim(receipt);
                    var latest=job.Recheck(receipt);
                    if(latest.Next+1>=latest.Sources.Length){TransferReceipt.Forget(receipt);ShowNotice("Item skipped. Review both locations.");return;}
                    var next=latest with {Next=latest.Next+1,Uncertain=false};
                    next.Checkpoint(receipt);
                    ReviewWindows(next,receipt);
                }
                catch(Exception ex) when(Expected(ex)){ShowNotice(ex.Message);}
            },[uncertain,job.Destination]);
            return;
        }
        var remaining=job.Sources.Skip(job.Next).ToArray();
        string action=job.Move?"Move":"Copy";
        string note=receipt!=null?"Recheck both locations. The first remaining item may be partially complete.":
            "Windows handles merges and hidden files. Cloud files may download. Daybreak Undo does not cover this job.";
        ShowDialogCard($"{action} {CountLabel(remaining.Length)} with Windows?",
            $"To {job.Destination}\n{note}"+(job.Move?" Moved originals leave the source.":""),
            null,action,_=>RunTransfer(job,receipt,KeepBoth.IsChecked==true),remaining);
        CheckContents.IsChecked=job.CheckContents;
        CheckContents.IsEnabled=receipt==null;
        CheckContents.Visibility=job.Sources.Any(FileShares.IsShare)?Visibility.Collapsed:Visibility.Visible;
        KeepBoth.Visibility=Visibility.Visible;
        KeepBoth.IsChecked=job.KeepBoth;
        SizePlan();
    }

    private async void RunTransfer(TransferReceipt job,string? receipt,bool keepBoth)
    {
        if(_closed||Writing||!DesktopFiles)return;
        using var cancel=_snapshotCancel=new System.Threading.CancellationTokenSource();
        job=job with {KeepBoth=keepBoth,CheckContents=receipt==null?CheckContents.IsChecked==true:job.CheckContents};
        JobLabel.Text=job.CheckContents?"Checking source contents...":"Preparing transfer...";
        uint cut=job.Move && receipt==null && _pending is {Move:true} pending &&
            pending.Rows.Select(r=>r.Path).SequenceEqual(job.Sources,StringComparer.OrdinalIgnoreCase) ? _clipboardNumber : 0;
        _transferring=true;
        _pending=null;_stopNext=_pauseNext=false;
        Changed(Current);
        PauseTransfer.Content="Pause after item";
        TransferStrip.Visibility=Visibility.Visible;
        var file=receipt??Path.Join(LedgerFolder,Guid.NewGuid().ToString("N")+".json");
        int completed=0,skipped=0;
        try
        {
            FileProgress(job.Next,job.Sources.Length);
            using var claim=TransferReceipt.Claim(file);
            job=await Task.Run(()=>receipt==null?job.Save(file,cancel.Token):job.Recheck(file));
            while(job.Next<job.Sources.Length && !_stopNext)
            {
                if(_pauseNext)
                {
                    JobLabel.Text="Paused at item "+(job.Next+1);
                    _pauseSignal=new(TaskCreationOptions.RunContinuationsAsynchronously);
                    await _pauseSignal.Task;
                    _pauseSignal=null;
                    if(_stopNext)break;
                }
                if(!DesktopFiles)break;
                var path=job.Sources[job.Next];
                JobLabel.Text=$"{(job.Move?"Moving":"Copying")} {job.Next+1} of {job.Sources.Length} · {Path.GetFileName(path)}";
                JobLabel.ToolTip=path+"\n"+job.Destination;
                try
                {
                    await Task.Run(()=>job.BeginItem(file,receipt!=null,cancel.Token));
                    if(!await WindowsTransfer.Run(path,job.Destination,job.Move,keepBoth))break;
                    completed++;
                }
                catch(Exception ex) when(Expected(ex))
                {
                    var answer=MessageBox.Show(this,$"{path}\n{ex.Message}\n\nYes — retry this item\nNo — skip it\nCancel — stop and keep the recovery entry",
                        "Transfer interrupted",MessageBoxButton.YesNoCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel);
                    if(answer==MessageBoxResult.Yes)
                    {
                        if(TransferReceipt.Read(file).Uncertain){ShowNotice("Check the interrupted item before retrying.");break;}
                        continue;
                    }
                    if(answer!=MessageBoxResult.No)break;
                    skipped++;
                }
                job=job with {Next=job.Next+1};
                FileProgress(job.Next,job.Sources.Length);
                if(job.Next<job.Sources.Length)await Task.Run(()=>job.Checkpoint(file));
            }
            if(job.Next==job.Sources.Length)
            {
                TransferReceipt.Forget(file);
                if(cut!=0 && cut==_clipboardNumber)CancelPending();
            }
            ShowNotice($"Windows processed {completed:N0} selections · {skipped:N0} skipped."+
                (job.Next<job.Sources.Length?" Use More → Recover transfer to review remaining paths.":" Check the destination for any items skipped in Windows."));
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){ShowNotice("Stopped before starting the next selection.");}
        catch(Exception ex) when(Expected(ex)){ShowNotice("Transfer interrupted. Check both locations. "+ex.Message);}
        finally
        {
            _snapshotCancel=null;
            _transferring=false;
            FileProgress(0,0);
            TransferStrip.Visibility=Visibility.Collapsed;
            if(!_closed)
            {
                foreach(var pane in _pages.SelectMany(t=>t.Panes()))
                    if(!pane.Loading && pane.Folder is {} folder &&
                        (Same(folder,job.Destination)||job.Sources.Any(p=>Same(Path.GetDirectoryName(p),folder))))pane.Reload();
                Changed(Current);
            }
        }
    }

    private void AddRecovery(ContextMenu menu)
    {
        if(!DesktopFiles||_transferring)return;
        try
        {
            if(!Directory.Exists(LedgerFolder))return;
            foreach(var file in Directory.EnumerateFiles(LedgerFolder,"*.json").Where(f=>Guid.TryParseExact(Path.GetFileNameWithoutExtension(f),"N",out _)).OrderByDescending(File.GetLastWriteTimeUtc))
            {
                string stamp=File.GetLastWriteTime(file).ToString("g");
                AddAction(menu,"Recover transfer · "+stamp,()=>{
                    try{using var claim=TransferReceipt.Claim(file);ReviewWindows(TransferReceipt.Read(file),file);}
                    catch(Exception e) when(e is not OutOfMemoryException){ShowNotice("This transfer is active, unreadable or predates identity checks. Check both locations before starting again.");}
                });
                AddAction(menu,"Forget transfer · "+stamp,()=>{
                    if(MessageBox.Show(this,"Forget this pending transfer? Files on both sides remain untouched.",stamp,
                        MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                        try{using var claim=TransferReceipt.Claim(file);TransferReceipt.Forget(file);}catch(Exception e) when(Expected(e)){ShowNotice(e.Message);}
                });
            }
        }
        catch(Exception e) when(Expected(e)){ShowNotice("Recovery records unavailable.");}
    }

    private void PauseJob(object sender,RoutedEventArgs e)
    {
        _pauseNext=!_pauseNext;
        PauseTransfer.Content=_pauseNext?"Resume":"Pause after item";
        if(!_pauseNext)_pauseSignal?.TrySetResult(true);
    }
    private void StopJob(object sender,RoutedEventArgs e)
    {
        _stopNext=true;
        _snapshotCancel?.Cancel();
        _pauseSignal?.TrySetResult(true);
        JobLabel.Text="Stopping after current item. Use Cancel in Windows to interrupt it.";
    }
}
