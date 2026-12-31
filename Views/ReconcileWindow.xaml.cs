using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Daybreak;

internal sealed partial class ReconcileWindow:Window
{
    private readonly Stack<(FileItem A,FileItem B)> _parents=[];
    private CancellationTokenSource? _job;
    private FileItem? _a,_b;
    private readonly bool _collision;
    private bool _closed;
    private static readonly SemaphoreSlim Reader=new(1,1);

    internal ReconcileWindow(FilesWindow owner,FileItem left,FileItem? right,string? existing)
    {
        InitializeComponent();
        Owner=owner;
        _collision=existing!=null;
        var work=SystemParameters.WorkArea;
        Width=Math.Min(work.Width,Width);Height=Math.Min(work.Height,Height);
        MinWidth=Math.Min(work.Width,MinWidth);MinHeight=Math.Min(work.Height,MinHeight);
        Loaded+=(_,_)=>Read(left,right,existing);
        Closed+=(_,_)=>{_closed=true;_job?.Cancel();};
    }

    private static void Describe(FileItem? file,string path,string label,TextBlock title,TextBlock metadata,TextBlock location)
    {
        title.Text=label+"   "+Path.GetFileName(path);
        title.ToolTip=path;
        location.Text=Path.GetDirectoryName(path);
        location.ToolTip=path;
        metadata.Text=file==null?"Checking…":$"{(file.IsFolder?"Folder":file.SizeLabel)}   ·   {file.ModifiedUtc.ToLocalTime():g}";
        metadata.ToolTip=file==null?null:$"{(file.IsFolder?"Folder":$"{file.Size:N0} bytes")}   ·   {file.ModifiedUtc.ToLocalTime():G}";
    }

    private static FileItem Current(FileItem? file,string path)
    {
        var current=FileBatch.Pick(path);
        if(file!=null && (file.IsFolder?file with {ModifiedUtc=current.ModifiedUtc}:file)!=current)
            throw new IOException("The selection changed. Refresh Files before comparing again.");
        return current;
    }

    private async void Read(FileItem left,FileItem? right,string? existing=null)
    {
        if(_closed)return;
        _job?.Cancel();
        using var job=_job=new CancellationTokenSource();
        var token=job.Token;
        string path=right?.Path??existing!;
        Describe(left,left.Path,_collision?"A · Incoming":"A",A,AMeta,APath);
        Describe(right,path,_collision?"B · Existing":"B",B,BMeta,BPath);
        Back.Visibility=_parents.Count==0?Visibility.Collapsed:Visibility.Visible;
        Inspect.Visibility=ChildrenList.Visibility=Visibility.Collapsed;
        ChildrenList.ItemsSource=null;
        Report.Visibility=Visibility.Visible;
        Body.Text="You can close this window to stop the comparison.";
        Report.ScrollToTop();
        Headline.Text="Comparing…";
        Subtitle.Text="Neither version will be changed.";
        try
        {
            await Reader.WaitAsync(token);
            try
            {
                var (a,b)=await Task.Run(()=>(Current(left,left.Path),Current(right,path)),token);
                if(token.IsCancellationRequested)return;
                _a=a;_b=b;
                Describe(a,a.Path,_collision?"A · Incoming":"A",A,AMeta,APath);
                Describe(b,b.Path,_collision?"B · Existing":"B",B,BMeta,BPath);
                if(a.IsFolder!=b.IsFolder)
                {
                    Headline.Text="A file and a folder share this name";
                    Body.Text="They have different types. Moving will keep both items separately.";
                    return;
                }
                if(a.IsFolder)
                {
                    var result=await Task.Run(()=>
                    {
                        var x=FileBrowser.Browse(a.Path,token);
                        var y=FileBrowser.Browse(b.Path,token);
                        Current(a,a.Path);Current(b,b.Path);
                        if(x.Truncated || y.Truncated)throw new IOException("A folder listing is incomplete. Select a smaller folder.");
                        return (Pairs:FileReconcile.Pairs(x.Items,y.Items),Skipped:x.Skipped+y.Skipped);
                    },token);
                    if(token.IsCancellationRequested)return;
                    int common=result.Pairs.Count(p=>p.Left!=null && p.Right!=null);
                    Headline.Text=$"{common:N0} shared names   ·   {result.Pairs.Count(p=>p.Right==null):N0} only in A   ·   {result.Pairs.Count(p=>p.Left==null):N0} only in B";
                    Subtitle.Text="Select a pair to compare contents. Matching names and sizes do not prove equality."+
                        (result.Skipped>0?$"   {result.Skipped:N0} hidden or unavailable.":"");
                    if(result.Pairs.Length==0){Body.Text="No visible items in either folder.";return;}
                    Report.Visibility=Visibility.Collapsed;
                    Inspect.Visibility=ChildrenList.Visibility=Visibility.Visible;
                    ChildrenList.ItemsSource=result.Pairs;
                    ChildrenList.SelectedIndex=0;
                    ChildrenList.Focus();
                    return;
                }

                Subtitle.Text=FileReconcile.Recency(a,b);
                var clock=Stopwatch.StartNew();
                void Progress(long n)
                {
                    if(clock.ElapsedMilliseconds<350)return;
                    clock.Restart();
                    Dispatcher.InvokeAsync(()=>
                    {
                        if(_job==job && !_closed && a.Size>0)Headline.Text=$"Comparing bytes   {(double)n/a.Size:P0}";
                    });
                }
                var resultFile=await Task.Run(()=>FileShares.Compare(a,b,token,
                    (one,two)=>ReconcileMedia.Compare(a,b,one,two,token),Progress),token);
                if(token.IsCancellationRequested)return;
                Headline.Text=resultFile.Verdict;
                Body.Text=resultFile.Detail;
            }
            finally{Reader.Release();}
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception e)when(FilesWindow.Expected(e))
        {
            if(token.IsCancellationRequested)return;
            Headline.Text="Comparison unavailable";
            Body.Text=e.Message;
            Subtitle.Text="No version has been changed.";
        }
        finally{if(_job==job)_job=null;}
    }

    private void Selection(object sender,SelectionChangedEventArgs e)=>
        Inspect.IsEnabled=ChildrenList.SelectedItem is FilePair{CanCompare:true};
    private void Drill(object sender,RoutedEventArgs args)
    {
        if(_job!=null || _a==null || _b==null || ChildrenList.SelectedItem is not FilePair {CanCompare:true} row)return;
        _parents.Push((_a,_b));
        Read(row.Left!,row.Right);
    }
    private void OpenPair(object sender,MouseButtonEventArgs args)
    {
        if(args.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(ChildrenList,source) is ListBoxItem)
            Drill(sender,args);
    }
    private void GoBack(object sender,RoutedEventArgs args)
    {
        if(_parents.TryPop(out var previous))Read(previous.A,previous.B);
    }
    private void CloseClick(object sender,RoutedEventArgs e)=>Close();
    private void Keys(object sender,KeyEventArgs args)
    {
        if(args.Key==Key.Escape)Close();
        else if(args.Key==Key.Back)GoBack(sender,args);
        else if(args.Key==Key.Enter && ChildrenList.IsKeyboardFocusWithin && !args.IsRepeat)Drill(sender,args);
        else return;
        args.Handled=true;
    }
}
