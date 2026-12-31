using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;

namespace Daybreak;

// Opt-in, offscreen and disconnected. Never attach an appbar, change
// Explorer, enumerate the user's applications or load their settings.
internal static class TaskbarBenchmark
{
    [STAThread]
    public static int Main(string[] args)
    {
        if(args is not ["command" or "shell",var amount] || !int.TryParse(amount,out int count) || count is <1 or >100)
            return 2;
        bool shell=args[0]=="shell";
        int result=1;
        var application=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var xaml=File.ReadAllText("App.xaml");
        var body=xaml.Split("<Application.Resources>")[1].Split("</Application.Resources>")[0];
        application.Resources=(ResourceDictionary)XamlReader.Parse(
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">"+body+"</ResourceDictionary>");
        Theme.Apply("Harten");
        var dispatcher=Dispatcher.CurrentDispatcher;
        _=dispatcher.InvokeAsync(async ()=>{
            try
            {
                var bounds=new WorkspaceBounds(0,0,400,300);
                var groups=Enumerable.Range(1,count).Select(i=>{
                    var key=i.ToString("X64");
                    return new SwitchGroup(key,"Sample "+i,[new LiveWindow(i,1,"Example",
                        new(key,"Example","Sample "+i,"","demo",bounds,bounds,i%4==0?"Minimized":"Normal"))],i==1);
                }).ToArray();
                Window window;
                if(shell)window=new ShellHome(false).SampleDock(groups);
                else
                {
                    var bar=new DesktopTaskbar{Left=-24000,Top=-24000,Width=1440,Topmost=false};
                    var pins=new TaskbarPinController(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")),()=>{},_=>false);
                    window=bar;
                    bar.UpdateApps(true,groups,_=>null,false,false,pins);
                    bar.SetUnread(4);
                    bar.KeyboardStatus(true,false);
                }
                window.Show();
                window.UpdateLayout();
                await Task.Delay(550);
#if DIRECT_TASKBAR
                var surface=NativeTaskbar.Find(window);
                bool native=surface?.Active==true;
                if(Environment.GetEnvironmentVariable("DAYBREAK_TASKBAR")!="wpf" &&
                   (!native||surface!.DrawnButtons<4))throw new InvalidOperationException("Native drawing unavailable.");
#else
                bool native=false;
#endif
                // A fresh test process per sample. Never force a collection in the product.
                long heap=GC.GetTotalMemory(true);
                await Task.Delay(200);
                using var process=Process.GetCurrentProcess();
                var sample=DaybreakMemory.Measure(process)!.Value;
                Console.WriteLine(JsonSerializer.Serialize(new {mode=args[0],count,native,heap,
                    ram=sample.Private,commit=sample.Commit,working=sample.Resident,
                    allocations=GC.GetTotalAllocatedBytes(true)}));
                GC.KeepAlive(window);
                if(window is DesktopTaskbar desktop)desktop.Release();else window.Close();
                result=0;
            }
            catch(Exception error){Console.Error.WriteLine(error);}
            finally{dispatcher.InvokeShutdown();}
        });
        Dispatcher.Run();
        return result;
    }
}

internal sealed partial class ShellHome
{
    internal Window SampleDock(SwitchGroup[] groups)
    {
        TaskbarSlot.Children.Remove(DockFrame);
        InstalledWindows=groups.Select(g=>g.Windows[0]).ToArray();
        RefreshWindowButtons(InstalledWindows.Select((w,i)=>new ShellTarget(InstalledKey(w),"Sample "+i,
            i==0?"Active":"Open",w.Handle,w.ProcessId,null)));
        AdaptDock(1440);
        var host=new Window{WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,
            ShowActivated=false,Left=-24000,Top=-24000,WindowStartupLocation=WindowStartupLocation.Manual,
            Height=64,Width=1440,Content=DockFrame,Background=Theme.Bar};
#if DIRECT_TASKBAR
        NativeTaskbar.Attach(host,DockFrame,DockFrame.ContextMenu);
#endif
        return host;
    }
}
