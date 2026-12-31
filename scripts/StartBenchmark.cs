using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Markup;
using System.Windows.Threading;

namespace Daybreak;

// Opt-in, offscreen and disconnected. Never attach an appbar, change
// Explorer, enumerate the user's applications or load their settings.
internal static class StartBenchmark
{
    [STAThread]
    public static int Main(string[] args)
    {
        if(args is not ["command" or "shell"])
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
                var home=shell?new ShellHome(false):null;
                // Both versions run with the same, already painted taskbar.
                var bar=new DesktopTaskbar{Left=-24000,Top=-24000,Width=1440,ShowActivated=false,Topmost=false};
                bar.Show();
                bar.UpdateLayout();
                var cold=await Sample();
                if(NativeTaskbar.Find(bar)?.Active!=true)throw new InvalidOperationException("No native taskbar.");
                var menu=await Open(home);
                var closed=await Sample();
                Console.WriteLine(JsonSerializer.Serialize(new {mode=args[0],cold,menu,closed}));
                GC.KeepAlive(home);
                bar.Release();
                result=0;
            }
            catch(Exception error){Console.Error.WriteLine(error);}
            finally{dispatcher.InvokeShutdown();}
        });
        Dispatcher.Run();
        return result;
    }

    private static async Task<object> Sample()
    {
        await Task.Delay(2000);
        long heap=GC.GetTotalMemory(true);
        await Task.Delay(150);
        using var process=Process.GetCurrentProcess();
        var sample=DaybreakMemory.Measure(process)!.Value;
        return new {heap,ram=sample.Private,commit=sample.Commit,working=sample.Resident,
            allocations=GC.GetTotalAllocatedBytes(true)};
    }

    private static int Visuals(DependencyObject root)
    {
        int count=1;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            count+=Visuals(VisualTreeHelper.GetChild(root,i));
        return count;
    }

    private static async Task<object> Open(ShellHome? home)
    {
        // Detach only the menu content. Neither host receives Loaded.
        var launcher=home==null?new Launcher(new Profile(),new([],default,null),_=>{},"",()=>false):null;
        var content=home!=null?home.SampleStart():launcher!.SampleStart();
        var host=new Window {Content=content,ShowActivated=false,ShowInTaskbar=false,Left=-24000,Top=-24000,
            WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Width=608,Height=716,FontSize=14,
            UseLayoutRounding=true,Background=Theme.Surface};
        host.Show();
        host.UpdateLayout();
        var open=await Sample();
        int visuals=Visuals(content);
        if(!content.IsVisible)throw new InvalidOperationException("Start was hidden.");
#if NATIVE_START
        var list=home?.MenuRows??launcher!.Results;
        var tabs=home?.StartChoices??launcher!.Scopes;
        bool native=list.Native && tabs.Native;
        if(!native && !SystemParameters.HighContrast)throw new InvalidOperationException($"No native menu. Results {list.Native} {list.IsVisible} {list.RenderSize} {list.Child?.RenderSize} {list.Child?.IsVisible} tabs {tabs.Native} {tabs.RenderSize} {tabs.Child?.RenderSize}");
        if(Environment.GetEnvironmentVariable("START_EXERCISE")=="1")
        {
            if(launcher!=null)await launcher.ExerciseStartAsync();
            else {list.Exercise();tabs.Exercise();}
        }
#else
        bool native=false;
#endif
        host.Close();
        launcher?.Close();
        if(home!=null)home.StartPanel.Visibility=Visibility.Collapsed;
#if NATIVE_START
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if(StartCanvas.BufferBytes!=0)throw new InvalidOperationException("Start retained native buffers after close.");
#endif
        return new {open,visuals,native};
    }
}

internal sealed partial class ShellHome
{
    internal FrameworkElement SampleStart()
    {
        Home.Children.Remove(StartPanel);
        PrepareShellStart();
        StartPanel.Width=574;
        StartPanel.Margin=new Thickness(0);
        StartPanel.Visibility=Visibility.Visible;
        return StartPanel;
    }
}

#if !NATIVE_START
internal partial class Launcher
{
    internal FrameworkElement SampleStart()
    {
        _apps=Enumerable.Range(1,180).Select(i=>new InstalledApp("sample:"+i,$"Example {i:000}","Sample","\uECAA")).ToArray();
        Choose("Apps");
        if(Results.Items.Count<20)throw new InvalidOperationException("No sample results.");
        var body=(FrameworkElement)Content;
        Content=null;
        return body;
    }
}
#endif
