using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Daybreak;

// Windows invokes this small launcher through the current user's Custom User
// Interface policy. It never installs policy, stops Explorer or closes user apps.
internal sealed class DaybreakShell : Form
{
    private const int Emergency = 0x4442;
    private bool ending;
    private bool requested;
    private readonly string id = Guid.NewGuid().ToString("N");
    private readonly Stopwatch silence = Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 200 };

    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr w, int id, uint mods, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr w, int id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr FindWindow(string name, string? title);
    private static bool Occupied => GetShellWindow()!=IntPtr.Zero || FindWindow("Shell_TrayWnd",null)!=IntPtr.Zero;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg==0x0312 && m.WParam.ToInt32()==Emergency) requested=true;
        if (m.Msg==0x0011) ending=true; // WM_QUERYENDSESSION
        if (m.Msg==0x0016) // WM_ENDSESSION
        {
            ending=m.WParam!=IntPtr.Zero;
            if (ending) Application.ExitThread();
            else silence.Restart();
        }
        base.WndProc(ref m);
    }

    private EventWaitHandle Signal(string name, EventResetMode mode = EventResetMode.ManualReset)
    {
        var handle = new EventWaitHandle(false,mode,@"Local\Harten.Daybreak."+id+"."+name,out bool created);
        if (!created) throw new InvalidOperationException();
        return handle;
    }

    private int Watch(string exe)
    {
        using var ready=Signal("ready");
        using var beat=Signal("beat",EventResetMode.AutoReset);
        using var leave=Signal("return");
        using var stop=Signal("home");
        using var sessionEnd=Signal("ending");
        using var self=Process.GetCurrentProcess();
        if (!RegisterHotKey(Handle,Emergency,0x4006,0x7a)) return 12; // Ctrl+Shift+F11, no repeat
        try
        {
            using var child=Process.Start(new ProcessStartInfo(exe,"--shell-session "+id+" "+self.Id)
                { UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe) });
            if (child==null) return 13;
            bool started=false;
            int result=14;
            try
            {
                timer.Tick+=(_,_)=>{
                    if (ending) return;
                    if (beat.WaitOne(0) && ready.WaitOne(0)) { started=true; silence.Restart(); }
                    if (requested || leave.WaitOne(0)) result=0;
                    else if (child.HasExited) result=15;
                    else if (ReplacementRules.Expired(started,silence.ElapsedMilliseconds)) result=started ? 16 : 17;
                    else if (GetShellWindow()!=IntPtr.Zero) result=18;
                    else return;
                    Application.ExitThread();
                };
                timer.Start();
                Application.Run();
                if (ending) { sessionEnd.Set(); return 0; }
                return result;
            }
            finally
            {
                timer.Stop();
                if (!ending)
                {
                    stop.Set();
                    // Only this launcher's own desktop worker, never its app tree.
                    if (!child.WaitForExit(5000) && !child.HasExited) { child.Kill(); child.WaitForExit(3000); }
                }
            }
        }
        finally { UnregisterHotKey(Handle,Emergency); }
    }

    private static int Restore(int code)
    {
        try { ReplacementRules.Suspend(); }
        catch { code=19; }
        try
        {
            if (GetShellWindow()==IntPtr.Zero)
            {
                string explorer=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
                using var shell=Process.Start(new ProcessStartInfo(explorer) { UseShellExecute=false });
                for (int i=0;i<100 && GetShellWindow()==IntPtr.Zero;i++) Thread.Sleep(150);
                if (GetShellWindow()==IntPtr.Zero) throw new InvalidOperationException();
            }
            if (code==19) MessageBox.Show("Explorer is back. Daybreak could not save recovery mode. Disable the custom user interface before signing out.","Daybreak");
            return code;
        }
        catch
        {
            MessageBox.Show("Press Ctrl+Alt+Delete, open Task Manager, choose Run new task and enter explorer.exe. Disable the custom user interface before signing out.","Daybreak recovery");
            return 20;
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length!=0 || !Environment.UserInteractive || Occupied) return 2;
        string path=Application.ExecutablePath;
        using var instance=new Mutex(false,ReplacementRules.Instance,out bool first);
        if (!first) return 3;
        int result=10;
        try
        {
            if (!ReplacementRules.Selected(path)) return 4;
            if (File.Exists(ReplacementRules.Marker)) return Restore(0);
            string exe=Path.Combine(Path.GetDirectoryName(path),"Harten.Daybreak.exe");
            if (File.Exists(exe))
            {
                using var supervisor=new DaybreakShell();
                result=supervisor.Watch(exe);
                if (supervisor.ending) return 0;
            }
        }
        catch { result=11; }
        return Restore(result);
    }
}
