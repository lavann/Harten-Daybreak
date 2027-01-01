using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;

namespace Daybreak;

internal sealed partial class FilesWindow
{
    [DllImport("mpr.dll")] private static extern int WNetConnectionDialog(nint owner,uint type);
    [DllImport("mpr.dll")] private static extern int WNetDisconnectDialog(nint owner,uint type);
    private void SetupDevices(object? sender,EventArgs args)
    {
        if(!DesktopFiles)return;
        DeviceTools.Visibility=Visibility.Visible;
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(DeviceEvent);
    }
    private bool _deviceRefresh;
    private nint DeviceEvent(nint hwnd,int msg,nint wp,nint lp,ref bool handled)
    {
        if(msg==0x219 && (wp==0x8000 || wp==0x8004) && !_deviceRefresh)
        {
            _deviceRefresh=true;
            Dispatcher.InvokeAsync(async ()=>{await Task.Delay(600);_deviceRefresh=false;if(!_closed)await LoadDrives();});
        }
        return 0;
    }
    private void StorageMenu(object sender,RoutedEventArgs e)
    {
        if(!DesktopFiles)return;
        var menu=FileMenu();
        AddAction(menu,"Refresh devices",()=>_=LoadDrives());
        AddAction(menu,"Map network drive…",()=>NetworkDialog(true));
        AddAction(menu,"Disconnect drive…",()=>NetworkDialog(false),!Writing);
        AddAction(menu,"Phones and cameras…",()=>new PortableFolders(this).ShowDialog());
        try
        {
            using var root=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            foreach(var key in root?.GetSubKeyNames()??[])
            {
                using var distro=root!.OpenSubKey(key);
                if(distro?.GetValue("DistributionName") is not string name ||
                   name.Length==0 || name.Any(c=>!char.IsLetterOrDigit(c) && !"-._".Contains(c)))continue;
                AddAction(menu,"Linux · "+name,()=>_=Current.Navigate(@"\\wsl.localhost\"+name));
            }
        }
        catch(Exception ex) when(Expected(ex)){ShowNotice(ex.Message);}
        menu.PlacementTarget=DeviceTools;menu.IsOpen=true;
    }
    private void NetworkDialog(bool map)
    {
        if(!DesktopFiles || (!map && Writing))return;
        nint owner=new WindowInteropHelper(this).Handle;
        int result=map?WNetConnectionDialog(owner,1):WNetDisconnectDialog(owner,1);
        if(result==0)_=LoadDrives();
        else if(result!=-1 && result!=1223)ShowNotice(new System.ComponentModel.Win32Exception(result).Message);
    }
    private void DriveActions(string path)
    {
        if(!DesktopFiles)return;
        try
        {
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true)!)!;
            dynamic drives=shell.NameSpace(17);
            foreach(dynamic drive in drives.Items())
                if(Same((string)drive.Path,path)){ShowVerbs(drive);return;}
            ShowNotice("Drive unavailable.");
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){ShowNotice(ex.Message);}
    }
    private void CloudPin(FileItem row,bool keep)
    {
        if(!DesktopFiles || Writing || !row.Cloud || row.OnShare || row.IsFolder)return;
        ShowDialogCard(keep?"Keep offline?":"Make online-only?",row.Path+
            (keep?"\nThe cloud provider may download this file.":"\nThe provider may remove the local copy. Internet access will be required."),
            null,keep?"Keep offline":"Online only",async _=>{
            try
            {
                if(!DesktopFiles || !await Task.Run(()=>FileInventory.CheckVisibleFile(row,default,default)) || _closed)
                {ShowNotice("Refresh and select the file again.");return;}
                var start=new ProcessStartInfo(Path.Join(Environment.SystemDirectory,"attrib.exe"))
                    {UseShellExecute=false,CreateNoWindow=true,ArgumentList={keep?"+P":"-P",keep?"-U":"+U",row.Path}};
                using var child=Process.Start(start)!;
                await child.WaitForExitAsync();
                if(_closed)return;
                ShowNotice(child.ExitCode==0?"Request sent. The cloud provider controls local availability.":"The provider refused this change.");
                Current.Reload();
            }
            catch(Exception ex) when(Expected(ex)){ShowNotice(ex.Message);}
        });
    }
}
