using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class FilesWindow
{
    private sealed class OperationProgress : IProgress<string>
    {
        internal volatile string Text = "Checking the selection…";
        public void Report(string value) => Text = value;
    }

    private CancellationTokenSource? _operation;

    private void CancelWork(object sender, RoutedEventArgs e)
    {
        if (_operation == null) return;
        CancelJob.IsEnabled = false;
        _operation.Cancel();
        BusyDetail.Text = "Stopping after the current step…";
    }

    private async void Change(string action, Func<CancellationToken, IProgress<string>, string[]> operation,
        string? destination, FileItem[]? originals = null, Transfer? transfer = null)
    {
        if (_writing || _closed) return;
        using var job = _operation = new CancellationTokenSource();
        var progress = new OperationProgress();
        _writing = true;
        UpdateSizeWork();
        Workspace.IsEnabled = false;
        NoticeBar.Visibility = Visibility.Collapsed;
        BusyTitle.Text = action;
        if(action==PermanentAction)progress.Report("Deleting selected items…");
        BusyDetail.Text = progress.Text;
        CancelJob.IsEnabled = true;
        BusyPanel.Visibility = Visibility.Visible;
        CancelJob.Focus();
        Changed(Current);
        // Coalesce progress rather than queueing an update for every file.
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) => { if (!job.IsCancellationRequested) BusyDetail.Text = progress.Text; };
        timer.Start();
        string[] result = [];
        string? problem = null;
        try
        {
            try
            {
                result = await Task.Run(() => operation(job.Token, progress));
            }
            catch (OperationCanceledException) when (job.IsCancellationRequested)
            {
                problem = $"{action} cancelled. Check completed items before retrying.";
            }
            catch (Exception ex) when (Expected(ex))
            {
                problem = $"{action} stopped. {ex.Message}";
            }
            if (_closed) return;
            timer.Stop();
            CancelJob.IsEnabled = false;
            BusyDetail.Text = "Refreshing folders…";
            if ((transfer == _pending && problem == null) || originals != null || action is "Undo" or "Redo")
                _pending = null;

            // Reload the destination and any affected sources. Inactive panes
            // and tabs pointing inside a moved folder follow it as well.
            var affected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (destination != null) affected.Add(destination);
            if (originals != null)
                foreach (var row in originals) affected.Add(Path.GetDirectoryName(row.Path)!);
            foreach (string path in result) affected.Add(Path.GetDirectoryName(path)!);
            var changes = action is "Rename" or "Move" or "Undo" or "Redo" ? _history.Relocations : null;
            var removed = action is "Recycle" or "Undo" or "Redo" or PermanentAction ? _history.RecycledFolders : null;
            var reloads = new List<Task>();
            foreach (var pane in _pages.SelectMany(page => page.Panes()))
            {
                if (pane.Folder is not { } folder) continue;
                if (changes != null)
                    foreach (var (oldPath, newPath) in changes) pane.Relocate(oldPath, newPath);
                string path = pane.Folder!;
                if (removed is { Count: > 0 })
                    for (string? part = path; part != null; part = Path.GetDirectoryName(part))
                        if (removed.Contains(part)) { path = Path.GetDirectoryName(part)!; break; }
                if (!Same(path, folder) || affected.Contains(path) ||
                    (!FileShares.IsShare(path) && (problem != null || action is "Undo" or "Redo")))
                    reloads.Add(RefreshResult(pane, path, result));
            }
            await Task.WhenAll(reloads);
            string rename="";
            if(action=="Move" && originals!=null && result.Length==originals.Length)
            {
                var renamed=result.Where((p,i)=>Path.GetFileName(p)!=originals[i].Name).ToArray();
                if(renamed.Length>0)rename=renamed.Length==1?"Kept both · "+Path.GetFileName(renamed[0]):
                    $"Kept both versions for {renamed.Length:N0} conflicts.";
            }
            if (problem != null) ShowNotice(problem);
            else if(action==PermanentAction) NavigationNotice(Current,"Permanently deleted. No Undo.");
            else if (action is "Copy" or "Move" && (FileShares.IsShare(destination) || _history.NetworkSkipped>0))
            {
                string summary=FileShares.IsShare(destination)
                    ? (action=="Move"?"Moved verified items to the share.":"Copied to the share.")+" No Undo."
                    : "Copied visible items.";
                if(_history.NetworkSkipped>0)
                    summary+=$" Skipped {_history.NetworkSkipped:N0} hidden, linked or unavailable entries. They stayed at the source.";
                ShowNotice(rename.Length==0?summary:summary+" "+rename);
            }
            else if(rename.Length!=0)ShowNotice(rename);
            else if (action is "Copy" or "New folder" or "Extract" or "Compress" &&
                destination != null && KnownFatDrive(destination))
                ShowNotice("Completed on FAT or exFAT. This operation has no Undo.");
            string key = action switch
            {
                "Copy" => "copied", "Move" => "moved", "New folder" => "created", "Rename" => "renamed",
                PermanentAction => "deleted",
                _ => action.ToLowerInvariant()
            };
            OperationFinished?.Invoke(problem == null ? "file-" + key : "file-error",
                problem == null ? $"{action} complete." : $"{action} stopped. Check Daybreak Files for details.");
        }
        catch (Exception ex) when (Expected(ex)) { if (!_closed) ShowNotice("Refresh affected folders. " + ex.Message); }
        finally
        {
            timer.Stop();
            _writing = false;
            UpdateSizeWork();
            _operation = null;
            if (!_closed)
            {
                BusyPanel.Visibility = Visibility.Collapsed;
                Workspace.IsEnabled = true;
                Changed(Current);
                Current.Items.Focus();
            }
        }
    }

    private static async Task RefreshResult(FilePane pane, string folder, string[] paths)
    {
        string[] selected = paths.Where(p => Same(folder, Path.GetDirectoryName(p))).ToArray();
        await pane.Navigate(folder, selected.FirstOrDefault(), refresh: selected.Length == 0);
        if (selected.Length > 1 && Same(pane.Folder, folder)) pane.SelectPaths(selected);
    }
}
