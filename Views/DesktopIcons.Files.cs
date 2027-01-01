using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace Daybreak;

internal sealed partial class DesktopIcons
{
    private bool Personal(FileItem row)=>_listing?.Personal is {} dir &&
        string.Equals(Path.GetDirectoryName(row.Path),dir,StringComparison.OrdinalIgnoreCase);
    private async void IconCommand(FileItem row,Key command)
    {
        if(_disposed || Restricted || _opening || (command!=Key.C && !Personal(row)))return;
        _opening=true;
        try
        {
            if(!await Task.Run(()=>FileBrowser.IsCurrent(row)) || _disposed || Restricted)return;
            if(command is Key.C or Key.X)FileClipboard.Publish([row.Path],command==Key.X);
            else if(command==Key.F2 && FolderName(Path.GetDirectoryName(row.Path)!,row.Name) is {} name && name!=row.Name)
                await Task.Run(()=>new FileBatch().Rename([row],[name]));
            else if(command==Key.Delete && MessageBox.Show($"Move {row.Path} to the Recycle Bin?","Daybreak desktop",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                await Task.Run(()=>new FileBatch().Delete([row]));
        }
        catch(Exception e) when(FilesWindow.Expected(e)){Notify(e.Message);}
        finally{_opening=false;if(!_disposed)await RefreshAsync();}
    }

    internal static int ActivePastes {get;private set;}
    private async void DesktopPaste()
    {
        if(_disposed || Restricted || _opening || _listing?.Personal is not {} folder)return;
        _opening=true;
        try
        {
            uint before=FileClipboard.GetClipboardSequenceNumber();
            var job=new TransferReceipt(FileClipboard.Paths(),folder,FileClipboard.RequestedMove());
            if(!job.Valid || before!=FileClipboard.GetClipboardSequenceNumber()){Notify("Copy or cut files first.");return;}
            string paths=string.Join("\n",job.Sources.Take(5))+(job.Sources.Length>5?"\n…":"");
            if(MessageBox.Show($"{(job.Move?"Move":"Copy")} {job.Sources.Length} item(s) to {folder}?\n\n{paths}",
               "Daybreak desktop",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            ActivePastes++;
            try
            {
                var file=Path.Join(Profile.Folder,"file-transfers",Guid.NewGuid().ToString("N")+".json");
                using var lockFile=TransferReceipt.Claim(file);
                job=await Task.Run(()=>job.Save(file));
                while(job.Next<job.Sources.Length && !_disposed && !Restricted)
                {
                    await Task.Run(()=>job.BeginItem(file,false));
                    if(!await WindowsTransfer.Run(job.Sources[job.Next],folder,job.Move))break;
                    job=job with {Next=job.Next+1};
                    if(job.Next<job.Sources.Length)job.Checkpoint(file);
                }
                if(job.Next==job.Sources.Length)TransferReceipt.Forget(file);
                else Notify("Check both locations. Review unfinished items from More in Files.");
            }
            finally { ActivePastes--; }
        }
        catch(Exception e) when(FilesWindow.Expected(e)){Notify(e.Message);}
        finally{_opening=false;if(!_disposed)await RefreshAsync();}
    }
}
